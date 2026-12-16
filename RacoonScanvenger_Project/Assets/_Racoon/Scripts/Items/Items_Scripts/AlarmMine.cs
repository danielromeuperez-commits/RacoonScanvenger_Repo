using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Despertador plantado en el suelo (AlarmMineEffect). Mientras se arma, un disco a sus pies se rellena en el sentido
    /// de las agujas del reloj y el despertador hace tic-tac; armado, late en rojo con una onda que se expande. Al primero
    /// que lo pisa (servidor, trigger) se le pega: PlayerController.ServerStickAlarm y, en todos los clientes, el modelo
    /// pasa a su barriga (PlayerAlarmStuck.AttachVisual). Quien tiene el chile (invulnerable) lo pisa sin que se le pegue.
    /// Si nadie lo pisa en su tiempo de vida, se apaga.
    /// Los avisos del suelo se llaman «FX_…»: PlayerAlarmStuck no los copia al pegarlo.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [RequireComponent(typeof(Collider))]
    public class AlarmMine : NetworkBehaviour
    {
        [Tooltip("Modelo del despertador (hijo): tiembla con el tic-tac y al estar armado.")]
        [SerializeField] Transform model;

        [Tooltip("M_VFX_ToonFlat: disco de armado y onda.")]
        [SerializeField] Material flatMaterial;

        [Header("Disco del suelo")]
        [SerializeField, Min(0.1f)] float discRadius = 0.5f;
        [SerializeField] Color armingColor = new(1f, 0.78f, 0.25f);
        [SerializeField] Color armingCenterColor = new(1f, 0.93f, 0.6f);
        [SerializeField] Color armedColor = new(1f, 0.32f, 0.3f);
        [SerializeField] Color armedCenterColor = new(1f, 0.62f, 0.55f);
        [SerializeField] Color backColor = new(0.2f, 0.17f, 0.27f);
        [SerializeField] Color rimColor = new(0.12f, 0.1f, 0.18f);

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al plantarlo: «clonc» de dejar el despertador en el suelo.")]
        [SerializeField] Racoon.Feedback.SfxCue placeSfx = new();
        [Tooltip("SFX en cada tic mientras se arma (corto, seco).")]
        [SerializeField] Racoon.Feedback.SfxCue tickSfx = new();
        [Tooltip("SFX al armarse: «clic» de la palanca de la alarma.")]
        [SerializeField] Racoon.Feedback.SfxCue armedSfx = new();

        readonly NetworkVariable<double> armTime = new();
        readonly NetworkVariable<double> endTime = new();
        readonly NetworkVariable<float> armDuration = new(1.5f);

        // Solo servidor.
        float stuckDuration = 6f, stuckSpeedMultiplier = 0.5f;
        bool triggered;

        Transform fxRoot;
        FlatPiece backDisk, fillDisk, rim, wave;
        Vector3 modelBasePosition, modelBaseScale = Vector3.one;
        Quaternion modelBaseRotation = Quaternion.identity;
        bool wasArmed;
        int lastTick = -1;
        float spawnedAt;

        bool IsArmed => IsSpawned && Racoon.GameClock.Now >= armTime.Value;

        void Awake()
        {
            Collider trigger = GetComponent<Collider>();
            trigger.isTrigger = true;
            if (model != null)
            {
                modelBasePosition = model.localPosition;
                modelBaseRotation = model.localRotation;
                modelBaseScale = model.localScale;
            }
        }

        /// <summary>Solo servidor, antes de Spawn.</summary>
        public void ServerSetup(PlayerController placer, float armDelay, float duration, float speedMultiplier, float lifetime)
        {
            double now = Racoon.GameClock.Now;
            armTime.Value = now + armDelay;
            armDuration.Value = Mathf.Max(0.01f, armDelay);
            endTime.Value = now + armDelay + lifetime;
            stuckDuration = duration;
            stuckSpeedMultiplier = speedMultiplier;
        }

        public override void OnNetworkSpawn()
        {
            spawnedAt = Time.time;
            BuildFx();
            placeSfx.Play(transform.position);
        }

        public override void OnDestroy()
        {
            if (fxRoot != null) Destroy(fxRoot.gameObject);
            base.OnDestroy();
        }

        // ---------------- Pisarlo (solo servidor) ----------------

        void OnTriggerStay(Collider other)
        {
            if (!IsServer || triggered || !IsArmed) return;
            PlayerController player = other.GetComponentInParent<PlayerController>();
            if (player == null || !player.IsSpawned || player.IsAlarmStuck || player.IsChiliActive || player.IsHiddenInVent) return;

            triggered = true;
            player.ServerStickAlarm(stuckDuration, stuckSpeedMultiplier);
            StuckClientRpc(player.NetworkObjectId);
            NetworkObject.Despawn(true);
        }

        // Todos los clientes: el despertador pasa a la barriga de quien lo ha pisado (copia visual de este).
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void StuckClientRpc(ulong playerObjectId)
        {
            if (NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(playerObjectId, out NetworkObject playerObject) &&
                playerObject.TryGetComponent(out PlayerAlarmStuck stuck))
                stuck.AttachVisual(gameObject);
        }

        // ---------------- Aspecto (todos) ----------------

        void Update()
        {
            if (!IsSpawned) return;
            double now = Racoon.GameClock.Now;

            if (IsServer && now >= endTime.Value)
            {
                NetworkObject.Despawn(true);
                return;
            }

            float time = Time.time;
            bool armed = now >= armTime.Value;
            UpdateFx(now, time, armed);
            UpdateModel(now, time, armed);

            if (armed && !wasArmed && time - spawnedAt > 0.1f) armedSfx.Play(transform.position);
            wasArmed = armed;
        }

        void UpdateModel(double now, float time, bool armed)
        {
            if (model == null) return;
            float pop = FlatFx.OutBack(Mathf.Clamp01((time - spawnedAt) / 0.3f), 2.4f);
            if (!armed)
            {
                // Tic-tac: un saltito cada medio segundo.
                int tick = Mathf.FloorToInt((float)now * 2f);
                if (tick != lastTick)
                {
                    if (lastTick >= 0) tickSfx.Play(transform.position);
                    lastTick = tick;
                }
                float phase = Mathf.Repeat((float)now * 2f, 1f);
                float hop = Mathf.Exp(-12f * phase) * Mathf.Sin(phase * 30f);
                model.localPosition = modelBasePosition + Vector3.up * (0.03f * Mathf.Max(0f, hop));
                model.localRotation = modelBaseRotation * Quaternion.Euler(0f, 0f, 6f * hop);
                model.localScale = modelBaseScale * pop;
                return;
            }

            // Armado: cada poco suelta un traqueteo corto (la alarma a punto de saltar).
            float rattle = Mathf.Repeat(time * 0.8f, 1f) < 0.18f ? 1f : 0f;
            model.localPosition = modelBasePosition + new Vector3(Mathf.Sin(time * 71f), 0f, Mathf.Sin(time * 63f)) * (0.012f * rattle);
            model.localRotation = modelBaseRotation * Quaternion.Euler(0f, 0f, Mathf.Sin(time * 55f) * 7f * rattle);
            model.localScale = modelBaseScale * pop;
        }

        void BuildFx()
        {
            if (flatMaterial == null || fxRoot != null) return;
            // Fuera de la mina (no gira ni escala con ella). Los nombres «FX_» no viajan al pegarse.
            fxRoot = new GameObject("FX_AlarmMine").transform;
            fxRoot.SetPositionAndRotation(transform.position, Quaternion.identity);
            fxRoot.localScale = Vector3.one * discRadius * 2f;

            backDisk = new FlatPiece("Fondo", fxRoot, FlatMeshes.Arc(0.5f, 0f, 360f, 0.5f, 0f, 64), flatMaterial, 0);
            backDisk.Transform.localPosition = Vector3.up * 0.01f;
            backDisk.Colors(backColor, backColor, rimColor);
            fillDisk = new FlatPiece("Relleno", fxRoot, FlatMeshes.Arc(0.46f, 0f, 360f, 0.46f, 0f, 64), flatMaterial, 1);
            fillDisk.Transform.localPosition = Vector3.up * 0.015f;
            rim = new FlatPiece("Borde", fxRoot, FlatMeshes.Arc(0.5f, 0f, 360f, 0.025f, 0f, 64), flatMaterial, 2);
            rim.Transform.localPosition = Vector3.up * 0.02f;
            rim.Colors(rimColor, rimColor, rimColor);
            wave = new FlatPiece("Onda", fxRoot, FlatMeshes.Arc(0.5f, 0f, 360f, 0.02f, 0f, 64), flatMaterial, 2);
            wave.Transform.localPosition = Vector3.up * 0.02f;
        }

        void UpdateFx(double now, float time, bool armed)
        {
            if (fxRoot == null) return;
            fxRoot.position = transform.position;
            float appear = FlatFx.OutBack(Mathf.Clamp01((time - spawnedAt) / 0.25f), 2f);
            fxRoot.localScale = Vector3.one * (discRadius * 2f * appear);

            if (!armed)
            {
                // Se rellena en el sentido de las agujas del reloj hasta armarse.
                float fill = Mathf.Clamp01(1f - (float)(armTime.Value - now) / armDuration.Value);
                fillDisk.Window(fill <= 0f ? -1f : fill, 0f);
                fillDisk.Colors(armingColor, armingCenterColor, rimColor);
                wave.Visible = false;
                return;
            }

            // Armado: disco rojo lleno que late y una onda que se expande cada segundo.
            fillDisk.Window(1f, 0f);
            float beat = 0.5f + 0.5f * Mathf.Sin(time * Mathf.PI * 2f * 1.6f);
            fillDisk.Colors(Color.Lerp(armedColor, armedCenterColor, beat * 0.4f), armedCenterColor, rimColor);
            float ping = Mathf.Repeat(time, 1f);
            wave.Visible = true;
            wave.Transform.localScale = Vector3.one * (1f + ping * 0.9f);
            Color waveColor = armedColor;
            waveColor.a = 1f - ping;
            wave.Colors(waveColor, waveColor, waveColor);
        }
    }
}
