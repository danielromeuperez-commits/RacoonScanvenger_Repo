using System.Collections.Generic;
using Racoon.Feedback;
using Racoon.Feedback.Vibration;
using Racoon.Player;
using Racoon.VFX;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;

namespace Racoon.Items
{
    /// <summary>
    /// Invisibilidad del Antifas. La crea AntifasEffect con la PROPIEDAD del jugador que lo usa (así su máquina puede
    /// pedir el robo). El SERVIDOR decide cuándo acaba y si el robo vale; cada máquina oculta al jugador por su cuenta:
    ///  - Los demás no lo ven (Renderer.forceRenderingOff en todo lo que cuelga de él, también el objeto de la mano)
    ///    ni el autoapuntado de objetos le apunta (<see cref="IsCloaked"/>).
    ///  - Él se ve parpadeando y con un anillo en el suelo del radio de robo (se pone verde con un rival dentro).
    ///  - Mientras dura, el botón de objeto ROBA (PlayerController.UseItemOverride): si hay un rival a menos de
    ///    <see cref="stealRange"/>, le quita <see cref="stealFraction"/> de sus puntos totales (los ya vendidos, no
    ///    la bolsa sin entregar) y la invisibilidad acaba.
    ///    Sin nadie cerca no pasa nada (vibra un poco) y sigue invisible.
    ///  - Acaba también al pasar el tiempo o si recibe un golpe.
    /// </summary>
    public class AntifasCloak : NetworkBehaviour
    {
        [Header("Robo")]
        [Tooltip("Distancia máxima (horizontal) al rival para poder robarle (metros).")]
        [SerializeField, Min(0.5f)] float stealRange = 2.5f;
        [Tooltip("Parte de los puntos totales (ya vendidos) del rival que se roba (0,3 = 30 %). La bolsa sin entregar no se toca.")]
        [SerializeField, Range(0f, 1f)] float stealFraction = 0.3f;
        [Tooltip("Tope de puntos que se pueden robar de una vez (0 = sin tope).")]
        [SerializeField, Min(0)] int maxStolenPoints = 50;
        [Tooltip("Si recibe un golpe mientras es invisible, reaparece.")]
        [SerializeField] bool revealWhenHit = true;

        [Header("Visual")]
        [Tooltip("M_VFX_ToonFlat. Anillo del radio de robo (solo lo ve quien es invisible) y destello del robo.")]
        [SerializeField] Material flatMaterial;
        [SerializeField] Color ringColor = new(0.85f, 0.85f, 1f);
        [SerializeField] Color ringReadyColor = new(0.45f, 1f, 0.45f);
        [SerializeField] Color stealFlashColor = new(0.7f, 0.45f, 1f);
        [Tooltip("Parpadeos por segundo con los que se ve a sí mismo quien es invisible.")]
        [SerializeField, Min(0.1f)] float selfBlinkRate = 3f;
        [Tooltip("Multijugador en una pantalla (todos ven la misma): en vez de desaparecer se ve semitransparente para " +
                 "todos, con esta opacidad.")]
        [SerializeField, Range(0.05f, 1f)] float sharedScreenOpacity = 0.3f;

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al volverse INVISIBLE: «fuuush» de humo. Sale del jugador.")]
        [SerializeField] SfxCue cloakSfx = new();
        [Tooltip("SFX al ROBAR: «zas» de ladrón + monedas. Sale del robado.")]
        [SerializeField] SfxCue stealSfx = new();
        [Tooltip("SFX al REAPARECER sin robar (tiempo o golpe): «puf». Sale del jugador.")]
        [SerializeField] SfxCue revealSfx = new();

        const float DespawnDelay = 0.1f;

        static readonly Dictionary<ulong, AntifasCloak> byHolder = new();

        /// <summary>¿Es invisible ahora mismo? Vale en todas las máquinas.</summary>
        public static bool IsCloaked(PlayerController player) =>
            player != null && player.IsSpawned && byHolder.TryGetValue(player.NetworkObjectId, out AntifasCloak cloak) &&
            cloak != null && !cloak.ended;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => byHolder.Clear();

        readonly NetworkVariable<ulong> holderId = new(ulong.MaxValue);
        readonly NetworkVariable<double> endsAt = new(0);

        // Todas las máquinas
        ulong registeredId = ulong.MaxValue;
        PlayerController holder;
        readonly HashSet<Renderer> hidden = new();
        Renderer[] holderRenderers;
        // Pantalla compartida: materiales originales de cada renderer mientras lleva los «fantasma».
        readonly Dictionary<Renderer, Material[]> originalMaterials = new();
        readonly List<Material> ghostMaterials = new();
        bool ended;
        bool overrideInstalled;
        FlatPiece ring;
        bool wasReady;
        float nextReadyPulse;

        // Servidor
        UnityAction<PlayerController> hitListener;

        public override void OnNetworkSpawn()
        {
            if (flatMaterial != null)
            {
                ring = new FlatPiece("StealRange", transform, FlatMeshes.Arc(1f, 0f, 360f, 0.03f, 0f, 64), flatMaterial, 1);
                ring.Transform.localRotation = Quaternion.identity;
            }
        }

        public override void OnNetworkDespawn() => Cleanup();

        public override void OnDestroy()
        {
            Cleanup();
            base.OnDestroy();
        }

        /// <summary>Solo servidor, justo después de Spawn.</summary>
        public void ServerStart(PlayerController user, float duration)
        {
            if (!IsServer) return;
            holderId.Value = user.NetworkObjectId;
            endsAt.Value = Racoon.GameClock.Now + duration;
            SyncHolder();

            if (revealWhenHit)
            {
                hitListener = _ => ServerEnd(false);
                user.onHitReceived.AddListener(hitListener);
            }

            CloakedRpc();
        }

        // Engancha (o cambia) el jugador al que oculta.
        void SyncHolder()
        {
            if (ended || holderId.Value == registeredId) return;
            if (registeredId != ulong.MaxValue && byHolder.TryGetValue(registeredId, out AntifasCloak old) && old == this)
                byHolder.Remove(registeredId);

            registeredId = holderId.Value;
            holder = registeredId != ulong.MaxValue &&
                     NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(registeredId, out NetworkObject found)
                ? found.GetComponent<PlayerController>()
                : null;
            if (holder != null) byHolder[registeredId] = this;
        }

        void Update()
        {
            if (!IsSpawned) return;
            SyncHolder();

            // Quien es invisible: el botón de objeto pasa a robar.
            if (IsOwner && holder != null && !ended && !overrideInstalled)
            {
                holder.UseItemOverride = TrySteal;
                overrideInstalled = true;
            }

            if (IsServer && !ended)
            {
                if (holder == null) ServerEnd(false);
                else if (Racoon.GameClock.Now >= endsAt.Value) ServerEnd(false);
            }
        }

        void LateUpdate()
        {
            if (!IsSpawned || holder == null || ended)
            {
                if (ring != null) ring.Visible = false;
                return;
            }

            transform.position = holder.transform.position;

            // Los demás no lo ven; él se ve parpadeando (para saber que sigue invisible).
            // La IA también es del host, pero nadie la mira «desde dentro»: invisible de verdad.
            // Pantalla compartida: todos miran la misma pantalla, así que se ve semitransparente para todos (ocultarlo
            // del todo también lo escondía de quien lo usa).
            bool self = holder.IsLocalHuman;
            bool shared = Racoon.Network.GameSession.SharedScreen;
            bool off = !shared && (!self || Mathf.Repeat(Time.time * selfBlinkRate, 1f) < 0.4f);
            // Los renderers se buscan una vez (y otra si cambia el objeto de la mano).
            if (holderRenderers == null || Time.frameCount % 30 == 0)
                holderRenderers = holder.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer r in holderRenderers)
            {
                if (r == null) continue;
                if (shared)
                {
                    if (!ApplyGhost(r)) r.forceRenderingOff = Mathf.Repeat(Time.time * selfBlinkRate * 2f, 1f) < 0.5f;
                }
                else r.forceRenderingOff = off;
                hidden.Add(r);
            }

            if (ring != null)
            {
                ring.Visible = self;
                if (self)
                {
                    bool ready = FindVictim(true) != null;
                    // Rival a tiro: el mando late con el anillo verde (y un toque más fuerte al entrar en rango).
                    if (ready && (!wasReady || Time.unscaledTime >= nextReadyPulse))
                    {
                        nextReadyPulse = Time.unscaledTime + 0.45f;
                        Haptics.Play(holder, HapticPresets.StealReady, wasReady ? 0.8f : 1.2f);
                    }
                    wasReady = ready;
                    Color color = ready ? ringReadyColor : ringColor;
                    float beat = ready ? 1f + 0.05f * Mathf.Sin(Time.time * 14f) : 1f;
                    ring.Transform.SetPositionAndRotation(holder.transform.position + Vector3.up * 0.03f, Quaternion.identity);
                    ring.Transform.localScale = Vector3.one * stealRange * beat;
                    ring.Colors(color, color, new Color(0.12f, 0.1f, 0.18f));
                }
            }
        }

        // El rival más cercano dentro del radio de robo (en horizontal). Solo cuentan los que se pueden alcanzar (no
        // escondidos en un conducto ni invisibles) y, si se pide, los que tienen puntos que robar.
        PlayerController FindVictim(bool needsPoints)
        {
            if (holder == null) return null;
            PlayerController best = null;
            float bestSqr = stealRange * stealRange;
            foreach (PlayerController other in PlayerController.All)
            {
                if (other == null || other == holder || !other.IsTargetable) continue;
                if (needsPoints && (!other.TryGetComponent(out PlayerLoot loot) || loot.BankedPoints <= 0)) continue;
                float sqr = Vector3.ProjectOnPlane(other.transform.position - holder.transform.position, Vector3.up).sqrMagnitude;
                if (sqr > bestSqr) continue;
                bestSqr = sqr;
                best = other;
            }
            return best;
        }

        // Dueño: se queda con la pulsación del botón de objeto mientras es invisible.
        bool TrySteal()
        {
            if (ended || !IsSpawned) return false;
            StealRpc();
            return true;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void StealRpc()
        {
            if (ended || holder == null) return;

            PlayerController victim = FindVictim(true);
            if (victim == null)
            {
                StealMissedRpc();
                return;
            }

            int points = 0;
            if (victim.TryGetComponent(out PlayerLoot victimLoot) && holder.TryGetComponent(out PlayerLoot thiefLoot))
                points = victimLoot.ServerStealBankedPoints(thiefLoot, stealFraction, maxStolenPoints);

            // Sin nada robado (no debería pasar: ya se filtra) cuenta como fallo y sigue invisible.
            if (points <= 0)
            {
                StealMissedRpc();
                return;
            }

            StolenRpc(victim.NetworkObjectId, points);
            ServerEnd(true);
        }

        void ServerEnd(bool stole)
        {
            if (!IsServer || ended) return;
            ended = true;
            if (!stole) RevealedRpc();
            Invoke(nameof(DespawnNow), DespawnDelay);
        }

        void DespawnNow()
        {
            if (NetworkObject != null && NetworkObject.IsSpawned)
                NetworkObject.Despawn(true);
        }

        // Devuelve todo como estaba (en todas las máquinas).
        void Cleanup()
        {
            ended = true;
            foreach (Renderer r in hidden)
                if (r != null) r.forceRenderingOff = false;
            hidden.Clear();
            RestoreGhosts();

            if (holder != null)
            {
                if (overrideInstalled && holder.UseItemOverride == (System.Func<bool>)TrySteal)
                    holder.UseItemOverride = null;
                if (hitListener != null) holder.onHitReceived.RemoveListener(hitListener);
            }
            overrideInstalled = false;
            hitListener = null;

            if (registeredId != ulong.MaxValue && byHolder.TryGetValue(registeredId, out AntifasCloak cloak) && cloak == this)
                byHolder.Remove(registeredId);
            registeredId = ulong.MaxValue;

            if (ring != null) ring.Visible = false;
        }

        // ---------------- Semitransparencia (pantalla compartida) ----------------

        static Shader ghostShader;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");

        // Cambia los materiales del renderer por copias transparentes (URP Unlit) con su textura y color. Devuelve false
        // si no se puede (sin el shader en la build): entonces parpadea.
        bool ApplyGhost(Renderer r)
        {
            if (originalMaterials.ContainsKey(r)) return true;
            if (ghostShader == null) ghostShader = Shader.Find("Universal Render Pipeline/Unlit");
            if (ghostShader == null) return false;

            Material[] originals = r.sharedMaterials;
            var ghosts = new Material[originals.Length];
            for (int i = 0; i < originals.Length; i++)
            {
                Material source = originals[i];
                var ghost = new Material(ghostShader) { name = "AntifasGhost" };
                Color color = Color.white;
                Texture texture = null;
                if (source != null)
                {
                    if (source.HasProperty(BaseColorId)) color = source.GetColor(BaseColorId);
                    else if (source.HasProperty("_Color")) color = source.GetColor("_Color");
                    if (source.HasProperty(BaseMapId)) texture = source.GetTexture(BaseMapId);
                    else if (source.HasProperty("_MainTex")) texture = source.GetTexture("_MainTex");
                }
                color.a = sharedScreenOpacity;
                ghost.SetColor(BaseColorId, color);
                if (texture != null) ghost.SetTexture(BaseMapId, texture);
                ghost.SetFloat("_Surface", 1f);
                ghost.SetFloat("_Blend", 0f);
                ghost.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                ghost.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                ghost.SetFloat("_ZWrite", 0f);
                ghost.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                ghost.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                ghosts[i] = ghost;
                ghostMaterials.Add(ghost);
            }
            originalMaterials[r] = originals;
            r.sharedMaterials = ghosts;
            r.forceRenderingOff = false;
            return true;
        }

        void RestoreGhosts()
        {
            foreach (var pair in originalMaterials)
                if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
            originalMaterials.Clear();
            foreach (Material m in ghostMaterials)
                if (m != null) Destroy(m);
            ghostMaterials.Clear();
        }

        // ---------------- Efectos (todos los clientes) ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void CloakedRpc()
        {
            SyncHolder();
            if (holder == null) return;
            cloakSfx.Play(holder.transform.position);
            Haptics.Play(holder, HapticPresets.CloakFade);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void StealMissedRpc()
        {
            if (holder != null) Haptics.Play(holder, HapticPresets.StealMiss);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void StolenRpc(ulong victimId, int points)
        {
            ended = true;
            Cleanup();

            PlayerController victim = NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(victimId, out NetworkObject found)
                ? found.GetComponent<PlayerController>()
                : null;
            Vector3 at = victim != null ? victim.transform.position + Vector3.up * 1.2f : transform.position;
            stealSfx.Play(at);
            if (flatMaterial != null) ItemFlashFx.Spawn(at, flatMaterial, stealFlashColor);
            if (victim != null)
            {
                PlayerHaptics.SuppressLootSpill(victim, 0.5f);
                Haptics.Play(victim, HapticPresets.StolenFrom);
            }
            if (holder != null) Haptics.Play(holder, HapticPresets.StealSuccess);
            Racoon.GameLog.Log($"Antifas: robados {points} puntos a {(victim != null ? victim.name : "?")}");
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void RevealedRpc()
        {
            Vector3 at = holder != null ? holder.transform.position : transform.position;
            ended = true;
            Cleanup();
            revealSfx.Play(at);
            if (holder != null) Haptics.Play(holder, HapticPresets.Uncloak);
        }
    }
}
