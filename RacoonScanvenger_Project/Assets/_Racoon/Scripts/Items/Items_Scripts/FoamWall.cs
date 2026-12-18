using System.Collections.Generic;
using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Un montón de espuma del extintor (FoamExtinguisherEffect). El servidor deja uno donde cae el chorro y, si el
    /// chorro sigue cayendo ahí, lo hace crecer (<see cref="ServerGrow"/>): más ancho, más alto y frena más. Muchos
    /// juntos forman charcos y barreras con la forma que haya dibujado el jugador. No bloquea (sin collider): quien lo
    /// pisa va más lento, jugadores y guardia. Cada máquina lo mira con <see cref="SpeedMultiplierAt"/> para lo que
    /// mueve ella (el dueño, su jugador; el servidor, el guardia), así que no hay tirones de red.
    ///
    /// Aspecto (en cada máquina, sin red): bolas de SG_VFX_ToonFoam de tamaños y alturas distintas, que brotan con
    /// rebote, se hinchan al crecer y al final se rompen en burbujitas. Las que alguien pisa se hunden y dejan un surco
    /// que se va cerrando. El chorro, las salpicaduras y los restos en las patas los pone PlayerFoamFX. Sin sonido.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class FoamWall : NetworkBehaviour
    {
        [Tooltip("M_VFX_ToonFoam (SG_VFX_ToonFoam).")]
        [SerializeField] Material foamMaterial;

        [Header("Montón")]
        [Tooltip("Radio (x) y alto (y) recién caído, con una sola ración de espuma (m).")]
        [SerializeField] Vector2 smallSize = new(0.5f, 0.34f);
        [Tooltip("Radio y alto con el montón lleno (m). El mapache mide ~0,8: más bajo que él, para que se le vea.")]
        [SerializeField] Vector2 bigSize = new(0.8f, 0.56f);
        [Tooltip("Raciones que caben en un montón; a partir de ahí la espuma se derrama al lado.")]
        [SerializeField, Min(1f)] float maxAmount = 6f;
        [Tooltip("Bolas con las que nace el montón y con las que acaba (al crecer brotan más).")]
        [SerializeField] Vector2Int puffs = new(6, 10);
        [Tooltip("Segundos que tarda el chorro en llegar: la espuma brota justo entonces.")]
        [SerializeField, Min(0f)] float sprayTime = 0.14f;

        [Header("Frenado")]
        [Tooltip("Velocidad de quien va por dentro, recién caído (x) y con el montón lleno (y). 0,4 = al 40 %.")]
        [SerializeField] Vector2 speedMultiplier = new(0.45f, 0.28f);
        [Tooltip("Parte de la vida en la que deja de frenar: la espuma ya se está deshaciendo.")]
        [SerializeField, Range(0.5f, 1f)] float solidUntil = 0.93f;

        [Header("Surco")]
        [Tooltip("Radio alrededor de los pies en el que se hunden las bolas (m).")]
        [SerializeField, Min(0.05f)] float crushRadius = 0.34f;
        [Tooltip("Segundos que tarda en cerrarse el surco.")]
        [SerializeField, Min(0.1f)] float crushRecovery = 7f;

        // Los escribe el servidor (los primeros, ANTES de Spawn: llegan a los clientes con el objeto).
        readonly NetworkVariable<double> startTime = new();
        readonly NetworkVariable<double> endTime = new();
        readonly NetworkVariable<float> duration = new(20f);
        readonly NetworkVariable<float> amount = new(1f);
        readonly NetworkVariable<int> seed = new();

        // Una bola del montón: sitio y tamaño en proporción al montón, y su animación en esta máquina.
        struct Puff
        {
            public float angle, ring, height, size, yaw;
            public float born, crush;
        }

        const int MaxPuffs = 16;
        static readonly List<FoamWall> all = new();
        static readonly List<Vector3> walkers = new();
        static int walkersFrame = -1;
        static Enemy_logic[] guards = System.Array.Empty<Enemy_logic>();
        static float nextGuardSearch;

        ParticleSystem foamSystem;
        readonly Puff[] layout = new Puff[MaxPuffs];
        readonly ParticleSystem.Particle[] particles = new ParticleSystem.Particle[MaxPuffs];
        int bornCount;
        float shownAmount, swell;
        bool dirty;

        public Material FoamMaterial => foamMaterial;
        /// <summary>Radio de un montón recién caído (para el anillo de apuntado).</summary>
        public float SmallRadius => smallSize.x;

        double Elapsed => Racoon.GameClock.Now - startTime.Value;
        float Fullness(float value) => maxAmount > 1f ? Mathf.Sqrt(Mathf.Clamp01((value - 1f) / (maxAmount - 1f))) : 1f;
        Vector2 SizeFor(float value) => Vector2.Lerp(smallSize, bigSize, Fullness(value));

        public bool IsFull => amount.Value >= maxAmount - 0.001f;

        bool Slows => Elapsed >= sprayTime && endTime.Value - Racoon.GameClock.Now > duration.Value * (1f - solidUntil);

        bool Contains(Vector3 feet)
        {
            Vector2 size = SizeFor(amount.Value);
            Vector3 offset = feet - transform.position;
            return Mathf.Abs(offset.y) < size.y && offset.x * offset.x + offset.z * offset.z < size.x * size.x;
        }

        /// <summary>
        /// Lo que frena la espuma a quien tenga los pies en <paramref name="feet"/>: 1 = nada. Varios montones juntos no
        /// se acumulan (manda el que más frena).
        /// </summary>
        public static float SpeedMultiplierAt(Vector3 feet)
        {
            float multiplier = 1f;
            foreach (FoamWall foam in all)
            {
                float own = Mathf.Lerp(foam.speedMultiplier.x, foam.speedMultiplier.y, foam.Fullness(foam.amount.Value));
                if (own < multiplier && foam.Contains(feet) && foam.Slows) multiplier = own;
            }
            return multiplier;
        }

        /// <summary>El montón que pisa quien tenga ahí los pies (null = ninguno). Todas las máquinas.</summary>
        public static FoamWall At(Vector3 feet)
        {
            foreach (FoamWall foam in all)
                if (foam.Contains(feet) && foam.Slows) return foam;
            return null;
        }

        /// <summary>El montón más cercano a <paramref name="point"/> a menos de <paramref name="range"/> (null = ninguno).</summary>
        public static FoamWall Nearest(Vector3 point, float range)
        {
            FoamWall best = null;
            float bestDistance = range * range;
            foreach (FoamWall foam in all)
            {
                Vector3 offset = foam.transform.position - point;
                if (Mathf.Abs(offset.y) > 0.4f) continue;
                offset.y = 0f;
                if (offset.sqrMagnitude >= bestDistance) continue;
                bestDistance = offset.sqrMagnitude;
                best = foam;
            }
            return best;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            all.Clear();
            walkers.Clear();
            walkersFrame = -1;
            guards = System.Array.Empty<Enemy_logic>();
            nextGuardSearch = 0f;
        }

        // ---------------- Solo servidor ----------------

        /// <summary>Antes de Spawn. <paramref name="servings"/> = raciones de espuma con las que nace.</summary>
        public void ServerSetup(float servings, float life)
        {
            duration.Value = life;
            startTime.Value = Racoon.GameClock.Now;
            endTime.Value = startTime.Value + life;
            amount.Value = Mathf.Clamp(servings, 1f, maxAmount);
            seed.Value = Random.Range(1, int.MaxValue);
        }

        /// <summary>Le cae más espuma encima: crece (si cabe) y vuelve a contar su tiempo desde el principio.</summary>
        public void ServerGrow(float servings)
        {
            if (!IsServer || !IsSpawned) return;
            amount.Value = Mathf.Min(maxAmount, amount.Value + servings);
            endTime.Value = Racoon.GameClock.Now + duration.Value;
        }

        // ---------------- Todas las máquinas ----------------

        public override void OnNetworkSpawn()
        {
            all.Add(this);
            amount.OnValueChanged += OnAmountChanged;
            endTime.OnValueChanged += OnEndTimeChanged;
            shownAmount = amount.Value;
            BuildLayout();
            if (foamMaterial == null) return;
            foamSystem = ToonSmoke.CreateSystem("FX_Foam", transform, foamMaterial, ToonSmoke.CloudMeshes, maxParticles: MaxPuffs);
            ConfigureFoam(foamSystem);
        }

        public override void OnNetworkDespawn()
        {
            all.Remove(this);
            amount.OnValueChanged -= OnAmountChanged;
            endTime.OnValueChanged -= OnEndTimeChanged;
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

        public override void OnDestroy()
        {
            all.Remove(this);
            base.OnDestroy();
        }

        void OnAmountChanged(float _, float __)
        {
            swell = 1f;
            dirty = true;
        }

        void OnEndTimeChanged(double _, double __) => dirty = true;

        // Sitio, para todas las bolas posibles: la primera en el centro y las demás en espiral hacia fuera, desordenadas.
        // Sale de la semilla: igual en todas las máquinas.
        void BuildLayout()
        {
            var random = new System.Random(seed.Value);
            float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);
            float start = Range(0f, Mathf.PI * 2f);
            for (int i = 0; i < MaxPuffs; i++)
            {
                float ring = i == 0 ? Range(0f, 0.15f) : Mathf.Lerp(0.42f, 0.78f, Mathf.Repeat(i * 0.618f, 1f)) * Range(0.85f, 1.12f);
                layout[i] = new Puff
                {
                    angle = start + i * 2.39996f + Range(-0.35f, 0.35f),
                    ring = ring,
                    // Cúpula irregular: alta en el centro, baja en el borde.
                    height = (1f - 0.62f * ring * ring) * Range(0.72f, 1.15f),
                    size = (i == 0 ? Range(1f, 1.15f) : Range(0.58f, 1.02f)) * Mathf.Lerp(1.05f, 0.82f, ring),
                    yaw = Range(0f, 360f),
                    born = -1f,
                };
            }
        }

        // El tamaño lo lleva este script (brote, crecer, hundirse); aquí solo se encoge un poco al deshacerse.
        static void ConfigureFoam(ParticleSystem system)
        {
            var main = system.main;
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            var sizeOverLifetime = system.sizeOverLifetime;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 1f, 0f, 0f), new Keyframe(0.88f, 1f, 0f, 0f), new Keyframe(1f, 0.85f)));

            var rotation = system.rotationOverLifetime;
            rotation.y = new ParticleSystem.MinMaxCurve(-0.12f, 0.12f);
        }

        void Update()
        {
            if (!IsSpawned) return;

            // Servidor: se acabó su tiempo.
            if (IsServer && Racoon.GameClock.Now >= endTime.Value)
            {
                NetworkObject.Despawn(true);
                return;
            }
            if (foamSystem == null || Elapsed < sprayTime) return;

            float dt = Time.deltaTime;
            if (!Mathf.Approximately(shownAmount, amount.Value))
            {
                shownAmount = Mathf.MoveTowards(shownAmount, amount.Value, dt * 9f);
                dirty = true;
            }
            if (swell > 0f)
            {
                swell = Mathf.MoveTowards(swell, 0f, dt / 0.22f);
                dirty = true;
            }
            SproutPuffs();
            UpdateCrush(dt);
            if (dirty) ApplyPuffs();
        }

        void SproutPuffs()
        {
            int wanted = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(puffs.x, puffs.y, Fullness(shownAmount))), 1, MaxPuffs);
            for (; bornCount < wanted; bornCount++)
            {
                // No todas a la vez: brotan atropelladas.
                layout[bornCount].born = Time.time + (bornCount < puffs.x ? bornCount * 0.018f : 0f);
                var emit = new ParticleSystem.EmitParams
                {
                    position = transform.position,
                    velocity = Vector3.zero,
                    startSize = 0.001f,
                    startLifetime = duration.Value + 0.2f,
                    rotation3D = new Vector3(0f, layout[bornCount].yaw, 0f),
                    applyShapeToPosition = false,
                };
                foamSystem.Emit(emit, 1);
                dirty = true;
            }
        }

        // Pies que pueden aplastar espuma este frame (jugadores y guardias), una vez para todos los montones.
        static List<Vector3> Walkers()
        {
            if (walkersFrame == Time.frameCount) return walkers;
            walkersFrame = Time.frameCount;
            walkers.Clear();
            foreach (PlayerController player in PlayerController.All)
                if (player != null) walkers.Add(player.transform.position);
            if (Time.time >= nextGuardSearch)
            {
                nextGuardSearch = Time.time + 1f;
                guards = FindObjectsByType<Enemy_logic>(FindObjectsSortMode.None);
            }
            foreach (Enemy_logic guard in guards)
                if (guard != null) walkers.Add(guard.Feet);
            return walkers;
        }

        // Lo pisado se hunde rápido y se va cerrando despacio.
        void UpdateCrush(float dt)
        {
            Vector2 size = SizeFor(shownAmount);
            float reach = size.x + crushRadius;
            for (int i = 0; i < bornCount; i++)
            {
                if (layout[i].crush <= 0f) continue;
                layout[i].crush = Mathf.MoveTowards(layout[i].crush, 0f, dt / crushRecovery);
                dirty = true;
            }
            foreach (Vector3 feet in Walkers())
            {
                Vector3 offset = feet - transform.position;
                if (Mathf.Abs(offset.y) > size.y || offset.x * offset.x + offset.z * offset.z > reach * reach) continue;
                for (int i = 0; i < bornCount; i++)
                {
                    Vector3 local = Flat(layout[i], size);
                    float dx = local.x - offset.x, dz = local.z - offset.z;
                    float press = 1f - Mathf.Sqrt(dx * dx + dz * dz) / crushRadius;
                    if (press <= 0f) continue;
                    press = Mathf.Min(1f, press * 2f);
                    if (press <= layout[i].crush) continue;
                    layout[i].crush = Mathf.MoveTowards(layout[i].crush, press, dt * 9f);
                    dirty = true;
                }
            }
        }

        static Vector3 Flat(in Puff puff, Vector2 size) =>
            new(Mathf.Cos(puff.angle) * puff.ring * size.x * 0.8f, 0f, Mathf.Sin(puff.angle) * puff.ring * size.x * 0.8f);

        void ApplyPuffs()
        {
            dirty = false;
            Vector2 size = SizeFor(shownAmount);
            float life = duration.Value + 0.2f;
            float remaining = Mathf.Clamp((float)(endTime.Value - Racoon.GameClock.Now) + 0.2f, 0.05f, life);
            // Al recibir más espuma todo el montón se hincha un momento.
            float puffUp = 1f + 0.1f * Mathf.Sin(swell * Mathf.PI);

            int count = Mathf.Min(foamSystem.GetParticles(particles), bornCount);
            for (int i = 0; i < count; i++)
            {
                Puff puff = layout[i];
                float age = (Time.time - puff.born) / 0.3f;
                float pop = age <= 0f ? 0f : FlatFx.OutBack(Mathf.Clamp01(age), 2.4f);
                if (age < 1f) dirty = true;

                float diameter = size.x * puff.size * pop * puffUp * Mathf.Lerp(1f, 0.5f, puff.crush);
                Vector3 local = Flat(puff, size);
                // La parte de arriba de la bola llega a la altura de la cúpula, sin despegarse del suelo; pisada, se hunde.
                float top = size.y * puff.height * puffUp * Mathf.Lerp(1f, 0.35f, puff.crush);
                local.y = Mathf.Clamp(top - diameter * 0.42f, diameter * 0.12f, diameter * 0.45f);
                particles[i].position = transform.position + local;
                particles[i].startSize = Mathf.Max(0.001f, diameter);
                particles[i].startLifetime = life;
                particles[i].remainingLifetime = remaining;
            }
            foamSystem.SetParticles(particles, count);
        }
    }
}
