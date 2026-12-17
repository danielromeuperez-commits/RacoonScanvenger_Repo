using System;
using Racoon;
using Racoon.Events;
using Racoon.Player;
using Racoon.UI.Localization;
using Unity.Netcode;
using UnityEngine;

public class MatchTimer : NetworkBehaviour
{
    [Header("Partida")]
    [Tooltip("Duración de la partida en segundos.")]
    [SerializeField, Min(1f)] float matchDuration = 300f;

    [Tooltip("Déjalo desactivado si utilizas el lobby de selección de personaje.")]
    [SerializeField] bool autoStart = false;

    [Header("Recta final")]
    [Tooltip("Segundos restantes a los que se avisa a todos de que vendan («¡VENDE YA!»). 0 = sin aviso.")]
    [SerializeField, Min(0f)] float sellWarningAt = 20f;
    [SerializeField] Color sellWarningAccent = new(1f, 0.45f, 0.35f);
    [Tooltip("Piel de la cinta del aviso (Verde, Amarillo o Rojo).")]
    [SerializeField] string sellWarningSkin = "Rojo";
    [Tooltip("Segundos restantes a partir de los que la música va un poco más rápida. 0 = nunca.")]
    [SerializeField, Min(0f)] float musicRushAt = 30f;
    [Tooltip("Pitch de la música en la recta final.")]
    [SerializeField, Range(1f, 1.3f)] float musicRushPitch = 1.08f;

    /// <summary>
    /// Reloj de la partida: «en <see cref="time"/> (hora de GameClock) quedaban <see cref="remaining"/> segundos y
    /// el cronómetro corre a <see cref="scale"/>». Todo en una sola variable para que los clientes nunca vean una
    /// mezcla de valores viejos y nuevos al cambiar la velocidad.
    /// </summary>
    public struct ClockAnchor : INetworkSerializeByMemcpy
    {
        public double time;
        public float remaining;
        public float scale;
    }

    readonly NetworkVariable<ClockAnchor> anchor = new(new ClockAnchor { remaining = 0f, scale = 1f });
    readonly NetworkVariable<bool> matchRunning = new(false);
    readonly NetworkVariable<bool> matchFinished = new(false);

    bool sellWarningSent;
    float musicPitchApplied = 1f;

    public event Action MatchEnded;

    public bool IsRunning => matchRunning.Value;
    public bool IsFinished => matchFinished.Value;
    public float Duration => matchDuration;
    /// <summary>Multiplicador de velocidad actual del cronómetro (1 = normal).</summary>
    public float TimeScale => anchor.Value.scale;

    public float TimeRemaining
    {
        get
        {
            if (!IsSpawned)
                return matchDuration;

            if (matchFinished.Value)
                return 0f;

            // Mientras todavía estamos en selección de personaje,
            // mostramos la duración completa y el reloj no avanza.
            if (!matchRunning.Value)
                return matchDuration;

            return Mathf.Max(0f, RemainingAt(GameClock.Now));
        }
    }

    float RemainingAt(double now)
    {
        ClockAnchor a = anchor.Value;
        return a.remaining - (float)((now - a.time) * a.scale);
    }

    public override void OnNetworkSpawn()
    {
        matchFinished.OnValueChanged += OnMatchFinishedChanged;

        // Solo se utilizará si quieres probar el MatchTimer
        // sin pasar por el lobby.
        if (IsServer && autoStart)
            ServerStartMatch();
    }

    public override void OnNetworkDespawn()
    {
        matchFinished.OnValueChanged -= OnMatchFinishedChanged;
        SetMusicPitch(1f);
    }

    void Update()
    {
        UpdateMusicRush();

        if (!IsServer ||
            !matchRunning.Value ||
            matchFinished.Value)
        {
            return;
        }

        float remaining = RemainingAt(GameClock.Now);

        if (!sellWarningSent && sellWarningAt > 0f && remaining <= sellWarningAt && remaining > 1f)
        {
            sellWarningSent = true;
            SellWarningRpc();
        }

        if (remaining > 0f)
            return;

        matchRunning.Value = false;

        DetermineWinner();

        matchFinished.Value = true;
    }

    // ============================================================
    // EMPEZAR PARTIDA
    // ============================================================

    public void ServerStartMatch()
    {
        if (!IsServer)
            return;

        // Evita arrancarla dos veces.
        if (matchRunning.Value)
            return;

        sellWarningSent = false;
        anchor.Value = new ClockAnchor { time = GameClock.Now, remaining = matchDuration, scale = 1f };
        matchFinished.Value = false;
        matchRunning.Value = true;

        Racoon.GameLog.Log($"MatchTimer: comienza la partida. Duración: {matchDuration} segundos.");
    }

    // ============================================================
    // MULTIPLICADOR DE TIEMPO
    // ============================================================

    public void ApplyTimeMultiplier(float multiplier)
    {
        if (!IsServer || !matchRunning.Value)
            return;

        // Se re-ancla: lo que quedaba hasta ahora se queda como estaba y solo lo que falta corre más deprisa.
        double now = GameClock.Now;
        anchor.Value = new ClockAnchor
        {
            time = now,
            remaining = Mathf.Max(0f, RemainingAt(now)),
            scale = Mathf.Max(0.1f, multiplier),
        };

        Racoon.GameLog.Log($"MatchTimer: ¡el cronómetro correrá a x{anchor.Value.scale} durante el resto de la partida!");
    }

    public void ApplyCustomTimeReduction(float secondsToSubtract)
    {
        if (!IsServer || !matchRunning.Value)
            return;

        double now = GameClock.Now;
        ClockAnchor a = anchor.Value;
        anchor.Value = new ClockAnchor
        {
            time = now,
            remaining = Mathf.Max(0f, RemainingAt(now) - secondsToSubtract),
            scale = a.scale,
        };
    }

    // ============================================================
    // GANADOR
    // ============================================================

    void DetermineWinner()
    {
        if (!IsServer)
            return;

        // Gana quien más puntos ha vendido. Si los primeros empatan, desempata lo que llevan en la bolsa sin vender;
        // si también empatan, es empate. La identidad es PlayerController.PlayerKey (OwnerClientId en online, hueco
        // en local). Fuera de un jugador el juego es como mínimo
        // 1 contra 1: con menos de 2 jugadores no hay resultado.
        var players = new System.Collections.Generic.List<PlayerLoot>();
        foreach (PlayerController controller in PlayerController.All)
            if (controller != null && controller.TryGetComponent(out PlayerLoot loot))
                players.Add(loot);

        if (players.Count < (Racoon.Network.GameSession.IsSingleplayer ? 1 : 2))
        {
            Debug.LogWarning("No hay suficientes jugadores para determinar un ganador.");
            return;
        }

        players.Sort((a, b) => Key(a).CompareTo(Key(b)));

        PlayerLoot winner = null;
        int bestCount = 0;
        var summary = new System.Text.StringBuilder("RESULTADO FINAL ->");
        foreach (PlayerLoot player in players)
        {
            summary.Append($" | Jugador {Key(player)}: {player.BankedPoints} puntos (+{player.PendingPoints} sin vender)");
            int cmp = winner == null ? 1 : Compare(player, winner);
            if (cmp > 0)
            {
                winner = player;
                bestCount = 1;
            }
            else if (cmp == 0)
            {
                bestCount++;
            }
        }
        Racoon.GameLog.Log(summary.ToString());

        if (bestCount > 1)
        {
            Racoon.GameLog.Log("La partida ha terminado en empate.");
            ShowMatchResultClientRpc(0, true);
            return;
        }

        Racoon.GameLog.Log($"Ganador: jugador {Key(winner)}");

        // Avisamos a todos los clientes de quién ha ganado.
        ShowMatchResultClientRpc(Key(winner), false);
    }

    // > 0 si a va por delante de b: primero lo vendido y, si empatan, lo que llevan sin vender.
    static int Compare(PlayerLoot a, PlayerLoot b)
    {
        int banked = a.BankedPoints.CompareTo(b.BankedPoints);
        return banked != 0 ? banked : a.PendingPoints.CompareTo(b.PendingPoints);
    }

    static ulong Key(PlayerLoot loot) =>
        loot.TryGetComponent(out PlayerController controller) ? controller.PlayerKey : loot.OwnerClientId;

    // ============================================================
    // RECTA FINAL
    // ============================================================

    [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
    void SellWarningRpc()
    {
        GameEventAnnouncer.Announce(this, Loc.T("match.sellnow.title"), Loc.T("match.sellnow.subtitle"),
            sellWarningAccent, sellWarningSkin);
    }

    void UpdateMusicRush()
    {
        float target = 1f;
        if (IsSpawned && musicRushAt > 0f && matchRunning.Value && !matchFinished.Value && TimeRemaining <= musicRushAt)
            target = musicRushPitch;

        if (Mathf.Approximately(target, musicPitchApplied))
            return;

        SetMusicPitch(Mathf.MoveTowards(musicPitchApplied, target, Time.unscaledDeltaTime * 0.25f));
    }

    void SetMusicPitch(float pitch)
    {
        musicPitchApplied = pitch;
        AudioManager audio = AudioManager.Current;
        if (audio != null && audio.musicSource != null)
            audio.musicSource.pitch = pitch;
    }

    // ============================================================
    // MOSTRAR RESULTADO
    // ============================================================

    [ClientRpc]
    void ShowMatchResultClientRpc(ulong winnerClientId, bool draw)
    {
        if (MatchResultUI.Instance == null)
        {
            Debug.LogWarning("MatchTimer: no se encontró ningún MatchResultUI.");
            return;
        }

        // Cada PC monta su pantalla: ganador, perdedor (o empate)
        // y los personajes de los dos jugadores.
        MatchResultUI.Instance.ShowResult(winnerClientId, draw);
    }

    void OnMatchFinishedChanged(bool previous, bool current)
    {
        if (!current)
            return;

        SetMusicPitch(1f);
        MatchEnded?.Invoke();

        PlayerController.SetLocalInputEnabled(false);
    }
}
