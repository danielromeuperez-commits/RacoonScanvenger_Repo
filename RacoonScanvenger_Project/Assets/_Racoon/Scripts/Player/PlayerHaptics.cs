using System.Collections;
using System.Collections.Generic;
using Racoon.Feedback.Vibration;
using Racoon.Gameplay;
using Racoon.Items;
using Racoon.VFX;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Vibración del jugador: TODAS sus acciones se sienten en el mando, y las importantes se refuerzan con todo lo
    /// que tiene el DualSense. SOLO en la máquina del dueño y si juega con mando (todo pasa por <see cref="Haptics"/>,
    /// que mezcla, sincroniza con el audio y replica en los demás mandos lo que no tienen).
    ///
    ///  Motores (todos los mandos)
    ///   - Arrancar a correr, derrapes, dash (y su aterrizaje), rebotes. Las pisadas no vibran.
    ///   - Puñetazo: al aire, carga con tensión creciente, clic de "listo", descarga; IMPACTO en el mismo frame que
    ///     su sonido (sin esperar al servidor) y golpe sordo si derriba; esquivado, plátano, muñeco, esquiva perfecta.
    ///   - Golpes recibidos (dirección y combo), derribo con rebotes, resbalón, mareo en el suelo, machacar, levantarse.
    ///   - Usar, cambiar y no poder usar objetos (cada objeto con su firma). Bebida y guindilla solo al tomarlas;
    ///     invertido y extintor con su textura mientras duran.
    ///   - Saquear: toque muy leve al cerrar cada anillo. Bolsa casi llena / llena, perder botín, vender (ka-ching).
    ///   - Estamina: agotarse y recuperarse (sin latido por poca estamina). Latido solo con el enemigo encima.
    ///   - Objetos mecánicos, conductos (gateo), liderato, últimos 10 s, final y resultado.
    ///  Gatillos (DualSense)
    ///   - Pulsos en L2/R2 con cada impacto (van dentro de cada efecto, ver HapticPresets).
    ///   - R2 (correr): pedal según estamina y peso; "clac" al agotarte; bloqueado sin control; suelto al resbalar;
    ///     vibra con la bebida, la guindilla y el extintor; esponjoso invertido; "galope" gateando por el conducto.
    ///   - L2 y R2 zumban con la carga del puñetazo, cada vez más.
    ///  Luces (DualSense / DualShock 4)
    ///   - Barra: color del jugador; destellos en cada golpe, esquiva y venta; naranja con guindilla; verde mareado;
    ///     respira apagada si estás agotado. LEDs de jugador (DualSense): lo llena que va la bolsa. LED del micro:
    ///     encendido con la bolsa llena (a vender), parpadea al agotarte.
    ///
    /// Se añade solo a cada jugador al aparecer (no hay que ponerlo en el prefab). Si se pone a mano, se usa ese.
    /// </summary>
    public class PlayerHaptics : MonoBehaviour
    {
        [Tooltip("Multiplica toda la vibración de este jugador (encima del ajuste global Haptics.Intensity).")]
        [SerializeField, Range(0f, 2f)] float intensity = 1f;
        [Tooltip("Gatillos adaptativos (DualSense).")]
        [SerializeField] bool adaptiveTriggers = true;
        [Tooltip("LEDs de jugador = llenado de la bolsa; LED del micro = bolsa llena (DualSense).")]
        [SerializeField] bool statusLeds = true;

        // Tras el hit confirm predicho, el del servidor (que llega una ida y vuelta después) no se repite.
        const float PredictedConfirmWindow = 0.5f;

        static readonly Dictionary<PlayerController, PlayerHaptics> byPlayer = new();

        PlayerController controller;
        PlayerLoot loot;
        PlayerInventory inventory;
        PlayerVFX vfx;
        VentilationPlayer vent;
        Rigidbody body;
        MatchTimer timer;
        MatchStandings standings;
        float nextTimerSearch, nextStandingsSearch;

        readonly object chargeKey = new();
        readonly object dizzyKey = new();
        readonly object invertedKey = new();
        readonly object extintorKey = new();
        readonly object ventKey = new();
        readonly object runTriggerKey = new();
        readonly object lockTriggerKey = new();
        readonly object effectTriggerKey = new();
        readonly object momentTriggerKey = new();
        readonly object chargeTriggerKey = new();

        bool chargeReadyPlayed;
        float nextHeartbeat;
        int lastBanked = -1;
        int lastTimerSecond = -1;
        bool matchEndPlayed;
        Coroutine cashRoutine;

        bool wasExhausted, staminaWasLow, wasInVent, wasLeader, leaderKnown;
        MechKind lastMech;
        float lastRunStart = -10f, lastSkid = -10f, lastBump = -10f, nextStatusTick;
        Vector3 lastVelocity;
        float momentTriggerUntil, suppressSpillUntil;
        float threat, threatTime = -10f;
        float lastPredictedConfirm = float.NegativeInfinity;
        bool lastPredictedWasHeavy;

        bool IsLocal => controller != null && controller.IsSpawned && controller.IsOwner;

        // ---------------- Montaje automático ----------------

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Bootstrap()
        {
            byPlayer.Clear();
            PlayerController.AnySpawned -= Attach;
            PlayerController.AnySpawned += Attach;
        }

        static void Attach(PlayerController player)
        {
            if (player != null && player.GetComponentInChildren<PlayerHaptics>(true) == null)
                player.gameObject.AddComponent<PlayerHaptics>();
        }

        /// <summary>El PlayerHaptics de ese jugador (null si no tiene).</summary>
        public static PlayerHaptics Of(PlayerController player)
        {
            if (player == null) return null;
            if (byPlayer.TryGetValue(player, out PlayerHaptics haptics) && haptics != null) return haptics;
            haptics = player.GetComponentInChildren<PlayerHaptics>(true);
            if (haptics != null) byPlayer[player] = haptics;
            return haptics;
        }

        /// <summary>
        /// Amenaza cercana (0-1, p. ej. el enemigo persiguiéndote): acelera el latido. Llamar mientras dure; se apaga
        /// sola si se deja de llamar.
        /// </summary>
        public static void SetThreat(PlayerController player, float amount)
        {
            PlayerHaptics haptics = Of(player);
            if (haptics == null) return;
            if (Time.unscaledTime - haptics.threatTime > 0.5f) haptics.threat = 0f;
            haptics.threat = Mathf.Max(haptics.threat, Mathf.Clamp01(amount));
            haptics.threatTime = Time.unscaledTime;
        }

        /// <summary>Durante <paramref name="seconds"/> no suena la «caída del botín» (otro efecto ya lo cuenta, p. ej. un robo).</summary>
        public static void SuppressLootSpill(PlayerController player, float seconds)
        {
            PlayerHaptics haptics = Of(player);
            if (haptics != null) haptics.suppressSpillUntil = Time.unscaledTime + seconds;
        }

        /// <summary>Resultado de la partida para este jugador: 1 gana, -1 pierde, 0 empate. Luz del color del ganador.</summary>
        public void OnMatchResult(int result, Color winnerColor)
        {
            if (!IsLocal) return;
            Play(result > 0 ? HapticPresets.Victory : result < 0 ? HapticPresets.Defeat : HapticPresets.Draw);
            winnerColor.a = 1f;
            Flash(winnerColor, 2.5f);
            HapticDevice device = Haptics.For(controller);
            if (device != null && result > 0) device.FlashPlayerLeds(0x1F, 2.5f);
        }

        // ---------------- Ciclo de vida ----------------

        void Awake()
        {
            controller = GetComponentInParent<PlayerController>();
            if (controller == null) return;
            byPlayer[controller] = this;
            loot = controller.GetComponent<PlayerLoot>();
            inventory = controller.GetComponent<PlayerInventory>();
            vent = controller.GetComponent<VentilationPlayer>();
            body = controller.GetComponent<Rigidbody>();
            vfx = controller.GetComponentInChildren<PlayerVFX>(true);
        }

        void OnDestroy()
        {
            if (controller != null && byPlayer.TryGetValue(controller, out PlayerHaptics h) && h == this)
                byPlayer.Remove(controller);
        }

        void OnEnable()
        {
            if (controller == null) return;
            controller.onLightHit.AddListener(OnLightHit);
            controller.onHeavyHit.AddListener(OnHeavyHit);
            controller.onDash.AddListener(OnDash);
            controller.onItemUsed.AddListener(OnItemUsed);
            controller.StateChanged += OnStateChanged;
            controller.ActionStarted += OnActionStarted;
            controller.Bumped += OnBumped;
            controller.ItemRecoveryMashed += OnRecoveryMashed;
            controller.ItemRecoveryFinished += OnRecoveryFinished;
            controller.ItemUseRefused += OnItemRefused;
            controller.PunchConnected += OnPunchConnected;
            controller.PunchResolved += OnPunchResolved;
            controller.DodgedPunch += OnDodgedPunch;
            controller.ItemStunned += OnItemStunned;
            controller.ChargingPunchChanged += OnChargingPunchChanged;
            if (loot != null)
            {
                loot.BagFullRejected += OnBagFull;
                loot.LootChanged += OnLootChanged;
            }
            PlayerLoot.AnyLootGrabbed += OnAnyLootGrabbed;
        }

        void OnDisable()
        {
            if (controller != null)
            {
                controller.onLightHit.RemoveListener(OnLightHit);
                controller.onHeavyHit.RemoveListener(OnHeavyHit);
                controller.onDash.RemoveListener(OnDash);
                controller.onItemUsed.RemoveListener(OnItemUsed);
                controller.StateChanged -= OnStateChanged;
                controller.ActionStarted -= OnActionStarted;
                controller.Bumped -= OnBumped;
                controller.ItemRecoveryMashed -= OnRecoveryMashed;
                controller.ItemRecoveryFinished -= OnRecoveryFinished;
                controller.ItemUseRefused -= OnItemRefused;
                controller.PunchConnected -= OnPunchConnected;
                controller.PunchResolved -= OnPunchResolved;
                controller.DodgedPunch -= OnDodgedPunch;
                controller.ItemStunned -= OnItemStunned;
                controller.ChargingPunchChanged -= OnChargingPunchChanged;
            }
            if (loot != null)
            {
                loot.BagFullRejected -= OnBagFull;
                loot.LootChanged -= OnLootChanged;
            }
            PlayerLoot.AnyLootGrabbed -= OnAnyLootGrabbed;
            if (timer != null) timer.MatchEnded -= OnMatchEnded;
            if (standings != null)
            {
                standings.BagLost -= OnBagLost;
                standings.LeaderChanged -= OnLeaderChanged;
            }

            ClearAll();
        }

        void ClearAll()
        {
            Haptics.ClearContinuous(chargeKey, true);
            Haptics.ClearContinuous(dizzyKey, true);
            Haptics.ClearContinuous(invertedKey, true);
            Haptics.ClearContinuous(extintorKey, true);
            Haptics.ClearContinuous(ventKey, true);
            Haptics.ClearTrigger(runTriggerKey);
            Haptics.ClearTrigger(lockTriggerKey);
            Haptics.ClearTrigger(effectTriggerKey);
            Haptics.ClearTrigger(momentTriggerKey);
            Haptics.ClearTrigger(chargeTriggerKey);
            if (controller != null && controller.IsOwner)
            {
                Haptics.SetLight(controller, null);
                Haptics.For(controller)?.SetMicLed(0);
            }
        }

        void Play(HapticCue cue, float strength = 1f, float pan = 0f) =>
            Haptics.Play(controller, cue, strength * intensity, pan);

        void Flash(Color color, float duration) => Haptics.FlashLight(controller, color, duration);

        // ---------------- Bucle (solo el dueño) ----------------

        void Update()
        {
            if (!IsLocal) return;

            UpdateCharge();
            UpdateMovement();
            UpdateVent();
            UpdateStamina();
            UpdateStatus();
            UpdateMech();
            UpdateTriggers();
            UpdateLights();
            UpdateTimer();
            UpdateStandings();
        }

        void UpdateCharge()
        {
            if (controller.IsChargingPunch)
            {
                // Tensión que crece: más fuerte y con un temblor cada vez más rápido; en los gatillos, un zumbido
                // que sube. El "listo" y la descarga destacan encima.
                float c = controller.PunchChargeNormalized;
                Haptics.SetContinuous(controller, chargeKey,
                    (0.08f + 0.27f * c * c) * intensity, (0.10f + 0.35f * c * c) * intensity, 18f,
                    pulseHz: 8f + 22f * c, pulseDuty: 0.6f, lowHz: 90f + 60f * c, highHz: 240f + 200f * c);
                if (adaptiveTriggers)
                {
                    int amp = 1 + Mathf.RoundToInt(3f * c);
                    int hz = 30 + Mathf.RoundToInt(70f * c);
                    Haptics.SetTrigger(controller, TriggerSide.Left, chargeTriggerKey, TriggerEffect.Vibration(0, amp, hz), 6);
                    Haptics.SetTrigger(controller, TriggerSide.Right, chargeTriggerKey, TriggerEffect.Vibration(0, amp, hz), 6);
                }
                if (c >= 0.999f && !chargeReadyPlayed)
                {
                    chargeReadyPlayed = true;
                    Play(HapticPresets.ChargeReady);
                    Flash(new Color(1f, 0.7f, 0.2f), 0.2f);
                }
            }
            else
            {
                Haptics.SetContinuous(controller, chargeKey, 0f, 0f, 30f);
                Haptics.ClearTrigger(chargeTriggerKey);
                chargeReadyPlayed = false;
            }
        }

        // Derrapes: frenazo o media vuelta en seco a buena velocidad (con control; no golpes ni dash).
        void UpdateMovement()
        {
            if (body == null || body.isKinematic) return;
            Vector3 velocity = body.linearVelocity;
            velocity.y = 0f;
            Vector3 previous = lastVelocity;
            lastVelocity = velocity;

            PlayerState state = controller.State;
            bool controlled = state == PlayerState.Idle || state == PlayerState.Walk || state == PlayerState.Run;
            if (!controlled || controller.IsExtintorActive || Time.unscaledTime - lastSkid < 0.45f ||
                Time.unscaledTime - lastBump < 0.25f) return;

            float before = previous.magnitude, now = velocity.magnitude;
            if (before < 4f) return;
            bool stop = now < before * 0.35f;
            bool reverse = now > 2.5f && Vector3.Dot(previous / before, velocity / Mathf.Max(0.001f, now)) < -0.3f;
            if (!stop && !reverse) return;
            lastSkid = Time.unscaledTime;
            float weight = loot != null ? loot.WeightNormalized : 0f;
            Play(HapticPresets.Skid, Mathf.InverseLerp(4f, 8f, before) * 0.5f + 0.6f + 0.3f * weight);
        }

        float ventMove;

        void UpdateVent()
        {
            bool inside = vent != null && vent.IsInsideVent;
            if (inside != wasInVent)
            {
                wasInVent = inside;
                Play(inside ? HapticPresets.VentEnter : HapticPresets.VentExit);
            }

            // Gateando por la chapa: golpecitos huecos al ritmo del movimiento.
            ventMove = 0f;
            if (inside && body != null)
            {
                Vector3 v = body.isKinematic ? Vector3.zero : body.linearVelocity;
                v.y = 0f;
                ventMove = Mathf.Clamp01(v.magnitude / 4f);
                if (ventMove < 0.05f && controller.InputHandler != null) ventMove = Mathf.Clamp01(controller.InputHandler.Move.magnitude);
            }
            Haptics.SetContinuous(controller, ventKey, 0.12f * ventMove * intensity, 0.15f * ventMove * intensity, 10f,
                pulseHz: 4f + 3f * ventMove, pulseDuty: 0.3f, jitter: 0.4f, lowHz: 45f, highHz: 180f);
        }

        void UpdateStamina()
        {
            float stamina = controller.StaminaNormalized;
            bool exhausted = controller.IsExhausted;

            // Momento exacto de agotarse: el cuerpo cede, el R2 hace "clac" y el LED del micro avisa.
            if (exhausted && !wasExhausted)
            {
                Play(HapticPresets.Exhausted);
                if (adaptiveTriggers)
                {
                    Haptics.SetTrigger(controller, TriggerSide.Right, momentTriggerKey, TriggerEffect.Weapon(2, 4, 8), 8);
                    momentTriggerUntil = Time.unscaledTime + 0.3f;
                }
                if (statusLeds) Haptics.FlashMicLed(controller, 1.5f);
            }
            wasExhausted = exhausted;

            // Recuperada del todo tras haber estado baja: una oleada.
            if (stamina < 0.6f) staminaWasLow = true;
            else if (stamina >= 0.999f && staminaWasLow && !controller.IsEnergized)
            {
                staminaWasLow = false;
                Play(HapticPresets.StaminaFull);
            }

            // Latido progresivo: con poca estamina o con el enemigo cerca, cada vez más rápido y fuerte.
            float threatNow = Time.unscaledTime - threatTime < 0.5f ? threat : 0f;
            // Solo con el enemigo encima (la poca estamina no late: ya se nota en el R2 y en la luz).
            float urgency = threatNow;

            if (urgency < 0.15f || Time.unscaledTime < nextHeartbeat) return;
            nextHeartbeat = Time.unscaledTime + Mathf.Lerp(0.95f, 0.45f, urgency);
            Play(HapticPresets.Heartbeat, 0.55f + 0.6f * urgency);
        }

        void UpdateStatus()
        {
            // Bebida y guindilla activas no vibran (solo al tomarlas): sería ruido constante.


            // En el suelo mareado: balanceo lento.
            bool dizzy = controller.State.IsGrounded();
            Haptics.SetContinuous(controller, dizzyKey, dizzy ? 0.20f * intensity : 0f, dizzy ? 0.04f * intensity : 0f, 4f,
                pulseHz: 2.2f, pulseDuty: 0.45f, lowHz: 50f);

            // Controles invertidos: vaivén que cruza el mando de un lado a otro.
            float inverted = controller.ControlsInvertedRemaining;
            if (inverted > 0f)
            {
                float wave = Mathf.Sin(Time.unscaledTime * Mathf.PI * 2f * 0.9f);
                Haptics.SetContinuous(controller, invertedKey,
                    0.18f * (0.5f + 0.5f * wave) * intensity, 0.18f * (0.5f - 0.5f * wave) * intensity, 12f,
                    lowHz: 55f, highHz: 260f);
            }
            else Haptics.SetContinuous(controller, invertedKey, 0f, 0f, 6f);

            // Chorro del extintor: gas a presión.
            bool extintor = controller.IsExtintorActive;
            Haptics.SetContinuous(controller, extintorKey, extintor ? 0.30f * intensity : 0f,
                extintor ? 0.40f * intensity : 0f, 14f, jitter: 0.8f, lowHz: 70f, highHz: 500f, intense: true);

            // Se están acabando los controles invertidos: tics rápidos el último segundo y medio.
            float ending = inverted > 0f ? inverted : float.MaxValue;
            if (ending < 1.5f && Time.unscaledTime >= nextStatusTick)
            {
                nextStatusTick = Time.unscaledTime + 0.25f;
                Play(HapticPresets.StatusEnding, 0.8f + 0.5f * (1f - ending / 1.5f));
            }
        }

        void UpdateMech()
        {
            MechKind mech = controller.CarriedMech;
            if (mech == lastMech) return;
            MechKind previous = lastMech;
            lastMech = mech;
            if (mech != MechKind.None) Play(HapticPresets.MechPickup);
            else
            {
                Play(HapticPresets.MechDelivered);
                // El despertador por fin calla.
                if (previous == MechKind.Clock) Play(HapticPresets.Relief);
            }
        }

        void UpdateTriggers()
        {
            if (Time.unscaledTime >= momentTriggerUntil) Haptics.ClearTrigger(momentTriggerKey);

            if (!adaptiveTriggers)
            {
                Haptics.ClearTrigger(runTriggerKey);
                Haptics.ClearTrigger(lockTriggerKey);
                Haptics.ClearTrigger(effectTriggerKey);
                return;
            }

            // Sin control (golpe, derribo, aturdido): el gatillo de correr se bloquea.
            if (controller.State.IsStun())
                Haptics.SetTrigger(controller, TriggerSide.Right, lockTriggerKey, TriggerEffect.Feedback(0, 8), 10);
            else
                Haptics.ClearTrigger(lockTriggerKey);

            // Efectos que mandan sobre el pedal normal.
            if (controller.IsExtintorActive)
                Haptics.SetTrigger(controller, TriggerSide.Right, effectTriggerKey, TriggerEffect.Vibration(0, 6, 40), 4);

            else if (controller.ControlsInvertedRemaining > 0f)
            {
                // Esponjoso e irregular: la resistencia cambia sola, como si el pedal no respondiera bien.
                int soft = 1 + Mathf.RoundToInt(3f * Mathf.PerlinNoise(Time.unscaledTime * 2.5f, 3.1f));
                Haptics.SetTrigger(controller, TriggerSide.Right, effectTriggerKey, TriggerEffect.Slope(1, soft, soft + 2), 3);
            }
            else if (wasInVent)
            {
                // Gateando por el conducto: el R2 marca el ritmo de manos y rodillas; quieto, pedal duro.
                TriggerEffect crawl = ventMove > 0.1f
                    ? TriggerEffect.Galloping(0, 9, 1, 4, Mathf.Clamp(Mathf.RoundToInt(2f + 3f * ventMove), 1, 6))
                    : TriggerEffect.Feedback(0, 3);
                Haptics.SetTrigger(controller, TriggerSide.Right, effectTriggerKey, crawl, 2);
            }
            else Haptics.ClearTrigger(effectTriggerKey);

            TriggerEffect run;
            if (controller.IsEnergized) run = TriggerEffect.Off;                    // energía infinita: suelto
            else if (controller.IsExhausted) run = TriggerEffect.Feedback(0, 7);    // agotado: duro desde el principio
            else
            {
                // Pedal: más duro con menos estamina y más peso en la bolsa.
                float weight = loot != null ? loot.WeightNormalized : 0f;
                float effort = Mathf.Clamp01((1f - controller.StaminaNormalized) * 0.6f + weight * 0.5f);
                int from = 1 + Mathf.RoundToInt(effort * 3f);
                int to = Mathf.Clamp(from + 1 + Mathf.RoundToInt(effort * 3f), 1, 8);
                run = TriggerEffect.Slope(2, from, to);
            }
            Haptics.SetTrigger(controller, TriggerSide.Right, runTriggerKey, run);
        }

        void UpdateLights()
        {
            HapticDevice device = Haptics.For(controller);
            if (device == null) return;

            if (statusLeds)
            {
                // LEDs de jugador = bolsa; LED del micro = bolsa llena (hay que ir a vender).
                device.SetPlayerLedLevel(loot != null ? loot.BagFillNormalized : 0f);
                device.SetMicLed(loot != null && loot.IsBagFull ? 1 : 0);
            }
            else device.SetPlayerNumber((int)(controller.PlayerKey % 4) + 1);

            if (!device.SupportsLight) return;
            Color color = vfx != null ? vfx.WindTint : Color.white;
            if (color.maxColorComponent < 0.05f) color = Color.white;
            if (controller.IsChiliActive)
                color = Color.Lerp(new Color(1f, 0.35f, 0f), new Color(1f, 0.1f, 0f), Mathf.PerlinNoise(Time.unscaledTime * 9f, 0.5f));
            else if (controller.ControlsInvertedRemaining > 0f)
                color = Color.Lerp(color, new Color(0.35f, 1f, 0.2f), 0.55f + 0.35f * Mathf.Sin(Time.unscaledTime * Mathf.PI * 2f * 0.9f));
            if (controller.IsExhausted)
                color *= 0.25f + 0.2f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f));
            else if (controller.IsEnergized)
                color = Color.Lerp(color, Color.white, 0.25f + 0.25f * Mathf.PerlinNoise(Time.unscaledTime * 8f, 0f));
            color.a = 1f;
            device.SetLight(color);
        }

        void UpdateTimer()
        {
            if (timer == null)
            {
                if (Time.unscaledTime < nextTimerSearch) return;
                nextTimerSearch = Time.unscaledTime + 2f;
                timer = FindFirstObjectByType<MatchTimer>();
                if (timer == null) return;
                timer.MatchEnded += OnMatchEnded;
            }

            if (!timer.IsSpawned || !timer.IsRunning || timer.IsFinished)
            {
                lastTimerSecond = -1;
                return;
            }

            int second = Mathf.CeilToInt(timer.TimeRemaining);
            if (second == lastTimerSecond) return;
            bool first = lastTimerSecond < 0;
            lastTimerSecond = second;
            if (first || second > 10 || second <= 0) return;
            Play(second <= 3 ? HapticPresets.TimerTickUrgent : HapticPresets.TimerTick);
            if (second <= 3) Flash(new Color(1f, 0.2f, 0.1f), 0.3f);
        }

        void UpdateStandings()
        {
            if (standings != null || Time.unscaledTime < nextStandingsSearch) return;
            nextStandingsSearch = Time.unscaledTime + 2f;
            standings = FindFirstObjectByType<MatchStandings>();
            if (standings == null) return;
            standings.BagLost += OnBagLost;
            standings.LeaderChanged += OnLeaderChanged;
        }

        void OnMatchEnded()
        {
            if (!IsLocal || matchEndPlayed) return;
            matchEndPlayed = true;
            Play(HapticPresets.MatchEnd);
        }

        void OnBagLost(MatchStandings.Standing standing, int lost)
        {
            if (!IsLocal || standing == null || standing.Controller != controller) return;
            if (Time.unscaledTime < suppressSpillUntil) return;
            Play(HapticPresets.LootSpill, 0.8f + 0.4f * Mathf.Clamp01(lost / 60f));
        }

        void OnLeaderChanged()
        {
            if (!IsLocal || standings == null) return;
            bool leader = standings.Leader != null && standings.Leader.Controller == controller;
            bool known = leaderKnown;
            leaderKnown = true;
            if (leader == wasLeader) return;
            wasLeader = leader;
            // Solo con la partida en marcha (no al montar la clasificación).
            if (!known || timer == null || !timer.IsRunning || timer.IsFinished) return;
            Play(leader ? HapticPresets.LeadGained : HapticPresets.LeadLost);
            if (leader) Flash(new Color(1f, 0.85f, 0.2f), 0.4f);
        }

        // ---------------- Locomoción ----------------

        // Las pisadas no vibran (ni con peso): el peso de la bolsa se nota en la resistencia del R2.


        void OnDash(Vector3 direction)
        {
            if (!IsLocal) return;
            Play(HapticPresets.Dash, 1f, PanFor(controller.transform.position + direction));
        }

        void OnBumped()
        {
            if (!IsLocal) return;
            lastBump = Time.unscaledTime;
            Play(HapticPresets.Bump, 1f, PanFor(controller.transform.position + controller.transform.forward));
            Flash(Color.white, 0.12f);
        }

        void OnStateChanged(PlayerState previous, PlayerState current)
        {
            if (!IsLocal) return;
            if (previous.IsGrounded() && !current.IsGrounded()) Play(HapticPresets.GetUp);
            // Fin del dash (si no lo ha cortado un golpe): los pies tocan el suelo.
            if (previous == PlayerState.Dash && !current.IsStun()) Play(HapticPresets.DashLand);
            if (current == PlayerState.Run && previous != PlayerState.Run && previous != PlayerState.Dash &&
                Time.unscaledTime - lastRunStart > 0.6f)
            {
                lastRunStart = Time.unscaledTime;
                Play(HapticPresets.RunStart);
            }
        }

        // Tumbado por un objeto. El resbalón (plátano) tiene su propio efecto y suelta el R2 (patinas, no hay agarre);
        // el resto (palomitas...) ya lo pone el objeto con su impacto.
        void OnItemStunned(bool slip)
        {
            if (!IsLocal || !slip) return;
            Play(HapticPresets.Slip);
            Flash(new Color(1f, 0.95f, 0.3f), 0.4f);
            if (adaptiveTriggers)
            {
                Haptics.SetTrigger(controller, TriggerSide.Right, momentTriggerKey, TriggerEffect.Feedback(9, 1), 12);
                momentTriggerUntil = Time.unscaledTime + 0.6f;
            }
        }

        // Empieza la carga del golpe: el puño se cierra.
        void OnChargingPunchChanged(bool charging)
        {
            if (IsLocal && charging) Play(HapticPresets.ChargeStart);
        }

        void OnRecoveryMashed(float progress)
        {
            if (IsLocal) Play(HapticPresets.RecoveryMash, 0.7f + 0.6f * progress);
        }

        void OnRecoveryFinished()
        {
            if (IsLocal) Play(HapticPresets.RecoveryDone);
        }

        // ---------------- Acciones ----------------

        void OnActionStarted(PlayerState action)
        {
            if (!IsLocal) return;
            switch (action)
            {
                case PlayerState.Punch:
                    Play(controller.IsChargedPunch ? HapticPresets.PunchChargedRelease : HapticPresets.PunchSwing, 1f, 0.3f);
                    break;
                case PlayerState.SwitchItem:
                    Play(HapticPresets.SwitchItem, 1f, 0.4f);
                    break;
                // Usar objeto: cada objeto tiene su firma, a la vez que su sonido (OnItemUsed).
            }
        }

        // Tu puñetazo ha tocado a alguien: en el mismo frame que su sonido de impacto (PlayerCameraFX), sin esperar
        // al servidor. Es EL momento que más se tiene que notar.
        void OnPunchConnected(PlayerController victim)
        {
            if (!IsLocal) return;
            bool heavy = controller.IsChargedPunch;
            lastPredictedConfirm = Time.unscaledTime;
            lastPredictedWasHeavy = heavy;
            float pan = victim != null ? PanFor(victim.transform.position) : 0f;
            Play(heavy ? HapticPresets.HitConfirmHeavy : HapticPresets.HitConfirm, 1f, pan);
            Flash(heavy ? new Color(1f, 0.55f, 0.1f) : Color.white, heavy ? 0.35f : 0.18f);
        }

        void OnPunchResolved(PunchOutcome outcome)
        {
            if (!IsLocal) return;
            switch (outcome)
            {
                case PunchOutcome.Dodged: Play(HapticPresets.PunchDodged); break;
                case PunchOutcome.Banana: Play(HapticPresets.BananaKick, 1f, 0.2f); break;
                case PunchOutcome.Dummy:
                    Play(controller.IsChargedPunch ? HapticPresets.HitConfirmHeavy : HapticPresets.HitConfirm);
                    Flash(Color.white, 0.15f);
                    break;
            }
        }

        void OnDodgedPunch()
        {
            if (!IsLocal) return;
            Play(HapticPresets.PerfectDodge);
            Flash(Color.white, 0.2f);
        }

        // Todos los clientes lo reciben: solo cuenta en el dueño. A la vez que el sonido del objeto.
        void OnItemUsed(ItemData item)
        {
            if (!IsLocal || item == null) return;
            HapticCue cue = item.Effect switch
            {
                MushroomEffect => HapticPresets.ThrowMushroom, // antes que BananaEffect (hereda de él)
                TomatoEffect => HapticPresets.ThrowTomato,
                BananaEffect => HapticPresets.ThrowBanana,
                PopcornEffect => HapticPresets.UsePopcorn,
                ChiliEffect => HapticPresets.UseChili,
                EnergyDrinkEffect => HapticPresets.UseEnergyDrink,
                AntifasEffect => null, // Lo pone AntifasCloak al volverse invisible.
                _ => HapticPresets.UseItem,
            };
            if (cue != null) Play(cue);
        }

        void OnItemRefused(ItemData _)
        {
            if (IsLocal) Play(HapticPresets.Refused);
        }

        // ---------------- Golpes recibidos (y confirmación del servidor para el que pega) ----------------

        void OnLightHit(PlayerController attacker, int hitNumber)
        {
            if (IsLocal)
            {
                // El 2º del combo pega más.
                Play(HapticPresets.HitLight, 1f + 0.3f * Mathf.Max(0, hitNumber - 1), PanFor(attacker));
                Flash(new Color(1f, 0.85f, 0.7f), 0.25f);
            }
            ConfirmFromServer(attacker, false);
        }

        void OnHeavyHit(PlayerController attacker)
        {
            if (IsLocal)
            {
                Play(HapticPresets.HitHeavy, 1f, PanFor(attacker));
                Flash(new Color(1f, 0.2f, 0.15f), 0.6f);
            }
            ConfirmFromServer(attacker, true);
        }

        // Si el atacante es de esta máquina y no lo ha sentido ya al instante (predicho), se lo da ahora. Si ya lo
        // sintió y resulta que ha DERRIBADO, solo se añade el golpe sordo del rival contra el suelo.
        void ConfirmFromServer(PlayerController attacker, bool knockdown)
        {
            PlayerHaptics other = Of(attacker);
            if (other == null || !other.IsLocal) return;
            bool predicted = Time.unscaledTime - other.lastPredictedConfirm < PredictedConfirmWindow;
            float pan = Haptics.PanFrom(attacker.transform, controller.transform.position);
            if (!predicted)
                other.Play(knockdown ? HapticPresets.HitConfirmHeavy : HapticPresets.HitConfirm, 1f, pan);
            else if (knockdown && !other.lastPredictedWasHeavy)
                other.Play(HapticPresets.KnockdownThud, 1f, pan);
        }

        // ---------------- Botín ----------------

        void OnAnyLootGrabbed(PlayerLoot who, bool isDouble, Vector3 position, int points)
        {
            if (who != loot || !IsLocal) return;
            float before = loot.WeightNormalized;
            // Coger no vibra: el anillo de saquear ya da un toque muy leve al completarse (LootPromptUI).

            if (isDouble) Flash(new Color(1f, 0.85f, 0.2f), 0.25f);
            // Casi llena: aviso de peso justo después del "tink".
            if (before >= 0.8f && !loot.IsBagFull) StartCoroutine(Delayed(HapticPresets.BagAlmostFull, 0.14f));
        }

        IEnumerator Delayed(HapticCue cue, float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            if (IsLocal) Play(cue);
        }

        void OnBagFull()
        {
            if (!IsLocal) return;
            Play(HapticPresets.BagFull);
            Haptics.FlashMicLed(controller, 1f);
        }

        void OnLootChanged()
        {
            if (loot == null) return;
            int banked = loot.BankedPoints;
            int gained = lastBanked >= 0 ? banked - lastBanked : 0;
            lastBanked = banked;
            if (gained <= 0 || !IsLocal) return;

            // Vender: la caja registradora cuenta (más tics cuanto más vendes) y cierra con un ka-ching.
            if (cashRoutine != null) StopCoroutine(cashRoutine);
            cashRoutine = StartCoroutine(CashRegister(Mathf.Clamp(gained / 5, 3, 12)));
        }

        IEnumerator CashRegister(int ticks)
        {
            var wait = new WaitForSecondsRealtime(0.05f);
            for (int i = 0; i < ticks; i++)
            {
                Play(HapticPresets.CashTick, 0.8f + 0.4f * i / Mathf.Max(1, ticks - 1), i % 2 == 0 ? 0.3f : 0.5f);
                yield return wait;
            }
            Play(HapticPresets.CashDone);
            Flash(new Color(1f, 0.8f, 0.15f), 0.5f);
            Haptics.For(controller)?.FlashPlayerLeds(0x1F, 0.6f);
            cashRoutine = null;
        }

        // ---------------- Panorama ----------------

        // -1 = a la izquierda en pantalla, 1 = a la derecha (respecto a la cámara, que es lo que ve el jugador).
        float PanFor(PlayerController other) => other != null ? PanFor(other.transform.position) : 0f;

        float PanFor(Vector3 worldPoint) => Haptics.PanFrom(controller.transform, worldPoint);
    }
}
