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
    /// La bolsa de palomitas a punto de reventar (patata caliente / bomba). La crea PopcornEffect al USAR el objeto.
    /// El SERVIDOR decide quién la lleva, cuándo pasa de mano y cuándo explota; los clientes leen dos variables
    /// (quién la lleva y el momento de la explosión, en reloj del servidor) y la dibujan EN el jugador: nunca encima
    /// de la cabeza (con el tiro de cámara del gameplay no se ve).
    ///  - Pasar: si quien la lleva le da un puñetazo a un rival (el golpe llega de verdad: un dash que lo esquiva no
    ///    cuenta), el objeto pasa de su inventario al del rival y la bolsa salta a su espalda. Si el rival ya llevaba
    ///    el inventario lleno, le quita uno de sus objetos y se lo da al que pasa la bolsa (intercambio).
    ///    Durante <see cref="passBackCooldown"/> no se puede devolver. La mecha sigue donde iba: pasarla NO la reinicia.
    ///  - Explotar: se quita el objeto del inventario, quien la lleva queda tirado (machacar Dash) y suelta parte del loot.
    /// Para que se vea bien desde la cámara del gameplay: bolsa grande a la espalda (se esconde si la lleva en la mano)
    /// que late y se pone roja, palomitas saltando cada vez más seguido y un anillo en el suelo que se va vaciando con
    /// la mecha (amarillo a rojo, parpadea al final). Placeholder: cilindros (hijo <see cref="visual"/>).
    /// </summary>
    public class PopcornBomb : NetworkBehaviour
    {
        [Header("Pasar")]
        [Tooltip("Segundos tras pasarla en los que el nuevo dueño no puede devolverla.")]
        [SerializeField, Min(0f)] float passBackCooldown = 0.75f;

        [Header("Explosión")]
        [Tooltip("Segundos tirado (luego machaca Dash para levantarse, como con el plátano).")]
        [SerializeField, Min(0f)] float explodeStunDuration = 2f;
        [Tooltip("Parte del loot sin vender que se cae de la bolsa al explotar.")]
        [SerializeField, Range(0f, 1f)] float explodeLootDropFraction = 0.3f;

        [Header("Visual")]
        [Tooltip("Hijo con la malla (late y parpadea).")]
        [SerializeField] Transform visual;
        [Tooltip("Dónde va la bolsa respecto a los pies de quien la lleva: altura y cuánto hacia atrás (espalda).")]
        [SerializeField] float bagHeight = 0.45f;
        [SerializeField] float bagBackOffset = 0.3f;
        [Tooltip("Radio del anillo de la mecha en el suelo (metros).")]
        [SerializeField, Min(0.1f)] float fuseRingRadius = 0.85f;
        [SerializeField] Color fuseColor = new(1f, 0.85f, 0.2f);
        [SerializeField] Color fusePanicColor = new(1f, 0.15f, 0.1f);
        [Tooltip("Palomitas que saltan por segundo al principio y al final de la mecha.")]
        [SerializeField] Vector2 popsPerSecond = new(1.5f, 10f);
        [Tooltip("Últimos segundos en los que parpadea.")]
        [SerializeField, Min(0f)] float panicTime = 3f;
        [Tooltip("M_VFX_ToonFlat. Anillo de la mecha y destello de la explosión (sin él no salen).")]
        [SerializeField] Material flatMaterial;
        [SerializeField] Color flashColor = new(1f, 0.95f, 0.75f);

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al PASARLA de un jugador a otro: «pop» de palomita + «fiu». Sale de quien la recibe.")]
        [SerializeField] SfxCue passSfx = new();
        [Tooltip("SFX al EXPLOTAR: reventón de palomitas «POP-POP-POP». Sale de la bolsa.")]
        [SerializeField] SfxCue explodeSfx = new();

        const float HopTime = 0.3f, DespawnDelay = 0.25f;

        readonly NetworkVariable<ulong> holderId = new(ulong.MaxValue);
        readonly NetworkVariable<double> explodeAt = new(0);
        // Segundos de mecha en total, desde que se encendió (para el anillo).
        readonly NetworkVariable<float> fuseLength = new(1f);

        static readonly HashSet<PopcornBomb> armed = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => armed.Clear();

        /// <summary>Si <paramref name="player"/> lleva ahora una bolsa encendida (en todas las máquinas).</summary>
        public static bool IsArmedOn(PlayerController player)
        {
            if (player == null) return false;
            foreach (PopcornBomb bomb in armed)
                if (bomb != null && bomb.IsSpawned && !bomb.hiddenVisual && bomb.holderId.Value == player.NetworkObjectId) return true;
            return false;
        }

        // Servidor
        ItemData item;
        bool exploded;
        float passLockUntil;
        readonly Dictionary<PlayerController, UnityAction<PlayerController>> hitListeners = new();

        // Clientes
        ulong shownHolderId = ulong.MaxValue;
        PlayerController shownHolder;
        Vector3 hopFrom;
        float hopStart = -99f;
        Vector3 visualRestScale;
        MeshRenderer visualRenderer;
        Renderer[] bagRenderers = new Renderer[0];
        bool hiddenVisual;
        FlatPiece fuseRing, fuseRingBack;
        MaterialPropertyBlock bagBlock;
        float nextPop;

        void Awake()
        {
            if (visual == null) visual = transform;
            visualRestScale = visual.localScale;
            visualRenderer = visual.GetComponentInChildren<MeshRenderer>();
            bagRenderers = visual.GetComponentsInChildren<Renderer>(true);
        }

        public override void OnNetworkSpawn()
        {
            armed.Add(this);
            BuildFuseRing();

            if (!IsServer) return;
            foreach (PlayerController player in FindObjectsByType<PlayerController>(FindObjectsSortMode.None))
                ListenHits(player);
            PlayerController.AnySpawned += ListenHits;
        }

        public override void OnNetworkDespawn()
        {
            armed.Remove(this);
            if (!IsServer) return;
            PlayerController.AnySpawned -= ListenHits;
            foreach (var pair in hitListeners)
                if (pair.Key != null) pair.Key.onHitReceived.RemoveListener(pair.Value);
            hitListeners.Clear();
        }

        /// <summary>Solo servidor, justo después de Spawn. Quién la lleva, qué objeto es y cuánto falta.</summary>
        public void ServerStart(PlayerController holder, ItemData popcornItem, float fuseTime)
        {
            if (!IsServer) return;
            item = popcornItem;
            holderId.Value = holder.NetworkObjectId;
            explodeAt.Value = NetworkManager.ServerTime.Time + fuseTime;
            fuseLength.Value = fuseTime;
            passLockUntil = Time.time + passBackCooldown;
        }

        PlayerController Find(ulong id) =>
            id != ulong.MaxValue && NetworkManager != null &&
            NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject found)
                ? found.GetComponent<PlayerController>()
                : null;

        float Remaining => IsSpawned ? (float)(explodeAt.Value - NetworkManager.ServerTime.Time) : 0f;

        // ---------------- Servidor ----------------

        void ListenHits(PlayerController victim)
        {
            if (!IsServer || victim == null || hitListeners.ContainsKey(victim)) return;
            UnityAction<PlayerController> listener = attacker => OnPlayerHit(victim, attacker);
            hitListeners[victim] = listener;
            victim.onHitReceived.AddListener(listener);
        }

        // onHitReceived llega en todas las máquinas cuando el golpe ya se ha resuelto; aquí solo cuenta el servidor.
        void OnPlayerHit(PlayerController victim, PlayerController attacker)
        {
            if (!IsServer || exploded || attacker == null || victim == null || victim == attacker) return;
            if (attacker.NetworkObjectId != holderId.Value || Time.time < passLockUntil) return;
            ServerPass(attacker, victim);
        }

        void ServerPass(PlayerController from, PlayerController to)
        {
            PlayerInventory toInventory = to.Inventory, fromInventory = from.Inventory;
            if (item == null || toInventory == null || fromInventory == null) return;

            // Ya lleva otra bolsa de palomitas (no se repiten objetos): no se pasa, el golpe es normal.
            if (toInventory.Contains(item)) return;

            // Inventario lleno: le quitamos uno (mejor el que no lleva en la mano) y se lo damos al que pasa la bolsa.
            ItemData swapped = null;
            if (toInventory.IsFull)
            {
                int slot = toInventory.Count > 1 && toInventory.HasEquipped
                    ? (toInventory.EquippedSlot + 1) % toInventory.Count
                    : toInventory.Count - 1;
                swapped = toInventory.GetItemAt(slot);
                toInventory.ServerRemoveItem(swapped);
            }

            fromInventory.ServerRemoveItem(item);
            if (!toInventory.ServerTryAddItem(item))
            {
                // No debería pasar; por si acaso la bolsa vuelve a quien la tenía.
                fromInventory.ServerTryAddItem(item);
                if (swapped != null) toInventory.ServerTryAddItem(swapped);
                return;
            }

            if (swapped != null && !fromInventory.Contains(swapped))
                fromInventory.ServerTryAddItem(swapped);

            holderId.Value = to.NetworkObjectId;
            passLockUntil = Time.time + passBackCooldown;

            PassedRpc(to.NetworkObjectId);
        }

        void Update()
        {
            if (IsServer && !exploded && IsSpawned)
            {
                PlayerController holder = Find(holderId.Value);

                // Quien la llevaba se ha ido de la partida (o ya no tiene el objeto): la bolsa desaparece.
                if (holder == null || (item != null && !holder.Inventory.Contains(item)))
                {
                    exploded = true;
                    NetworkObject.Despawn(true);
                    return;
                }

                if (Remaining <= 0f)
                    ServerExplode(holder);
            }
        }

        void ServerExplode(PlayerController holder)
        {
            exploded = true;
            holder.Inventory.ServerRemoveItem(item);
            holder.ServerApplyItemStun(explodeStunDuration);

            // Con el chile no le pasa nada (ServerApplyItemStun ya lo ignora) ni pierde loot.
            if (explodeLootDropFraction > 0f && !holder.IsChiliActive && holder.TryGetComponent(out PlayerLoot loot))
            {
                Vector3 direction = Random.insideUnitSphere;
                direction.y = 0f;
                loot.ServerDropLoot(direction, explodeLootDropFraction);
            }

            ExplodedRpc(holder.NetworkObjectId, visual.position);
            Invoke(nameof(DespawnNow), DespawnDelay);
        }

        void DespawnNow()
        {
            if (NetworkObject != null && NetworkObject.IsSpawned)
                NetworkObject.Despawn(true);
        }

        // ---------------- Visual (todos los clientes) ----------------

        void LateUpdate()
        {
            if (!IsSpawned || hiddenVisual) return;

            // Cambio de dueño: salta de una espalda a otra.
            if (holderId.Value != shownHolderId)
            {
                bool first = shownHolderId == ulong.MaxValue;
                shownHolderId = holderId.Value;
                shownHolder = Find(shownHolderId);
                hopFrom = transform.position;
                hopStart = first ? -99f : Time.time;
            }

            if (shownHolder == null) shownHolder = Find(shownHolderId);
            if (shownHolder == null)
            {
                SetRingVisible(false);
                return;
            }

            Transform holder = shownHolder.transform;
            Vector3 back = Vector3.ProjectOnPlane(-holder.forward, Vector3.up);
            back = back.sqrMagnitude > 0.0001f ? back.normalized : Vector3.back;
            Vector3 target = holder.position + Vector3.up * bagHeight + back * bagBackOffset;
            float hop = (Time.time - hopStart) / HopTime;
            transform.position = hop < 1f
                ? Vector3.Lerp(hopFrom, target, hop) + Vector3.up * (Mathf.Sin(hop * Mathf.PI) * 0.8f)
                : target;
            transform.rotation = Quaternion.LookRotation(back, Vector3.up);

            float remaining = Mathf.Max(0f, Remaining);
            float left = Mathf.Clamp01(remaining / Mathf.Max(fuseLength.Value, 0.1f));
            bool panic = remaining <= panicTime;
            float rate = Mathf.Lerp(14f, 2.5f, left);
            float pulse = Mathf.Max(0f, Mathf.Sin(Time.time * rate));

            // Bolsa: late, se tambalea y se pone roja. Si la lleva en la mano (objeto equipado), la de la espalda no sale.
            bool inHand = shownHolder.Inventory != null && shownHolder.Inventory.EquippedItem != null &&
                          shownHolder.Inventory.EquippedItem.Effect is PopcornEffect;
            visual.localScale = visualRestScale * (1f + 0.18f * pulse);
            visual.localRotation = Quaternion.Euler(Mathf.Sin(Time.time * rate * 0.5f) * 10f, 0f, Mathf.Cos(Time.time * rate * 0.4f) * 8f);
            if (visualRenderer != null)
            {
                foreach (Renderer r in bagRenderers) if (r != null) r.enabled = !inHand;
                bagBlock ??= new MaterialPropertyBlock();
                Color bag = Color.Lerp(Color.white, fusePanicColor, (1f - left) * (0.4f + 0.6f * pulse));
                bagBlock.SetColor(FlatFx.BaseColorId, bag);
                visualRenderer.SetPropertyBlock(bagBlock);
            }

            // Anillo de la mecha en el suelo: se vacía con el tiempo; al final, rojo y parpadeando.
            if (fuseRing != null)
            {
                bool on = !panic || Mathf.Repeat(Time.time * rate * 0.3f, 1f) < 0.7f;
                SetRingVisible(on);
                Color color = Color.Lerp(fusePanicColor, fuseColor, left);
                Vector3 feet = holder.position + Vector3.up * 0.03f;
                float beat = 1f + 0.06f * pulse;
                fuseRing.Transform.SetPositionAndRotation(feet, Quaternion.identity);
                fuseRing.Transform.localScale = Vector3.one * fuseRingRadius * beat;
                fuseRing.Colors(color, color, new Color(0.12f, 0.1f, 0.18f));
                fuseRing.Window(left, 0f);
                fuseRingBack.Transform.SetPositionAndRotation(feet - Vector3.up * 0.005f, Quaternion.identity);
                fuseRingBack.Transform.localScale = Vector3.one * fuseRingRadius * beat;
            }

            // Palomitas que saltan, cada vez más seguido.
            if (visualRenderer != null && Time.time >= nextPop)
            {
                nextPop = Time.time + 1f / Mathf.Lerp(popsPerSecond.y, popsPerSecond.x, left);
                Vector3 velocity = Random.insideUnitSphere * 1.5f + Vector3.up * Random.Range(2.5f, 4f);
                FlyAwayDebris kernel = FlyAwayDebris.Spawn(visualRenderer, velocity, 720f, 0.5f);
                if (kernel != null)
                {
                    if (inHand) kernel.transform.position = holder.position + Vector3.up * 0.5f;
                    kernel.transform.localScale *= Random.Range(0.18f, 0.28f);
                }
            }
        }

        void SetRingVisible(bool visible)
        {
            if (fuseRing == null) return;
            fuseRing.Visible = visible;
            fuseRingBack.Visible = visible;
        }

        // Anillo en el suelo, suelto en la escena (no gira ni late con la bolsa). Debajo, uno oscuro con lo ya gastado.
        void BuildFuseRing()
        {
            if (flatMaterial == null) return;
            Mesh arc = FlatMeshes.Arc(1f, 0f, 360f, 0.14f, 0f, 64);
            Color dark = new(0.12f, 0.1f, 0.18f, 1f);
            fuseRingBack = new FlatPiece("PopcornFuseBack", null, arc, flatMaterial, 0).Colors(dark, dark, dark);
            fuseRing = new FlatPiece("PopcornFuse", null, arc, flatMaterial, 1);
        }

        public override void OnDestroy()
        {
            armed.Remove(this);
            if (fuseRing != null) Destroy(fuseRing.Transform.gameObject);
            if (fuseRingBack != null) Destroy(fuseRingBack.Transform.gameObject);
            base.OnDestroy();
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void PassedRpc(ulong toId)
        {
            PlayerController to = Find(toId);
            passSfx.Play(to != null ? to.transform.position : transform.position);
            if (to != null && to.IsOwner) PlayerRumble.Rumble(to, 0.25f, 0.35f, 0.15f);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        void ExplodedRpc(ulong holderObjectId, Vector3 position)
        {
            hiddenVisual = true;
            explodeSfx.Play(position);

            // Palomitas saltando por todas partes.
            if (visualRenderer != null)
            {
                for (int i = 0; i < 12; i++)
                {
                    Vector3 velocity = Random.insideUnitSphere * 4f + Vector3.up * Random.Range(3f, 6f);
                    FlyAwayDebris debris = FlyAwayDebris.Spawn(visualRenderer, velocity, 720f, 0.8f);
                    if (debris != null) debris.transform.localScale *= Random.Range(0.15f, 0.3f);
                }
                foreach (Renderer r in bagRenderers) if (r != null) r.enabled = false;
            }
            SetRingVisible(false);

            PlayerController holder = Find(holderObjectId);
            if (holder != null && holder.IsOwner) PlayerRumble.Rumble(holder, 0.8f, 0.8f, 0.35f);

            if (flatMaterial != null) ItemFlashFx.Spawn(position, flatMaterial, flashColor);
        }
    }
}
