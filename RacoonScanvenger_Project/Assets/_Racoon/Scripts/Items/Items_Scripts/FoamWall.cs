using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Una bola de espuma del extintor (FoamExtinguisherEffect). Al rociar salen muchas seguidas y juntas forman
    /// muros libres, con la forma que haya dibujado el jugador. El servidor la crea donde cae el chorro y la quita al
    /// acabar su tiempo; el BoxCollider de la raíz frena a jugadores, guardia y proyectiles mientras dura.
    ///
    /// Aspecto (en cada máquina, sin red): unas bolitas vuelan de la boquilla y, al llegar, brota un montón de bolas
    /// de SG_VFX_ToonFoam (variante del humo cartoon: blanca, brillante, temblona) que crece con rebote, aguanta y al
    /// final se rompe en burbujitas. Si alguien se choca, suelta unas bolitas. Sin sonido.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [RequireComponent(typeof(BoxCollider))]
    public class FoamWall : NetworkBehaviour
    {
        [Tooltip("M_VFX_ToonFoam (SG_VFX_ToonFoam).")]
        [SerializeField] Material foamMaterial;

        [Header("Chorro")]
        [Tooltip("Segundos que tardan las bolitas en llegar de la boquilla a la espuma.")]
        [SerializeField, Min(0.02f)] float sprayTime = 0.14f;
        [Tooltip("Bolitas del chorro por bola de espuma.")]
        [SerializeField, Min(0)] int streamCount = 7;
        [Tooltip("Tamaño de las bolitas del chorro (m).")]
        [SerializeField] Vector2 streamSize = new(0.12f, 0.22f);

        [Header("Montón")]
        [Tooltip("Bolas que forman el montón (las primeras, abajo y más gordas).")]
        [SerializeField, Min(2)] int puffCount = 6;
        [Tooltip("Tamaño de las bolas respecto al diámetro del montón, abajo (x) y arriba (y).")]
        [SerializeField] Vector2 puffScale = new(0.95f, 0.7f);
        [Tooltip("Parte de la vida en la que el collider deja de frenar: la espuma ya se está deshaciendo.")]
        [SerializeField, Range(0.5f, 1f)] float solidUntil = 0.93f;

        // Los escribe el servidor ANTES de Spawn (llegan a los clientes con el objeto).
        readonly NetworkVariable<Vector3> source = new();
        readonly NetworkVariable<Vector3> size = new(new Vector3(0.42f, 1f, 0.42f));
        readonly NetworkVariable<double> startTime = new();
        readonly NetworkVariable<float> duration = new(20f);
        readonly NetworkVariable<int> seed = new();

        BoxCollider box;
        ParticleSystem foamSystem, streamSystem;
        bool streamed, popped;

        double Elapsed => Racoon.GameClock.Now - startTime.Value;

        void Awake()
        {
            box = GetComponent<BoxCollider>();
            box.isTrigger = false;
            box.enabled = false;
        }

        /// <summary>Solo servidor, antes de Spawn. <paramref name="blobSize"/> = (radio, alto, radio).</summary>
        public void ServerSetup(PlayerController user, Vector3 nozzle, Vector3 blobSize, float blobDuration)
        {
            source.Value = nozzle;
            size.Value = blobSize;
            duration.Value = blobDuration;
            startTime.Value = Racoon.GameClock.Now;
            seed.Value = Random.Range(1, int.MaxValue);
        }

        public override void OnNetworkSpawn()
        {
            Vector3 s = size.Value;
            // Un poco más estrecho que la bola: las de al lado se solapan y no quedan rendijas raras.
            box.size = new Vector3(s.x * 1.8f, s.y, s.z * 1.8f);
            box.center = new Vector3(0f, s.y * 0.5f, 0f);
            if (foamMaterial != null)
            {
                foamSystem = ToonSmoke.CreateSystem("FX_Foam", transform, foamMaterial, ToonSmoke.CloudMeshes, maxParticles: 16);
                ConfigureFoam(foamSystem);
                streamSystem = ToonSmoke.CreateSystem("FX_FoamStream", transform, foamMaterial, ToonSmoke.CloudMeshes, maxParticles: 24);
                ConfigureStream(streamSystem);
            }
        }

        public override void OnNetworkDespawn()
        {
            // Las bolas se quedan un momento deshaciéndose en su sitio (el objeto de red ya no está).
            if (foamSystem != null)
            {
                foamSystem.transform.SetParent(null, true);
                var main = foamSystem.main;
                main.stopAction = ParticleSystemStopAction.Destroy;
                foamSystem.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                Destroy(foamSystem.gameObject, 3f);
            }
        }

        // Las bolas crecen de golpe con rebote, aguantan y al final el shader las rompe en burbujitas.
        static void ConfigureFoam(ParticleSystem system)
        {
            var main = system.main;
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            var sizeOverLifetime = system.sizeOverLifetime;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.05f), new Keyframe(0.012f, 1.18f), new Keyframe(0.025f, 0.95f), new Keyframe(0.035f, 1f),
                new Keyframe(0.9f, 1f), new Keyframe(1f, 0.85f)));

            var rotation = system.rotationOverLifetime;
            rotation.y = new ParticleSystem.MinMaxCurve(-0.15f, 0.15f);
        }

        // Bolitas que vuelan de la boquilla a la espuma y se deshacen al llegar.
        static void ConfigureStream(ParticleSystem system)
        {
            var main = system.main;
            main.gravityModifier = 0.4f;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            var sizeOverLifetime = system.sizeOverLifetime;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.5f), new Keyframe(0.3f, 1f), new Keyframe(1f, 0.6f)));
        }

        void Update()
        {
            if (!IsSpawned) return;
            float elapsed = (float)Elapsed;
            float life = duration.Value;

            // Servidor: se acabó su tiempo.
            if (IsServer && elapsed >= life)
            {
                NetworkObject.Despawn(true);
                return;
            }

            box.enabled = elapsed >= sprayTime * 0.5f && elapsed < life * solidUntil;

            if (!streamed)
            {
                streamed = true;
                EmitStream();
            }
            if (!popped && elapsed >= sprayTime)
            {
                popped = true;
                EmitFoam(elapsed, life);
            }
        }

        void EmitStream()
        {
            if (streamSystem == null) return;
            Vector3 s = size.Value;
            Vector3 from = source.Value;
            Vector3 target = transform.position + Vector3.up * (s.y * 0.4f);
            for (int i = 0; i < streamCount; i++)
            {
                float flight = sprayTime * Random.Range(0.8f, 1.1f);
                var emit = new ParticleSystem.EmitParams
                {
                    position = from + Random.insideUnitSphere * 0.03f,
                    velocity = (target + Random.insideUnitSphere * 0.15f - from) / flight,
                    startSize = Random.Range(streamSize.x, streamSize.y),
                    startLifetime = flight * Random.Range(1.1f, 1.4f),
                    applyShapeToPosition = false,
                };
                streamSystem.Emit(emit, 1);
            }
        }

        // Montón: una corona de bolas gordas abajo y las demás encima, más pequeñas, hasta la altura de la espuma.
        void EmitFoam(float elapsed, float life)
        {
            if (foamSystem == null) return;
            var random = new System.Random(seed.Value);
            float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);

            Vector3 s = size.Value;
            float diameter = s.x * 2f;
            int bottom = Mathf.Max(2, puffCount / 2);
            for (int i = 0; i < puffCount; i++)
            {
                bool low = i < bottom;
                float up = low ? 0f : (i - bottom + 1f) / (puffCount - bottom);
                float puff = diameter * Mathf.Lerp(puffScale.x, puffScale.y, up) * Range(0.88f, 1.12f);
                float angle = (low ? i / (float)bottom : Range(0f, 1f)) * Mathf.PI * 2f + Range(-0.3f, 0.3f);
                float ring = (low ? 0.35f : 0.18f) * s.x;
                Vector3 local = new(Mathf.Cos(angle) * ring, Mathf.Lerp(puff * 0.42f, s.y - puff * 0.38f, up), Mathf.Sin(angle) * ring);
                var emit = new ParticleSystem.EmitParams
                {
                    position = transform.position + local,
                    velocity = Vector3.zero,
                    startSize = puff,
                    startLifetime = Mathf.Max(0.5f, life - elapsed + 0.2f),
                    rotation3D = new Vector3(0f, Range(0f, 360f), 0f),
                    applyShapeToPosition = false,
                };
                foamSystem.Emit(emit, 1);
            }
        }

        // Alguien se choca (solo se entera la máquina que mueve a ese jugador): suelta unas bolitas.
        void OnCollisionEnter(Collision collision)
        {
            if (streamSystem == null || collision.contactCount == 0) return;
            if (collision.collider.GetComponentInParent<PlayerController>() == null) return;
            ContactPoint contact = collision.GetContact(0);
            for (int i = 0; i < 4; i++)
            {
                var emit = new ParticleSystem.EmitParams
                {
                    position = contact.point + Random.insideUnitSphere * 0.1f,
                    velocity = (contact.normal * -1.2f + Random.insideUnitSphere + Vector3.up * 1.5f),
                    startSize = Random.Range(0.08f, 0.16f),
                    startLifetime = Random.Range(0.35f, 0.55f),
                    applyShapeToPosition = false,
                };
                streamSystem.Emit(emit, 1);
            }
        }
    }
}
