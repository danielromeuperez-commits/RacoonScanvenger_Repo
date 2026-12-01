using System.Collections;
using Racoon.Feedback.Vibration;
using Racoon.Items;
using Racoon.VFX;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Vibración "de mundo abierto" del jugador: sientes el gameplay en las manos. SOLO en la máquina del dueño y si
    /// juega con mando (todo pasa por <see cref="Haptics"/>, que filtra y mezcla).
    ///
    ///  Motores
    ///   - Pisadas (pie izquierdo / derecho en cada lado del mando), más pesadas cuanto más llena la bolsa.
    ///   - Dash, rebote contra paredes, resbalón, levantarse, machacar para levantarse.
    ///   - Puñetazo: al aire, carga con tensión creciente + clic de "listo", descarga del cargado.
    ///   - Golpes recibidos con dirección (el lado del mando por el que te llega) y escala del combo; derribo con caída.
    ///   - Golpe que conecta (hit confirm) para el que pega, sincronizado con los impact frames.
    ///   - Saquear (x2 con brillo), bolsa llena, vender (caja registradora), objeto rechazado, cambiar de objeto.
    ///   - Latido cuando te quedas sin estamina; zumbido con bebida energética; chisporroteo con el chili.
    ///   - Últimos 10 s de partida (tic por segundo) y final.
    ///  Gatillo R2 (correr) en DualSense
    ///   - Resistencia tipo pedal que sube al gastar estamina y con el peso de la bolsa; duro al agotarte;
    ///     bloqueado en el suelo; libre y zumbando con la bebida energética.
    ///  Barra de luz (DualSense / DualShock 4)
    ///   - Color del jugador; destello al recibir golpes; respira apagada cuando estás agotado.
    ///
    /// Se añade solo a cada jugador al aparecer (no hay que ponerlo en el prefab). Si se pone a mano, se usa ese.
    /// </summary>
    public class PlayerHaptics : MonoBehaviour
    {
        [Tooltip("Multiplica toda la vibración de este jugador (encima del ajuste global Haptics.Intensity).")]
        [SerializeField, Range(0f, 2f)] float intensity = 1f;
        [Tooltip("Pisadas. Son un susurro a propósito: con la bolsa vacía apenas se notan al correr; lo que se siente " +
                 "de verdad es el PESO de la bolsa en cada paso. 0 = sin pisadas.")]
        [SerializeField, Range(0f, 2f)] float footsteps = 1f;
        [Tooltip("Por debajo de este llenado de bolsa (0-1) no se siente el peso en las pisadas.")]
        [SerializeField, Range(0f, 1f)] float stepWeightFrom = 0.35f;
        [Tooltip("Gatillo adaptativo de correr (DualSense).")]
        [SerializeField] bool runTrigger = true;

        PlayerController controller;
        PlayerLoot loot;
        FootstepVFX steps;
        PlayerVFX vfx;
        MatchTimer timer;
        float nextTimerSearch;

        readonly object chargeKey = new();
        readonly object energyKey = new();
        readonly object chiliKey = new();
        readonly object dizzyKey = new();
        readonly object runTriggerKey = new();
        readonly object lockTriggerKey = new();

        bool chargeReadyPlayed;
        float nextHeartbeat;
        int lastBanked = -1;
        int lastTimerSecond = -1;
        bool matchEndPlayed;
        Coroutine cashRoutine;

        bool IsLocal => controller != null && controller.IsSpawned && controller.IsOwner;

        // ---------------- Montaje automático ----------------

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Bootstrap()
        {
            PlayerController.AnySpawned -= Attach;
            PlayerController.AnySpawned += Attach;
        }

        static void Attach(PlayerController player)
        {
            if (player != null && player.GetComponentInChildren<PlayerHaptics>(true) == null)
                player.gameObject.AddComponent<PlayerHaptics>();
        }

        // ---------------- Ciclo de vida ----------------

        void Awake()
        {
            controller = GetComponentInParent<PlayerController>();
            if (controller == null) return;
            loot = controller.GetComponent<PlayerLoot>();
            steps = controller.GetComponentInChildren<FootstepVFX>(true);
            vfx = controller.GetComponentInChildren<PlayerVFX>(true);
        }

        void OnEnable()
        {
            if (controller == null) return;
            controller.onLightHit.AddListener(OnLightHit);
            controller.onHeavyHit.AddListener(OnHeavyHit);
            controller.onDash.AddListener(OnDash);
            controller.StateChanged += OnStateChanged;
            controller.ActionStarted += OnActionStarted;
            controller.Bumped += OnBumped;
            controller.ItemRecoveryMashed += OnRecoveryMashed;
            controller.ItemRecoveryFinished += OnRecoveryFinished;
            controller.ItemUseRefused += OnItemRefused;
            if (loot != null)
            {
                loot.BagFullRejected += OnBagFull;
                loot.LootChanged += OnLootChanged;
            }
            PlayerLoot.AnyLootGrabbed += OnAnyLootGrabbed;
            if (steps != null) steps.Stepped += OnStepped;
        }

        void OnDisable()
        {
            if (controller != null)
            {
                controller.onLightHit.RemoveListener(OnLightHit);
                controller.onHeavyHit.RemoveListener(OnHeavyHit);
                controller.onDash.RemoveListener(OnDash);
                controller.StateChanged -= OnStateChanged;
                controller.ActionStarted -= OnActionStarted;
                controller.Bumped -= OnBumped;
                controller.ItemRecoveryMashed -= OnRecoveryMashed;
                controller.ItemRecoveryFinished -= OnRecoveryFinished;
                controller.ItemUseRefused -= OnItemRefused;
            }
            if (loot != null)
            {
                loot.BagFullRejected -= OnBagFull;
                loot.LootChanged -= OnLootChanged;
            }
            PlayerLoot.AnyLootGrabbed -= OnAnyLootGrabbed;
            if (steps != null) steps.Stepped -= OnStepped;
            if (timer != null) timer.MatchEnded -= OnMatchEnded;

            ClearAll();
        }

        void ClearAll()
        {
            Haptics.ClearContinuous(chargeKey, true);
            Haptics.ClearContinuous(energyKey, true);
            Haptics.ClearContinuous(chiliKey, true);
            Haptics.ClearContinuous(dizzyKey, true);
            Haptics.ClearTrigger(runTriggerKey);
            Haptics.ClearTrigger(lockTriggerKey);
            if (controller != null && controller.IsOwner) Haptics.SetLight(controller, null);
        }

        void Play(HapticCue cue, float strength = 1f, float pan = 0f) =>
            Haptics.Play(controller, cue, strength * intensity, pan);

        // ---------------- Bucle (solo el dueño) ----------------

        void Update()
        {
            if (!IsLocal) return;

            UpdateCharge();
            UpdateStamina();
            UpdateStatus();
            UpdateTriggers();
            UpdateLight();
            UpdateTimer();
        }

        void UpdateCharge()
        {
            if (controller.IsChargingPunch)
            {
                // Tensión que crece: más fuerte y con un temblor cada vez más rápido.
                float c = controller.PunchChargeNormalized;
                // Empieza en nada y solo al final se hace notar: así el "listo" y la descarga destacan.
                Haptics.SetContinuous(controller, chargeKey,
                    0.10f * c * c * intensity, (0.02f + 0.14f * c * c) * intensity, 18f,
                    pulseHz: 8f + 20f * c, pulseDuty: 0.6f, lowHz: 90f + 60f * c, highHz: 240f + 200f * c);
                if (c >= 0.999f && !chargeReadyPlayed)
                {
                    chargeReadyPlayed = true;
                    Play(HapticPresets.ChargeReady);
                }
            }
            else
            {
                Haptics.SetContinuous(controller, chargeKey, 0f, 0f, 30f);
                chargeReadyPlayed = false;
            }
        }

        void UpdateStamina()
        {
            // Latido: agotado = fuerte y rápido; con poca estamina, uno flojo para avisar.
            float stamina = controller.StaminaNormalized;
            bool exhausted = controller.IsExhausted;
            if (!exhausted && stamina > 0.25f) return;
            if (Time.unscaledTime < nextHeartbeat) return;

            float strength = exhausted ? 1f : Mathf.InverseLerp(0.25f, 0f, stamina) * 0.5f;
            nextHeartbeat = Time.unscaledTime + (exhausted ? 0.62f : 0.9f);
            if (strength > 0.15f) Play(HapticPresets.Heartbeat, strength);
        }

        void UpdateStatus()
        {
            // Bebida energética: un zumbido eléctrico muy fino en la derecha.
            bool energized = controller.IsEnergized;
            Haptics.SetContinuous(controller, energyKey, 0f, energized ? 0.035f * intensity : 0f, 6f,
                jitter: 0.6f, highHz: 600f);

            // Chili: chisporroteo irregular.
            bool chili = controller.IsChiliActive;
            Haptics.SetContinuous(controller, chiliKey, 0f, chili ? 0.05f * intensity : 0f, 6f,
                jitter: 0.95f, lowHz: 80f, highHz: 700f);

            // En el suelo mareado: un balanceo lento.
            bool dizzy = controller.State.IsGrounded();
            Haptics.SetContinuous(controller, dizzyKey, dizzy ? 0.05f * intensity : 0f, 0f, 4f,
                pulseHz: 2.2f, pulseDuty: 0.45f, lowHz: 50f);
        }

        void UpdateTriggers()
        {
            if (!runTrigger)
            {
                Haptics.ClearTrigger(runTriggerKey);
                Haptics.ClearTrigger(lockTriggerKey);
                return;
            }

            // Sin control (golpe, derribo, aturdido): el gatillo de correr se bloquea.
            if (controller.State.IsStun())
                Haptics.SetTrigger(controller, TriggerSide.Right, lockTriggerKey, TriggerEffect.Feedback(0, 8), 10);
            else
                Haptics.ClearTrigger(lockTriggerKey);

            TriggerEffect run;
            if (controller.IsEnergized)
            {
                // Energía infinita: gatillo suelto que vibra al apretar.
                run = TriggerEffect.Vibration(3, 2, 45);
            }
            else if (controller.IsExhausted)
            {
                // Agotado: duro desde el principio, no te deja "acelerar".
                run = TriggerEffect.Feedback(0, 7);
            }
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

        void UpdateLight()
        {
            HapticDevice device = Haptics.For(controller);
            if (device == null || !device.SupportsLight) return;

            Color color = vfx != null ? vfx.WindTint : Color.white;
            if (color.maxColorComponent < 0.05f) color = Color.white;
            if (controller.IsExhausted)
                color *= 0.25f + 0.2f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f));
            else if (controller.IsEnergized)
                color = Color.Lerp(color, Color.white, 0.25f + 0.25f * Mathf.PerlinNoise(Time.unscaledTime * 8f, 0f));
            color.a = 1f;
            device.SetLight(color);
            device.SetPlayerNumber((int)(controller.OwnerClientId % 4) + 1);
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
        }

        void OnMatchEnded()
        {
            if (!IsLocal || matchEndPlayed) return;
            matchEndPlayed = true;
            Play(HapticPresets.MatchEnd);
        }

        // ---------------- Locomoción ----------------

        void OnStepped(bool right, float speed)
        {
            if (!IsLocal || footsteps <= 0f) return;
            PlayerState state = controller.State;
            if (state != PlayerState.Walk && state != PlayerState.Run && !state.IsAction()) return;
            if (state.IsStun() || state == PlayerState.Dash) return;

            float pan = right ? 0.5f : -0.5f;
            bool running = speed > 0.5f;

            // Sin peso: solo un roce al correr (andar no vibra).
            if (running) Play(HapticPresets.StepRun, footsteps, pan);

            // Con la bolsa cargada cada pisada pesa: grave y blando, más cuanto más llevas.
            float weight = loot != null ? loot.WeightNormalized : 0f;
            float load = Mathf.InverseLerp(stepWeightFrom, 1f, weight);
            if (load > 0f) Play(HapticPresets.StepWeight, footsteps * load * (running ? 1f : 0.6f), pan);
        }

        void OnDash(Vector3 direction)
        {
            if (!IsLocal) return;
            Play(HapticPresets.Dash, 1f, PanFor(controller.transform.position + direction));
        }

        void OnBumped()
        {
            if (!IsLocal) return;
            Play(HapticPresets.Bump, 1f, PanFor(controller.transform.position + controller.transform.forward));
        }

        void OnStateChanged(PlayerState previous, PlayerState current)
        {
            if (!IsLocal) return;
            if (current == PlayerState.Downed && previous != PlayerState.Downed) Play(HapticPresets.Slip);
            if (previous.IsGrounded() && !current.IsGrounded()) Play(HapticPresets.GetUp);
        }

        void OnRecoveryMashed(float progress)
        {
            if (IsLocal) Play(HapticPresets.RecoveryMash, 0.6f + 0.8f * progress);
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
                case PlayerState.UseItem: Play(HapticPresets.UseItem); break;
                case PlayerState.SwitchItem: Play(HapticPresets.SwitchItem, 1f, 0.4f); break;
            }
        }

        void OnItemRefused(ItemData _)
        {
            if (IsLocal) Play(HapticPresets.Refused);
        }

        // ---------------- Golpes ----------------

        void OnLightHit(PlayerController attacker, int hitNumber)
        {
            if (IsLocal)
            {
                // El 2º del combo pega más.
                Play(HapticPresets.HitLight, 1f + 0.4f * Mathf.Max(0, hitNumber - 1), PanFor(attacker));
                FlashHit(new Color(1f, 0.85f, 0.7f), 0.25f);
            }
            Confirm(attacker, HapticPresets.HitConfirm, controller.LastHitWasCharged ? 1.3f : 1f);
        }

        void OnHeavyHit(PlayerController attacker)
        {
            if (IsLocal)
            {
                Play(HapticPresets.HitHeavy, 1f, PanFor(attacker));
                FlashHit(new Color(1f, 0.2f, 0.15f), 0.6f);
            }
            Confirm(attacker, HapticPresets.HitConfirmHeavy, 1f);
        }

        // El que pega lo siente en SU máquina (Haptics filtra: solo si el atacante es el jugador local).
        void Confirm(PlayerController attacker, HapticCue cue, float strength)
        {
            if (attacker == null || !attacker.IsSpawned || !attacker.IsOwner) return;
            PlayerHaptics other = attacker.GetComponentInChildren<PlayerHaptics>();
            float gain = other != null ? other.intensity : 1f;
            Haptics.Play(attacker, cue, strength * gain, PanFrom(attacker.transform, controller.transform.position));
        }

        void FlashHit(Color color, float duration)
        {
            HapticDevice device = Haptics.For(controller);
            if (device != null && device.SupportsLight) device.FlashLight(color, duration);
        }

        // ---------------- Botín ----------------

        void OnAnyLootGrabbed(PlayerLoot who, bool isDouble, Vector3 position, int points)
        {
            if (who != loot || !IsLocal) return;
            float strength = 0.7f + 0.5f * Mathf.Clamp01(points / 30f);
            Play(isDouble ? HapticPresets.LootGrabDouble : HapticPresets.LootGrab, strength, PanFor(position));
        }

        void OnBagFull()
        {
            if (IsLocal) Play(HapticPresets.BagFull);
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
            cashRoutine = StartCoroutine(CashRegister(Mathf.Clamp(gained / 5, 3, 14)));
        }

        IEnumerator CashRegister(int ticks)
        {
            var wait = new WaitForSecondsRealtime(0.05f);
            for (int i = 0; i < ticks; i++)
            {
                Play(HapticPresets.CashTick, 0.7f + 0.5f * i / Mathf.Max(1, ticks - 1), i % 2 == 0 ? 0.3f : 0.5f);
                yield return wait;
            }
            Play(HapticPresets.CashDone);
            cashRoutine = null;
        }

        // ---------------- Panorama ----------------

        // -1 = a la izquierda en pantalla, 1 = a la derecha (respecto a la cámara, que es lo que ve el jugador).
        float PanFor(PlayerController other) =>
            other != null ? PanFor(other.transform.position) : 0f;

        float PanFor(Vector3 worldPoint) => PanFrom(controller.transform, worldPoint);

        static float PanFrom(Transform from, Vector3 worldPoint)
        {
            Camera cam = Camera.main;
            Vector3 right = cam != null ? cam.transform.right : from.right;
            right.y = 0f;
            Vector3 dir = worldPoint - from.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f || right.sqrMagnitude < 0.0001f) return 0f;
            return Mathf.Clamp(Vector3.Dot(dir.normalized, right.normalized), -1f, 1f);
        }
    }
}
