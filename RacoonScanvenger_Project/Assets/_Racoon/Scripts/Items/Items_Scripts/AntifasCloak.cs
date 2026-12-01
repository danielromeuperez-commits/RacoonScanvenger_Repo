using System.Collections.Generic;
using Racoon.Feedback;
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
        bool ended;
        bool overrideInstalled;
        FlatPiece ring;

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
            endsAt.Value = NetworkManager.ServerTime.Time + duration;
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
                else if (NetworkManager.ServerTime.Time >= endsAt.Value) ServerEnd(false);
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
            bool self = holder.IsLocalHuman;
            bool off = !self || Mathf.Repeat(Time.time * selfBlinkRate, 1f) < 0.4f;
            foreach (Renderer r in holder.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                r.forceRenderingOff = off;
                hidden.Add(r);
            }

            if (ring != null)
            {
                ring.Visible = self;
                if (self)
                {
                    bool ready = FindVictim() != null;
                    Color color = ready ? ringReadyColor : ringColor;
                    float beat = ready ? 1f + 0.05f * Mathf.Sin(Time.time * 14f) : 1f;
                    ring.Transform.SetPositionAndRotation(holder.transform.position + Vector3.up * 0.03f, Quaternion.identity);
                    ring.Transform.localScale = Vector3.one * stealRange * beat;
                    ring.Colors(color, color, new Color(0.12f, 0.1f, 0.18f));
                }
            }
        }

        // El rival más cercano dentro del radio de robo (en horizontal).
        PlayerController FindVictim()
        {
            if (holder == null) return null;
            PlayerController best = null;
            float bestSqr = stealRange * stealRange;
            foreach (PlayerController other in FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
            {
                if (other == holder || !other.IsSpawned) continue;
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

            PlayerController victim = FindVictim();
            if (victim == null)
            {
                StealMissedRpc();
                return;
            }

            int points = 0;
            if (victim.TryGetComponent(out PlayerLoot victimLoot) && holder.TryGetComponent(out PlayerLoot thiefLoot))
                points = victimLoot.ServerStealBankedPoints(thiefLoot, stealFraction);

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

        // ---------------- Efectos (todos los clientes) ----------------

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void CloakedRpc()
        {
            SyncHolder();
            if (holder == null) return;
            cloakSfx.Play(holder.transform.position);
            if (holder.IsOwner) PlayerRumble.Rumble(holder, 0.2f, 0.2f, 0.12f);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void StealMissedRpc()
        {
            if (holder != null) PlayerRumble.Rumble(holder, 0.15f, 0.05f, 0.1f);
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
            if (victim != null && victim.IsOwner) PlayerRumble.Rumble(victim, 0.5f, 0.3f, 0.25f);
            if (IsOwner && holder != null) PlayerRumble.Rumble(holder, 0.3f, 0.5f, 0.2f);
            Debug.Log($"Antifas: robados {points} puntos a {(victim != null ? victim.name : "?")}");
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void RevealedRpc()
        {
            Vector3 at = holder != null ? holder.transform.position : transform.position;
            ended = true;
            Cleanup();
            revealSfx.Play(at);
        }
    }
}
