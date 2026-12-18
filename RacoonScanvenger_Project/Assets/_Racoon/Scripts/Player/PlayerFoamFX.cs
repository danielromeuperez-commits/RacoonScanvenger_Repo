using Racoon.Feedback.Vibration;
using Racoon.Items;
using Racoon.VFX;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Lo que se ve y se siente de la espuma del extintor en un jugador, aparte de los montones (FoamWall):
    ///  - Rociando (PlayerController.IsSpraying), en todas las máquinas: chorro continuo de la boquilla a donde cae,
    ///    rebotes de espuma en el suelo y el mapache echado hacia atrás, temblando. Con el depósito casi vacío el chorro
    ///    tose, y al vaciarse escupe las últimas bolitas.
    ///  - Pisando espuma, en todas: salpica a cada paso y, al salir, se lleva restos pegados en las patas que va soltando.
    ///  - La persona que lo lleva: el mando vibra con el chorro y con cada paso blando.
    /// Sin sonido. No es de red: todo sale de lo que ya sabe cada máquina. Lo añade PlayerController al despertar.
    /// </summary>
    public class PlayerFoamFX : MonoBehaviour
    {
        // Chorro
        const float JetRate = 170f, FlightTime = 0.16f;
        const float ModelShake = 0.16f, LeanBack = -8f;
        // Por debajo de esta parte del depósito el chorro tose: a golpes, cada vez con más huecos.
        const float CoughLevel = 0.22f, CoughHz = 5.5f;
        // Pasos
        const float StepDistance = 0.42f;
        const float LegFoamTime = 2.4f;

        PlayerController controller;
        PlayerInventory inventory;
        PlayerAnimatorDriver animatorDriver;
        Material material;
        ParticleSystem jet, bits, legs;
        readonly object rumbleKey = new();
        readonly object triggerKey = new();

        Vector3 landing, lastFeet;
        Vector3 lastNozzle;
        float jetBudget, splashTimer, walked, legTimer, dripDistance, lastRemaining = 1f;
        bool wasSpraying, inFoam, rumbling;

        void Awake()
        {
            controller = GetComponent<PlayerController>();
            inventory = GetComponent<PlayerInventory>();
            animatorDriver = GetComponentInChildren<PlayerAnimatorDriver>(true);
            lastFeet = transform.position;
        }

        void OnDisable()
        {
            StopRumble();
            if (animatorDriver != null) animatorDriver.SprayShake = animatorDriver.LeanOffset = 0f;
            wasSpraying = false;
        }

        void OnDestroy()
        {
            // Los sistemas de mundo van sueltos (no giran con el jugador).
            if (jet != null) Destroy(jet.gameObject);
            if (bits != null) Destroy(bits.gameObject);
        }

        void LateUpdate()
        {
            if (controller == null || !controller.IsSpawned) return;
            UpdateSpray();
            UpdateFeet();
        }

        // ---------------- Chorro ----------------

        void UpdateSpray()
        {
            float dt = Time.deltaTime;
            var extinguisher = inventory != null && inventory.EquippedItem != null
                ? inventory.EquippedItem.Effect as FoamExtinguisherEffect
                : null;
            bool spraying = extinguisher != null && controller.IsSpraying;
            float flow = 0f;

            if (spraying)
            {
                if (extinguisher.FoamMaterial != null) Prepare(extinguisher.FoamMaterial);
                lastNozzle = extinguisher.Nozzle(controller);
                // El dueño lo sabe al momento; en los demás llega a saltos por la red y se suaviza.
                Vector3 point = controller.SprayPoint;
                landing = controller.IsOwner || !wasSpraying ? point : Vector3.Lerp(landing, point, 1f - Mathf.Exp(-18f * dt));
                lastRemaining = controller.FoamRemaining;
                flow = Flow(lastRemaining);
                EmitJet(flow, dt, !wasSpraying);
            }
            // Vacío del todo (el objeto se ha gastado mientras rociaba): escupe lo último.
            else if (wasSpraying && extinguisher == null && lastRemaining < CoughLevel)
            {
                LastSputter();
            }

            if (animatorDriver != null)
            {
                animatorDriver.SprayShake = spraying ? ModelShake * (0.4f + 0.6f * flow) : 0f;
                animatorDriver.LeanOffset = spraying ? LeanBack * (0.5f + 0.5f * flow) : 0f;
            }
            UpdateRumble(spraying, flow);
            wasSpraying = spraying;
        }

        // 1 = chorro entero. Casi vacío: golpes de chorro con huecos.
        static float Flow(float remaining)
        {
            if (remaining >= CoughLevel) return 1f;
            float empty = 1f - remaining / CoughLevel;
            float wave = Mathf.Repeat(Time.time * CoughHz, 1f);
            return wave < Mathf.Lerp(0.8f, 0.45f, empty) ? Mathf.Lerp(1f, 0.75f, empty) : 0.08f;
        }

        void EmitJet(float flow, float dt, bool first)
        {
            if (jet == null) return;
            jetBudget = Mathf.Min(jetBudget + JetRate * flow * dt, 20f);
            if (first) jetBudget = Mathf.Max(jetBudget, 6f);
            Vector3 target = landing + Vector3.up * 0.15f;
            int count = Mathf.FloorToInt(jetBudget);
            for (int i = 0; i < count; i++)
            {
                jetBudget -= 1f;
                float flight = FlightTime * Random.Range(0.9f, 1.1f);
                // Repartidas dentro del frame: el chorro no sale a grumos con pocos FPS.
                float lead = dt * i / count;
                Vector3 from = lastNozzle + Random.insideUnitSphere * 0.02f;
                Vector3 to = target + Vector3.ProjectOnPlane(Random.insideUnitSphere, Vector3.up) * 0.16f;
                Vector3 velocity = (to - from) / flight - 0.5f * flight * Physics.gravity;
                Emit(jet, from + velocity * lead, velocity, Random.Range(0.22f, 0.34f), flight - lead);
            }

            // Donde cae: rebota y hace espuma.
            splashTimer -= dt * flow;
            if (splashTimer > 0f) return;
            splashTimer = 0.05f;
            Vector3 side = Vector3.ProjectOnPlane(Random.insideUnitSphere, Vector3.up).normalized;
            Emit(bits, landing + side * 0.12f + Vector3.up * 0.2f, side * Random.Range(0.8f, 1.8f) + Vector3.up * Random.Range(1.2f, 2.4f),
                Random.Range(0.08f, 0.17f), Random.Range(0.3f, 0.5f));
        }

        // Las últimas bolitas: caen flojas delante de la boquilla.
        void LastSputter()
        {
            Vector3 ahead = Vector3.ProjectOnPlane(landing - lastNozzle, Vector3.up).normalized;
            for (int i = 0; i < 9; i++)
                Emit(bits, lastNozzle + Random.insideUnitSphere * 0.04f,
                    ahead * Random.Range(0.3f, 2f) + Vector3.up * Random.Range(0.2f, 1.6f) + Random.insideUnitSphere * 0.4f,
                    Random.Range(0.08f, 0.2f), Random.Range(0.45f, 0.8f));
            if (controller.IsLocalHuman) Haptics.Play(controller, HapticPresets.FoamEmpty);
        }

        void UpdateRumble(bool spraying, float flow)
        {
            if (!spraying || !controller.IsLocalHuman)
            {
                StopRumble();
                return;
            }
            rumbling = true;
            // Siseo a presión: agudo y rugoso, con un fondo grave. Al toser se corta y vuelve a golpes.
            Haptics.SetContinuous(controller, rumbleKey, 0.2f * flow, 0.42f * flow, 30f, jitter: 0.45f, lowHz: 75f, highHz: 520f);
            Haptics.SetTrigger(controller, TriggerSide.Right, triggerKey,
                TriggerEffect.Vibration(0, Mathf.Max(1, Mathf.RoundToInt(4f * flow)), 90), 5);
        }

        void StopRumble()
        {
            if (!rumbling) return;
            rumbling = false;
            Haptics.ClearContinuous(rumbleKey);
            Haptics.ClearTrigger(triggerKey);
        }

        // ---------------- Patas ----------------

        void UpdateFeet()
        {
            Vector3 feet = transform.position;
            Vector3 move = feet - lastFeet;
            lastFeet = feet;
            move.y = 0f;
            float moved = Mathf.Min(move.magnitude, 0.5f);

            FoamWall foam = controller.IsHiddenInVent ? null : FoamWall.At(feet);
            if (foam != null)
            {
                if (foam.FoamMaterial != null) Prepare(foam.FoamMaterial);
                walked += moved;
                bool entered = !inFoam;
                if (entered || walked >= StepDistance)
                {
                    walked = 0f;
                    StepSplash(feet, moved > 0.0001f ? move.normalized : transform.forward, entered ? 7 : 4);
                    if (controller.IsLocalHuman) Haptics.Play(controller, HapticPresets.FoamStep, entered ? 1.3f : 1f);
                }
                legTimer = LegFoamTime;
            }
            else if (inFoam)
            {
                walked = 0f;
                dripDistance = 0f;
                CoatLegs();
            }
            inFoam = foam != null;

            if (inFoam || legTimer <= 0f) return;
            // Va soltando lo que se ha llevado, cada vez menos.
            legTimer -= Time.deltaTime;
            dripDistance += moved;
            if (dripDistance < 0.45f) return;
            dripDistance = 0f;
            float left = Mathf.Clamp01(legTimer / LegFoamTime);
            Vector3 side = transform.right * (Random.value < 0.5f ? -0.1f : 0.1f);
            Emit(bits, feet + side + Vector3.up * 0.06f, Vector3.up * 0.2f, Mathf.Lerp(0.06f, 0.15f, left), Random.Range(0.6f, 1f));
        }

        void StepSplash(Vector3 feet, Vector3 forward, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 side = Vector3.ProjectOnPlane(Random.insideUnitSphere, Vector3.up);
                Emit(bits, feet + Vector3.up * 0.28f + side * 0.2f, side * 1.5f + forward * 0.7f + Vector3.up * Random.Range(1.2f, 2.3f),
                    Random.Range(0.08f, 0.17f), Random.Range(0.35f, 0.55f));
            }
        }

        // Pegotes alrededor de las patas (van con el jugador) que se deshacen a ritmos distintos.
        void CoatLegs()
        {
            if (legs == null) return;
            legs.Clear();
            for (int i = 0; i < 6; i++)
            {
                float angle = (i + Random.Range(-0.3f, 0.3f)) / 6f * Mathf.PI * 2f;
                Emit(legs, new Vector3(Mathf.Cos(angle) * 0.16f, Random.Range(0.05f, 0.18f), Mathf.Sin(angle) * 0.16f), Vector3.zero,
                    Random.Range(0.15f, 0.23f), LegFoamTime * Random.Range(0.5f, 1f));
            }
        }

        // ---------------- Partículas ----------------

        static void Emit(ParticleSystem system, Vector3 position, Vector3 velocity, float size, float lifetime)
        {
            if (system == null || lifetime <= 0.01f) return;
            system.Emit(new ParticleSystem.EmitParams
            {
                position = position,
                velocity = velocity,
                startSize = size,
                startLifetime = lifetime,
                applyShapeToPosition = false,
            }, 1);
        }

        void Prepare(Material foam)
        {
            if (material == foam && jet != null) return;
            material = foam;
            if (jet == null) jet = Create("FX_FoamJet", null, 72, 1f, new Keyframe(0f, 0.45f), new Keyframe(1f, 1.2f));
            if (bits == null) bits = Create("FX_FoamBits", null, 64, 0.9f, new Keyframe(0f, 0.6f), new Keyframe(0.25f, 1f), new Keyframe(1f, 0.35f));
            if (legs == null)
            {
                legs = Create("FX_FoamLegs", transform, 12, 0f, new Keyframe(0f, 1f), new Keyframe(0.5f, 0.85f), new Keyframe(1f, 0.1f));
                var main = legs.main;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
            }
        }

        ParticleSystem Create(string systemName, Transform parent, int max, float gravity, params Keyframe[] size)
        {
            ParticleSystem system = ToonSmoke.CreateSystem(systemName, parent, material, ToonSmoke.CloudMeshes, maxParticles: max);
            if (parent == null) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(system.gameObject, gameObject.scene);
            var main = system.main;
            main.gravityModifier = gravity;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            var limit = system.limitVelocityOverLifetime;
            limit.enabled = false;
            var sizeOverLifetime = system.sizeOverLifetime;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(size));
            return system;
        }
    }
}
