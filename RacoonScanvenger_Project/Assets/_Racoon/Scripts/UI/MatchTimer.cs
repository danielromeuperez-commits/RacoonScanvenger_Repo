using System;
using Racoon.Player;
using Unity.Netcode;
using UnityEngine;

public class MatchTimer : NetworkBehaviour
{
    [Header("Partida")]
    [Tooltip("Duración de la partida en segundos.")]
    [SerializeField, Min(1f)] float matchDuration = 300f;

    [Tooltip("Déjalo desactivado si utilizas el lobby de selección de personaje.")]
    [SerializeField] bool autoStart = false;

    readonly NetworkVariable<double> matchEndTime = new(0);
    readonly NetworkVariable<bool> matchRunning = new(false);
    readonly NetworkVariable<bool> matchFinished = new(false);

    // Multiplicador de velocidad permanente para el resto de la partida
    readonly NetworkVariable<float> timeScale = new(1f);

    double lastServerTime = 0;

    public event Action MatchEnded;

    public bool IsRunning => matchRunning.Value;
    public bool IsFinished => matchFinished.Value;
    public float Duration => matchDuration;
    /// <summary>Multiplicador de velocidad actual del cronómetro (1 = normal).</summary>
    public float TimeScale => timeScale.Value;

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

            return Mathf.Max(
                0f,
                (float)(matchEndTime.Value - NetworkManager.ServerTime.Time)
            );
        }
    }

    public override void OnNetworkSpawn()
    {
        matchFinished.OnValueChanged += OnMatchFinishedChanged;

        lastServerTime = NetworkManager.ServerTime.Time;

        // Solo se utilizará si quieres probar el MatchTimer
        // sin pasar por el lobby.
        if (IsServer && autoStart)
            ServerStartMatch();
    }

    public override void OnNetworkDespawn()
    {
        matchFinished.OnValueChanged -= OnMatchFinishedChanged;
    }

    void Update()
    {
        if (!IsServer ||
            !matchRunning.Value ||
            matchFinished.Value)
        {
            return;
        }

        double currentServerTime =
            NetworkManager.ServerTime.Time;

        double deltaTime =
            currentServerTime - lastServerTime;

        lastServerTime =
            currentServerTime;

        // Si la escala de tiempo cambió
        // (ej: x2 o x3), consumimos tiempo extra.
        if (timeScale.Value != 1f &&
            deltaTime > 0)
        {
            double extraTimePassed =
                deltaTime * (timeScale.Value - 1.0);

            matchEndTime.Value -=
                extraTimePassed;
        }

        if (NetworkManager.ServerTime.Time <
            matchEndTime.Value)
        {
            return;
        }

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

        matchFinished.Value = false;
        matchRunning.Value = true;

        timeScale.Value = 1f;

        lastServerTime =
            NetworkManager.ServerTime.Time;

        matchEndTime.Value =
            NetworkManager.ServerTime.Time +
            matchDuration;

        Debug.Log(
            $"MatchTimer: comienza la partida. " +
            $"Duración: {matchDuration} segundos."
        );
    }

    // ============================================================
    // MULTIPLICADOR DE TIEMPO
    // ============================================================

    public void ApplyTimeMultiplier(
        float multiplier)
    {
        if (!IsServer ||
            !matchRunning.Value)
        {
            return;
        }

        timeScale.Value =
            Mathf.Max(0.1f, multiplier);

        Debug.Log(
            $"MatchTimer: ¡El cronómetro correrá a " +
            $"x{timeScale.Value} durante el resto de la partida!"
        );
    }

    // ============================================================
    // GANADOR
    // ============================================================

    void DetermineWinner()
    {
        if (!IsServer)
            return;

        // De 2 a 4 jugadores (las partidas locales tienen 3-4): gana quien mas puntos ha vendido; si empatan los
        // primeros, empate. La identidad es PlayerController.PlayerKey (OwnerClientId en online, hueco en local).
        PlayerLoot[] players =
            FindObjectsByType<PlayerLoot>(
                FindObjectsSortMode.None
            );

        if (players.Length < 2)
        {
            Debug.LogWarning(
                "No hay suficientes jugadores " +
                "para determinar un ganador."
            );

            return;
        }

        Array.Sort(players, (a, b) => Key(a).CompareTo(Key(b)));

        int best = int.MinValue;
        int bestCount = 0;
        PlayerLoot winner = null;
        var summary = new System.Text.StringBuilder("RESULTADO FINAL ->");
        foreach (PlayerLoot player in players)
        {
            summary.Append($" | Jugador {Key(player)}: {player.BankedPoints} puntos");
            if (player.BankedPoints > best)
            {
                best = player.BankedPoints;
                bestCount = 1;
                winner = player;
            }
            else if (player.BankedPoints == best)
            {
                bestCount++;
            }
        }
        Debug.Log(summary.ToString());

        if (bestCount > 1)
        {
            Debug.Log("La partida ha terminado en empate.");
            foreach (PlayerLoot player in players) player.ServerSendDrawResult();
            ShowMatchResultClientRpc(0, true);
            return;
        }

        Debug.Log($"Ganador: jugador {Key(winner)}");
        foreach (PlayerLoot player in players) player.ServerSendMatchResult(player == winner);

        // Avisamos a todos los clientes de quien ha ganado.
        ShowMatchResultClientRpc(Key(winner), false);
    }

    static ulong Key(PlayerLoot loot) =>
        loot.TryGetComponent(out PlayerController controller) ? controller.PlayerKey : loot.OwnerClientId;


    // ============================================================
    // MOSTRAR RESULTADO
    // ============================================================

    [ClientRpc]
    void ShowMatchResultClientRpc(
        ulong winnerClientId,
        bool draw)
    {
        if (MatchResultUI.Instance == null)
        {
            Debug.LogWarning(
                "MatchTimer: no se encontr� ning�n MatchResultUI."
            );

            return;
        }

        // Cada PC monta su pantalla: ganador, perdedor (o empate)
        // y los personajes de los dos jugadores.
        MatchResultUI.Instance.ShowResult(winnerClientId, draw);
    }

    void OnMatchFinishedChanged(
        bool previous,
        bool current)
    {
        if (!current)
            return;

        MatchEnded?.Invoke();

        PlayerController.SetLocalInputEnabled(false);
    }

    public void ApplyCustomTimeReduction(
        float secondsToSubtract)
    {
        if (!IsServer ||
            !matchRunning.Value)
        {
            return;
        }

        matchEndTime.Value -=
            secondsToSubtract;
    }
}