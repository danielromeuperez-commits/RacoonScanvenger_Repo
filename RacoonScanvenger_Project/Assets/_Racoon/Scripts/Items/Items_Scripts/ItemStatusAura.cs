using System.Collections.Generic;
using Racoon.Feedback;
using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;

namespace Racoon.Items
{
    /// <summary>
    /// Efecto visible de un estado temporal de objeto sobre un jugador, para que lo vean todos. Va en el jugador y en el
    /// suelo, NUNCA encima de la cabeza (con el tiro de cámara del gameplay no se ve):
    ///  - Chile (invulnerable): una capa roja translúcida por encima del jugador (late) y le sale humo por las orejas, a chorro
    ///    y translúcido como el vapor de una tubería de gas (M_VFX_ChiliSteam), hacia los lados.
    ///  - Hongo (controles invertidos): anillo verde y tres remolinos girando a sus pies en sentido contrario.
    /// Dura lo que diga el propio jugador (PlayerController.ChiliRemaining / ControlsInvertedRemaining, replicados),
    /// así que renovarlo no necesita nada: el servidor solo crea uno por jugador y estado (<see cref="ServerShow"/>)
    /// y lo quita al acabarse. Parpadea el último segundo y medio.
    /// </summary>
    public class ItemStatusAura : NetworkBehaviour
    {
        public enum Kind : byte { Chili = 0, Inverted = 1 }

        [Tooltip("M_VFX_ToonFlat (anillo y remolinos del hongo).")]
        [SerializeField] Material flatMaterial;
        [SerializeField] Color invertedColor = new(0.45f, 0.95f, 0.3f);
        [SerializeField] Color invertedTipColor = new(0.8f, 0.5f, 1f);
        [Tooltip("Radio del anillo del suelo del hongo (metros).")]
        [SerializeField, Min(0.1f)] float ringRadius = 0.7f;

        [Header("Chile")]
        [Tooltip("Capa roja que se pinta encima del jugador: material translúcido sin luz (M_VFX_ChiliTint). Se añade como " +
                 "material extra a sus mallas mientras dura (los assets no se tocan).")]
        [SerializeField] Material tintMaterial;
        [Tooltip("Color de la capa; el alfa oscila entre estos dos valores (casi nada → muy rojo, para que se note).")]
        [SerializeField] Color chiliTint = new(1f, 0.12f, 0.05f);
        [SerializeField] Vector2 tintAlpha = new(0.05f, 0.75f);
        [Tooltip("Oscilaciones por segundo.")]
        [SerializeField, Min(0.1f)] float tintPulseRate = 1.1f;
        [Tooltip("Material del humo de las orejas: partículas translúcidas (M_VFX_ChiliSteam, URP Particles/Unlit con mezcla alfa).")]
        [SerializeField] Material steamMaterial;
        [SerializeField] Color steamColor = new(1f, 0.97f, 0.95f, 0.6f);
        [Tooltip("Partículas por segundo de cada oreja.")]
        [SerializeField, Min(1f)] float steamRate = 38f;
        [Tooltip("Velocidad del chorro (m/s).")]
        [SerializeField, Min(0f)] float steamSpeed = 2.4f;
        [Tooltip("Tamaño al salir y al deshacerse (metros).")]
        [SerializeField] Vector2 steamSize = new(0.05f, 0.32f);
        [SerializeField, Min(0.05f)] float steamLifetime = 0.5f;
        [Tooltip("Hacia arriba que sale el chorro (0 = recto hacia el lado, 1 = 45°).")]
        [SerializeField, Range(0f, 2f)] float steamUp = 0.7f;

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al EMPEZAR. Chile: «fuoosh» de vapor (como una olla exprés). Hongo: «blub» mareado. Sale del jugador.")]
        [SerializeField] SfxCue startSfx = new();

        const float BlinkTime = 1.5f, Grace = 0.4f;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly Dictionary<(ulong, Kind), ItemStatusAura> active = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => active.Clear();

        readonly NetworkVariable<ulong> holderId = new(ulong.MaxValue);
        readonly NetworkVariable<byte> kind = new(0);

        PlayerController holder;
        ulong shownId = ulong.MaxValue;
        float spawnTime;
        bool built;

        // Hongo
        FlatPiece ring;
        readonly List<FlatPiece> pieces = new();

        // Chile
        // (Con FlatKit, teñir el color del material apenas se notaba con la luz: por eso es una capa encima.)
        // Copia de cada malla del personaje, toda con la capa roja, encima de la original. (Antes se añadía la capa como
        // material extra, pero eso solo pinta la ÚLTIMA parte de la malla: en el panda era el saco y el cuerpo no
        // cambiaba.)
        readonly List<(Renderer source, Renderer overlay)> tinted = new();
        Material tintLayer;
        bool tintOn;
        readonly ParticleSystem[] steam = new ParticleSystem[2];
        readonly Vector3[] earLocal = new Vector3[2];

        /// <summary>Solo servidor. Enseña el estado en <paramref name="player"/> (si ya lo tenía, no crea otro).</summary>
        public static void ServerShow(NetworkObject prefab, PlayerController player, Kind statusKind)
        {
            if (prefab == null || player == null || !NetworkManager.Singleton.IsServer) return;
            if (active.TryGetValue((player.NetworkObjectId, statusKind), out ItemStatusAura existing) && existing != null && existing.IsSpawned)
                return;

            NetworkObject obj = Instantiate(prefab, player.transform.position, Quaternion.identity);
            obj.Spawn();
            if (!obj.TryGetComponent(out ItemStatusAura aura))
            {
                obj.Despawn(true);
                return;
            }
            aura.holderId.Value = player.NetworkObjectId;
            aura.kind.Value = (byte)statusKind;
            active[(player.NetworkObjectId, statusKind)] = aura;
        }

        public override void OnNetworkSpawn() => spawnTime = Time.time;

        public override void OnNetworkDespawn()
        {
            foreach (var pair in new List<KeyValuePair<(ulong, Kind), ItemStatusAura>>(active))
                if (pair.Value == this) active.Remove(pair.Key);
            RestoreTint();
        }

        public override void OnDestroy()
        {
            RestoreTint();
            foreach (var (_, overlay) in tinted)
                if (overlay != null) Destroy(overlay.gameObject);
            tinted.Clear();
            if (tintLayer != null) Destroy(tintLayer);
            foreach (ParticleSystem system in steam)
            {
                if (system == null) continue;
                // El vapor que ya ha salido termina de deshacerse.
                system.transform.SetParent(null, true);
                system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                Destroy(system.gameObject, steamLifetime + 0.2f);
            }
            base.OnDestroy();
        }

        Kind StatusKind => (Kind)kind.Value;

        float Remaining => holder == null ? 0f
            : StatusKind == Kind.Chili ? holder.ChiliRemaining : holder.ControlsInvertedRemaining;

        void Update()
        {
            if (!IsSpawned) return;

            if (holderId.Value != shownId)
            {
                shownId = holderId.Value;
                holder = NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(shownId, out NetworkObject found)
                    ? found.GetComponent<PlayerController>()
                    : null;
                if (holder != null)
                {
                    Build();
                    startSfx.Play(holder.transform.position);
                    // Hongo: el mareo arranca en el mando. La guindilla ya tiene su fogonazo al comerla (PlayerHaptics).
                    if (StatusKind == Kind.Inverted)
                        Racoon.Feedback.Vibration.Haptics.Play(holder, Racoon.Feedback.Vibration.HapticPresets.InvertedStart);
                }
            }

            // Servidor: se va al acabarse el estado (o si el jugador ya no está).
            if (IsServer && Time.time - spawnTime > Grace && (holder == null || Remaining <= 0f))
                NetworkObject.Despawn(true);
        }

        void Build()
        {
            if (built) return;
            built = true;
            if (StatusKind == Kind.Chili) BuildChili();
            else BuildInverted();
        }

        void LateUpdate()
        {
            if (!IsSpawned || holder == null || !built) return;

            float remaining = Remaining;
            bool on = remaining > 0f && (remaining > BlinkTime || Mathf.Repeat(Time.time * 6f, 1f) < 0.6f);
            if (StatusKind == Kind.Chili) UpdateChili(on);
            else UpdateInverted(on);
        }

        // ---------------- Chile ----------------

        void BuildChili()
        {
            Transform root = holder.transform;
            var surface = new CharacterSurface(root);
            Bounds bounds = default;
            bool hasBounds = false;

            // Capa roja: las mallas del personaje (no las de los efectos), con un material extra encima.
            if (tintMaterial != null) tintLayer = new Material(tintMaterial) { name = tintMaterial.name + " (chile)" };
            foreach (Renderer rend in root.GetComponentsInChildren<Renderer>())
            {
                if (rend is not (MeshRenderer or SkinnedMeshRenderer) || rend.GetComponentInParent<VfxBehaviour>() != null) continue;
                if (tintLayer != null)
                {
                    Renderer overlay = CreateTintOverlay(rend);
                    if (overlay != null) tinted.Add((rend, overlay));
                }
                if (hasBounds) bounds.Encapsulate(rend.bounds);
                else { bounds = rend.bounds; hasBounds = true; }
            }

            // Orejas: los puntos más altos de la malla a cada lado (en el espacio del jugador, que gira con él).
            float top = hasBounds ? bounds.max.y - root.position.y : 0.8f;
            float halfWidth = hasBounds ? Mathf.Min(bounds.extents.x, bounds.extents.z) : 0.15f;
            for (int side = 0; side < 2; side++)
            {
                float sign = side == 0 ? -1f : 1f;
                Vector3 best = new(sign * halfWidth * 0.45f, top - 0.05f, 0f);
                float bestY = float.MinValue;
                if (surface.HasMesh)
                {
                    for (float x = 0.03f; x <= 0.2f; x += 0.015f)
                    for (float z = -0.12f; z <= 0.16f; z += 0.04f)
                    {
                        Vector3 origin = root.TransformPoint(new Vector3(sign * x, top + 0.5f, z));
                        if (!surface.Raycast(origin, Vector3.down, 1.5f, out Vector3 point, out _)) continue;
                        Vector3 local = root.InverseTransformPoint(point);
                        if (local.y > bestY)
                        {
                            bestY = local.y;
                            best = local;
                        }
                    }
                }
                earLocal[side] = best;
                if (steamMaterial != null) steam[side] = CreateSteam(side == 0 ? "ChiliSteamL" : "ChiliSteamR");
            }
            surface.Dispose();
        }

        ParticleSystem CreateSteam(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var system = go.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = system.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(steamLifetime * 0.8f, steamLifetime * 1.2f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(steamSpeed * 0.8f, steamSpeed * 1.15f);
            main.startSize = steamSize.x;
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = steamColor;
            main.gravityModifier = -0.15f; // El vapor sube.
            main.maxParticles = 96;
            // Sin esto Unity lo pausa cuando cree que no se ve (borde de la pantalla) y el chorro se corta.
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            ParticleSystem.EmissionModule emission = system.emission;
            emission.rateOverTime = steamRate;

            // Chorro estrecho a lo largo de +Z (el transform apunta hacia fuera de la oreja).
            ParticleSystem.ShapeModule shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 9f;
            shape.radius = 0.01f;

            // Sale fino y rápido, se frena y se abre en una nube que se desvanece.
            ParticleSystem.LimitVelocityOverLifetimeModule limit = system.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.limit = 100f;
            limit.drag = 3.5f;

            ParticleSystem.SizeOverLifetimeModule size = system.sizeOverLifetime;
            size.enabled = true;
            float ratio = steamSize.x / Mathf.Max(steamSize.y, 0.001f);
            size.size = new ParticleSystem.MinMaxCurve(steamSize.y / Mathf.Max(steamSize.x, 0.001f),
                new AnimationCurve(new Keyframe(0f, ratio), new Keyframe(0.35f, 0.6f), new Keyframe(1f, 1f)));

            ParticleSystem.ColorOverLifetimeModule color = system.colorOverLifetime;
            color.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0.7f, 0.5f), new GradientAlphaKey(0f, 1f) });
            color.color = gradient;

            ParticleSystem.RotationOverLifetimeModule rotation = system.rotationOverLifetime;
            rotation.enabled = true;
            rotation.z = new ParticleSystem.MinMaxCurve(-2f, 2f);

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = steamMaterial;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortMode = ParticleSystemSortMode.OldestInFront;
            return system;
        }

        void UpdateChili(bool on)
        {
            Transform root = holder.transform;
            transform.position = root.position;

            // Tinte rojo que oscila suave, de casi nada a muy rojo.
            if (on)
            {
                float beat = 0.5f - 0.5f * Mathf.Cos(Time.time * tintPulseRate * Mathf.PI * 2f);
                Color tint = chiliTint;
                tint.a = Mathf.Lerp(tintAlpha.x, tintAlpha.y, beat);
                ApplyTint(tint);
            }
            else RestoreTint();

            for (int side = 0; side < 2; side++)
            {
                ParticleSystem system = steam[side];
                if (system == null) continue;
                float sign = side == 0 ? -1f : 1f;
                Vector3 ear = root.TransformPoint(earLocal[side]);
                Vector3 outward = (root.right * sign + Vector3.up * steamUp).normalized;
                system.transform.SetPositionAndRotation(ear, Quaternion.LookRotation(outward, Vector3.up));
                if (on && !system.isEmitting) system.Play();
                else if (!on && system.isEmitting) system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        // La copia comparte malla y huesos con la original (se anima con ella) y lleva la capa roja en todas sus partes.
        Renderer CreateTintOverlay(Renderer source)
        {
            var go = new GameObject(source.name + " (chile)") { layer = source.gameObject.layer };
            go.transform.SetParent(source.transform, false);
            Renderer overlay;
            int parts;
            if (source is SkinnedMeshRenderer skinned)
            {
                if (skinned.sharedMesh == null) { Destroy(go); return null; }
                var copy = go.AddComponent<SkinnedMeshRenderer>();
                copy.sharedMesh = skinned.sharedMesh;
                copy.bones = skinned.bones;
                copy.rootBone = skinned.rootBone;
                copy.localBounds = skinned.localBounds;
                copy.updateWhenOffscreen = skinned.updateWhenOffscreen;
                parts = skinned.sharedMesh.subMeshCount;
                overlay = copy;
            }
            else
            {
                MeshFilter filter = source.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) { Destroy(go); return null; }
                go.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                parts = filter.sharedMesh.subMeshCount;
                overlay = go.AddComponent<MeshRenderer>();
            }
            var materials = new Material[Mathf.Max(1, parts)];
            for (int i = 0; i < materials.Length; i++) materials[i] = tintLayer;
            overlay.sharedMaterials = materials;
            overlay.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            overlay.receiveShadows = false;
            overlay.renderingLayerMask = source.renderingLayerMask;
            overlay.enabled = false;
            return overlay;
        }

        void ApplyTint(Color tint)
        {
            if (tintLayer == null) return;
            tintLayer.SetColor(BaseColorId, tint);
            foreach (var (source, overlay) in tinted)
            {
                if (source == null || overlay == null) continue;
                overlay.enabled = source.enabled && source.gameObject.activeInHierarchy;
                // El saco cambia de tamaño con blend shapes: la copia los sigue.
                if (source is SkinnedMeshRenderer skinned && overlay is SkinnedMeshRenderer copy)
                    for (int i = 0; i < skinned.sharedMesh.blendShapeCount; i++)
                        copy.SetBlendShapeWeight(i, skinned.GetBlendShapeWeight(i));
            }
            tintOn = true;
        }

        void RestoreTint()
        {
            if (!tintOn) return;
            tintOn = false;
            foreach (var (_, overlay) in tinted)
                if (overlay != null) overlay.enabled = false;
        }

        // ---------------- Hongo ----------------

        void BuildInverted()
        {
            if (flatMaterial == null) return;
            Color outline = new(0.12f, 0.1f, 0.18f);
            ring = new FlatPiece("StatusRing", transform, FlatMeshes.Arc(1f, 0f, 360f, 0.07f, 0f, 48), flatMaterial)
                .Colors(invertedColor, invertedTipColor, outline);
            Mesh swirl = FlatMeshes.Arc(1f, 0f, 110f, 0.06f, 0.8f, 24);
            for (int i = 0; i < 3; i++)
                pieces.Add(new FlatPiece("Swirl", transform, swirl, flatMaterial, 2).Colors(invertedColor, invertedTipColor, outline));
        }

        void UpdateInverted(bool on)
        {
            if (ring == null) return;
            Vector3 feet = holder.transform.position;
            transform.position = feet;
            float t = Time.time;

            ring.Visible = on;
            ring.Transform.SetPositionAndRotation(feet + Vector3.up * 0.03f, Quaternion.identity);
            ring.Transform.localScale = Vector3.one * ringRadius * (1f + 0.06f * Mathf.Sin(t * 8f));

            for (int i = 0; i < pieces.Count; i++)
            {
                // Remolinos planos en el suelo, girando al revés que el anillo.
                FlatPiece piece = pieces[i];
                piece.Visible = on;
                float angle = -(i / (float)pieces.Count * Mathf.PI * 2f + t * 4f) * Mathf.Rad2Deg;
                piece.Transform.SetPositionAndRotation(feet + Vector3.up * 0.04f, Quaternion.Euler(0f, angle, 0f));
                piece.Transform.localScale = Vector3.one * ringRadius * 0.65f;
            }
        }
    }
}
