using System.Collections;
using System.Collections.Generic;
using Racoon.Feedback;
using Racoon.Items;
using Racoon.VFX;
using UnityEngine;
using Unity.Netcode;

namespace Racoon.Player
{
    /// <summary>
    /// Parte visual del uso de objetos:
    ///  - El modelo en la mano (lo ven TODOS los clientes): entra con un pop, se balancea y, al cambiar de objeto,
    ///    el anterior se guarda a la espalda; al usarlo, se encoge (el de verdad ya lo ha creado el servidor).
    ///  - Mientras apuntas (solo el dueño): arco de puntos con la trayectoria real y un anillo donde caerá.
    ///    Con el stick hacia atrás el arco pasa a «soltar detrás» (otro color).
    ///    Manteniendo Apuntar sale además un círculo con el alcance y el arco va al punto que mueve el stick.
    /// Cuándo se usa el objeto lo decide PlayerController (mantener Usar = apuntar, soltar = usar);
    /// aquí solo se lee <see cref="PlayerController.IsAimingItem"/> / <see cref="PlayerController.IsAimingBehind"/>
    /// / <see cref="PlayerController.IsAimingTarget"/>.
    /// </summary>
    public class PlayerItemHandler : NetworkBehaviour
    {
        [Header("Referencias")]
        [SerializeField] PlayerInventory inventory;
        [SerializeField] PlayerController controller;

        [Header("Puntos del jugador")]
        [Tooltip("Punto donde se verá el objeto equipado.")]
        [SerializeField] Transform itemHoldPoint;

        [Tooltip("Punto desde donde se lanzarán los objetos.")]
        [SerializeField] Transform throwPoint;

        [Header("Objeto en la mano")]
        [Tooltip("Duración del pop al aparecer en la mano.")]
        [SerializeField, Min(0.01f)] float equipPopTime = 0.25f;
        [Tooltip("Balanceo en reposo (grados).")]
        [SerializeField, Min(0f)] float swayDegrees = 7f;
        [Tooltip("Bote en reposo (metros, locales del punto de agarre).")]
        [SerializeField, Min(0f)] float swayBob = 0.015f;

        [Header("Apuntado")]
        [Tooltip("Opcional: flecha que aparece mientras mantenemos pulsado Use con un objeto.")]
        [SerializeField] GameObject aimArrow;

        [Tooltip("Segundos manteniendo Use antes de enseñar el apuntado. Así un toque rápido no lo hace parpadear.")]
        [SerializeField, Min(0f)] float aimArrowDelay = 0.12f;

        [Tooltip("M_VFX_ToonFlat. Arco de puntos y anillo de caída (sin él no salen).")]
        [SerializeField] Material flatMaterial;

        [Tooltip("Capas contra las que se calcula dónde cae el objeto.")]
        [SerializeField] LayerMask arcGroundMask = Physics.DefaultRaycastLayers;

        [Tooltip("Metros entre punto y punto del arco.")]
        [SerializeField, Min(0.05f)] float arcDotSpacing = 0.35f;

        [Tooltip("Tamaño de cada punto del arco (metros).")]
        [SerializeField, Min(0.01f)] float arcDotSize = 0.05f;

        [Tooltip("Radio del anillo donde caerá (metros).")]
        [SerializeField, Min(0.05f)] float landingRingRadius = 0.3f;

        [SerializeField] Color arcColor = Color.white;
        [Tooltip("Color del arco al soltarlo detrás.")]
        [SerializeField] Color arcBehindColor = new(1f, 0.6f, 0.2f);
        [Tooltip("Chorro del extintor cortado por algo (la espuma cae antes o no cae).")]
        [SerializeField] Color sprayBlockedColor = new(1f, 0.35f, 0.35f);
        [Tooltip("Color del arco y del anillo cuando la asistencia del mando se engancha a un rival.")]
        [SerializeField] Color arcLockedColor = new(1f, 0.32f, 0.25f);

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al CAMBIAR de objeto: «swish» corto de meter una cosa en la mochila y sacar otra. Lo oyen todos, sale del jugador.")]
        [SerializeField] SfxCue switchSfx = new();

        const int MaxArcDots = 36;
        // Sin HUD (o si la ruleta no llega a arrancar), cuánto se espera antes de enseñarlo igualmente.
        const float RevealGrace = 0.6f;
        const float RevealTimeout = 6f;
        const float ArcMaxTime = 2f, ArcStep = 0.03f, ArcMarchSpeed = 1.2f;

        GameObject currentHeldVisual;
        ItemData currentItem;
        Vector3 heldRestScale;
        float heldPopStart = -99f;
        int lastCount;
        float aimHeldTime;
        // El objeto recién cogido espera a que la ruleta del HUD lo descubra (solo el nuevo, no uno que ya llevaba).
        bool heldAwaitingReveal, sawRouletteSpin;
        float heldCreatedTime;
        // Retroceso al usar un objeto que se queda en la mano (el extintor a cada disparo).
        float heldKickTime = -99f;
        // Mientras sale el chorro del extintor (0-1).
        float sprayHold;

        // UI propia de cada objeto (ItemEffect.OwnerHudPrefab): se crea la primera vez que se equipa y se queda.
        readonly Dictionary<GameObject, GameObject> itemHuds = new();

        // Apuntado (solo dueño)
        GameObject arcRoot;
        readonly List<FlatPiece> arcDots = new();
        FlatPiece landingRing;
        FlatPiece rangeRing;
        // Variante del extintor: huella del muro en el suelo (banda + bolitas de espuma que botan encima).
        readonly List<Vector3> arcPoints = new();

        void Awake()
        {
            if (inventory == null)
                inventory = GetComponent<PlayerInventory>();

            if (controller == null)
                controller = GetComponent<PlayerController>();

            if (aimArrow != null)
                aimArrow.SetActive(false);
        }

        public override void OnNetworkSpawn()
        {
            inventory.EquippedItemChanged += OnEquippedItemChanged;
            inventory.ItemAdded += OnItemAdded;
            if (controller != null) controller.onItemUsed?.AddListener(OnItemUsed);

            lastCount = inventory.Count;
            OnEquippedItemChanged(inventory.EquippedItem);
        }

        public override void OnNetworkDespawn()
        {
            inventory.EquippedItemChanged -= OnEquippedItemChanged;
            inventory.ItemAdded -= OnItemAdded;
            if (controller != null) controller.onItemUsed?.RemoveListener(OnItemUsed);
        }

        // Lo usado sigue en la mano (no se ha gastado): da un culatazo.
        void OnItemUsed(ItemData item)
        {
            if (item != null && item == currentItem && inventory.EquippedItem == item) heldKickTime = Time.time;
        }

        public override void OnDestroy()
        {
            if (arcRoot != null)
                Destroy(arcRoot);
            foreach (GameObject hud in itemHuds.Values)
                if (hud != null) Destroy(hud);

            base.OnDestroy();
        }

        // ---------------- Objeto en la mano ----------------

        // Con el inventario vacío, la lista y el slot equipado llegan en dos avisos: primero el objeto entra (aún sin
        // equipar, así que no se ve nada) y después se equipa, cuando el recuento ya no cambia. Por eso «recién
        // cogido» se marca aquí y no solo comparando el recuento.
        ItemData pendingReveal;

        void OnItemAdded(int slot, ItemData item)
        {
            pendingReveal = item;
            // Si el slot llegó antes que la lista, el modelo ya se ha creado este mismo instante: se oculta igual.
            if (item == currentItem && currentHeldVisual != null && !heldAwaitingReveal && Time.time - heldCreatedTime < 0.2f)
            {
                heldAwaitingReveal = true;
                sawRouletteSpin = false;
                pendingReveal = null;
            }
        }

        void OnEquippedItemChanged(ItemData item)
        {
            int count = inventory.Count;
            bool used = count < lastCount;
            bool picked = count > lastCount;
            lastCount = count;

            // El inventario puede avisar dos veces seguidas con el mismo objeto.
            if (item == currentItem && (currentHeldVisual != null || item == null))
            {
                // Ya llevaba uno equipado: el nuevo ha ido a otro hueco y no se ve hasta que cambie a él.
                if (item != null) pendingReveal = null;
                return;
            }

            bool switched = !used && currentItem != null && item != null;
            if (switched)
                switchSfx.Play(transform.position);

            if (currentHeldVisual != null)
            {
                // Aún no había llegado a la mano (se engancha un frame después): se tira sin animación.
                if (!currentHeldVisual.activeInHierarchy)
                    Destroy(currentHeldVisual.transform.parent.gameObject);
                else
                    StartCoroutine(used ? ShrinkAway(currentHeldVisual) : PutAway(currentHeldVisual));
            }

            currentHeldVisual = null;
            currentItem = item;
            EnsureItemHud(item);

            if (item == null || item.heldVisualPrefab == null || itemHoldPoint == null)
                return;

            currentHeldVisual = InstantiateVisual(item.heldVisualPrefab);
            heldAwaitingReveal = picked || item == pendingReveal;
            pendingReveal = null;
            sawRouletteSpin = false;
            heldCreatedTime = Time.time;
            heldRestScale = currentHeldVisual.transform.localScale;
            StartCoroutine(AttachNextFrame(currentHeldVisual));
        }

        // UI del objeto (p. ej. el manómetro del extintor): solo para la persona que lo lleva. Una por prefab; se
        // enseña y se esconde ella sola según lo que lleve equipado.
        void EnsureItemHud(ItemData item)
        {
            GameObject prefab = item != null && item.Effect != null ? item.Effect.OwnerHudPrefab : null;
            if (prefab == null || !IsOwner || controller == null || !controller.IsLocalHuman) return;
            if (itemHuds.TryGetValue(prefab, out GameObject existing) && existing != null) return;

            GameObject hud = Instantiate(prefab);
            itemHuds[prefab] = hud;
            foreach (IItemHud binder in hud.GetComponentsInChildren<IItemHud>(true))
                binder.Bind(controller);
        }

        // Copia SOLO visual: si el prefab es un objeto de red (p. ej. PF_BananaTrap) o lleva collider
        // (p. ej. PF_EnergyDrink) se le quitan scripts, física y colliders. Se queda bajo un padre desactivado
        // (sin física ni scripts arrancados) hasta que AttachNextFrame la pasa a la mano.
        //
        // No vale DestroyImmediate: en el host el objeto se recibe dentro del OnTriggerEnter de la ItemBox
        // y ahí Unity lo prohíbe; el collider se quedaba pegado al jugador y lo enganchaba en las paredes.
        internal static GameObject InstantiateVisual(GameObject prefab)
        {
            var holder = new GameObject("HeldVisualHolder");
            holder.SetActive(false);
            GameObject go = Instantiate(prefab, holder.transform);

            // Primero los de red y al revés del orden en que se añadieron (los que dependen de otros van detrás).
            MonoBehaviour[] behaviours = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i] is NetworkBehaviour) Destroy(behaviours[i]);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i] is not NetworkBehaviour) Destroy(behaviours[i]);
            foreach (Collider collider in go.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
                Destroy(collider);
            }
            foreach (Rigidbody body in go.GetComponentsInChildren<Rigidbody>(true))
                Destroy(body);

            return go;
        }

        // Destroy actúa al final del frame: al siguiente ya no quedan scripts, física ni colliders.
        IEnumerator AttachNextFrame(GameObject visual)
        {
            yield return null;

            if (visual == null || visual != currentHeldVisual || itemHoldPoint == null)
                yield break;

            GameObject holder = visual.transform.parent.gameObject;
            // Los que se llevan en el cuerpo (extintor) cuelgan del jugador; el resto, del punto de objetos.
            visual.transform.SetParent(currentItem != null && currentItem.heldOnBody ? transform : itemHoldPoint, false);
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            Destroy(holder);

            // Por si la pompa de visión lo marcó mientras aún no colgaba del jugador: lo de encima no se recorta.
            foreach (Renderer r in visual.GetComponentsInChildren<Renderer>(true))
                r.renderingLayerMask &= ~(1u << 30);

            heldPopStart = Time.time;
            ApplyHeldAnimation();
        }

        void LateUpdate()
        {
            ApplyHeldAnimation();
        }

        // Pop de entrada + balanceo en reposo.
        void ApplyHeldAnimation()
        {
            if (currentHeldVisual == null)
                return;

            Transform held = currentHeldVisual.transform;

            // Mientras la ruleta del HUD no lo ha descubierto, no se ve («sin definir»); al pararse entra con su pop.
            // Espera a ver la ruleta girar y pararse (puede arrancar unos frames tarde). Sin HUD, o si no llega a
            // girar, sale tras RevealGrace; RevealTimeout por si algo se queda colgado.
            if (heldAwaitingReveal)
            {
                bool spinning = inventory != null && inventory.IsRouletteSpinning;
                if (spinning) sawRouletteSpin = true;
                float age = Time.time - heldCreatedTime;
                bool hud = inventory != null && inventory.HasRouletteChecks;
                bool revealed = sawRouletteSpin ? !spinning : age >= (hud ? RevealGrace : 0.1f);
                if (!revealed && age < RevealTimeout)
                {
                    held.localScale = Vector3.zero;
                    return;
                }

                heldAwaitingReveal = false;
                heldPopStart = Time.time;
            }

            float pop = FlatFx.OutBack((Time.time - heldPopStart) / equipPopTime, 2.2f);
            held.localScale = heldRestScale * pop;

            float t = Time.time;
            float sway = currentItem != null ? currentItem.heldSway : 1f;
            Quaternion swayRotation = Quaternion.Euler(
                Mathf.Sin(t * 2.1f) * swayDegrees * 0.6f * sway,
                Mathf.Sin(t * 1.3f) * swayDegrees * sway,
                Mathf.Sin(t * 1.7f) * swayDegrees * 0.7f * sway);
            Vector3 offset = currentItem != null ? currentItem.heldOffset : Vector3.zero;
            Quaternion rotation = Quaternion.Euler(currentItem != null ? currentItem.heldEuler : Vector3.zero);

            // Culatazo: hacia atrás y la boca hacia arriba, y vuelve con un rebote.
            float kick = Time.time - heldKickTime;
            float recoil = kick < 0.35f ? Mathf.Exp(-12f * kick) * Mathf.Cos(kick * 26f) : 0f;

            // Rociando: el extintor no para de temblar y tira hacia atrás.
            sprayHold = Mathf.MoveTowards(sprayHold, controller != null && controller.IsSpraying ? 1f : 0f, Time.deltaTime / 0.08f);
            if (sprayHold > 0f)
            {
                swayRotation *= Quaternion.Euler(
                    (Mathf.Sin(t * 91f) * 2.2f - 6f) * sprayHold, Mathf.Sin(t * 73f + 1f) * 2.5f * sprayHold, Mathf.Sin(t * 83f + 2f) * 3f * sprayHold);
                offset += new Vector3(Mathf.Sin(t * 87f) * 0.008f, Mathf.Sin(t * 101f + 0.5f) * 0.008f, -0.035f + Mathf.Sin(t * 67f) * 0.008f) * sprayHold;
            }

            held.localRotation = rotation * swayRotation * Quaternion.Euler(-14f * recoil, 0f, 0f);
            held.localPosition = offset + Vector3.up * (Mathf.Sin(t * 3.2f) * swayBob * sway) + Vector3.back * (0.06f * recoil);
        }

        // Usado: se encoge en el sitio (el objeto de verdad ya sale del servidor).
        static IEnumerator ShrinkAway(GameObject visual)
        {
            Vector3 scale = visual.transform.localScale;
            for (float time = 0f; time < 0.1f && visual != null; time += Time.deltaTime)
            {
                visual.transform.localScale = scale * (1f - time / 0.1f);
                yield return null;
            }

            if (visual != null)
                Destroy(visual);
        }

        // Cambiado: da un saltito hacia la espalda del jugador encogiéndose, como si lo guardara en la mochila.
        IEnumerator PutAway(GameObject visual)
        {
            Transform held = visual.transform;
            held.SetParent(null, true);
            Vector3 start = held.position;
            Vector3 scale = held.localScale;
            const float duration = 0.25f;

            for (float time = 0f; time < duration && visual != null; time += Time.deltaTime)
            {
                float t = time / duration;
                Vector3 back = transform.position - transform.forward * 0.3f + Vector3.up * 1.1f;
                held.position = Vector3.Lerp(start, back, t) + Vector3.up * (Mathf.Sin(t * Mathf.PI) * 0.35f);
                held.localScale = scale * (1f - t * t);
                yield return null;
            }

            if (visual != null)
                Destroy(visual);
        }

        // ---------------- Apuntado (solo dueño) ----------------

        void Update()
        {
            if (!IsOwner)
                return;

            UpdateAim();
        }

        void UpdateAim()
        {
            // Solo al apuntar a mano: el toque rápido (autoapuntado) no enseña arco.
            bool aiming = controller != null && controller.IsAimingTarget;
            aimHeldTime = aiming ? aimHeldTime + Time.deltaTime : 0f;
            bool show = aiming && aimHeldTime >= aimArrowDelay;

            UpdateAimArrow(show);
            UpdateArc(show);
        }

        void UpdateAimArrow(bool show)
        {
            if (aimArrow == null)
                return;

            show &= throwPoint != null;
            if (aimArrow.activeSelf != show)
                aimArrow.SetActive(show);

            if (!show)
                return;

            aimArrow.transform.position = throwPoint.position;

            Vector3 direction = transform.forward;
            direction.y = 0f;

            if (direction.sqrMagnitude > 0.001f)
            {
                aimArrow.transform.rotation =
                    Quaternion.LookRotation(direction);
            }
        }

        // Simula la misma trayectoria que usará el servidor (ItemEffect.TryGetThrow + gravedad) hasta tocar algo.
        void UpdateArc(bool show)
        {
            ItemEffect effect = show && inventory.EquippedItem != null ? inventory.EquippedItem.Effect : null;
            bool behind = controller != null && controller.IsAimingBehind;
            bool atTarget = controller != null && controller.IsAimingTarget;
            Vector3 start = default, velocity = default;

            if (effect == null || flatMaterial == null ||
                !(atTarget
                    ? effect.TryGetThrowAt(controller, controller.AimTarget, out start, out velocity)
                    : effect.TryGetThrow(controller, behind, out start, out velocity)))
            {
                HideArc();
                return;
            }

            EnsureArc();

            arcPoints.Clear();
            arcPoints.Add(start);
            Vector3 previous = start;
            bool landed = false;
            Vector3 landing = start, landingNormal = Vector3.up;

            Vector3 gravity = Physics.gravity * effect.ThrowGravityScale;

            // Chorro (extintor): línea recta de la boquilla a donde cae la espuma y, en vez del anillo de caída, un círculo
            // del tamaño de la bola. Si algo corta el chorro, se para ahí y se pinta en rojo.
            bool spray = effect.ContinuousUse;
            bool sprayOk = false, sprayBlocked = false;
            Vector3 sprayPoint = default;
            float sprayRadius = 0f;
            if (spray)
            {
                sprayOk = effect.TryGetSprayPreview(controller, controller.AimTarget, out sprayPoint, out sprayRadius, out sprayBlocked);
                arcPoints.Add(sprayPoint + Vector3.up * 0.3f);
            }

            for (float t = ArcStep; !spray && t <= ArcMaxTime; t += ArcStep)
            {
                Vector3 point = start + velocity * t + 0.5f * t * t * gravity;

                if (Physics.Linecast(previous, point, out RaycastHit hit, arcGroundMask, QueryTriggerInteraction.Ignore) &&
                    hit.collider.GetComponentInParent<PlayerController>() != controller)
                {
                    landing = hit.point;
                    landingNormal = hit.normal;
                    arcPoints.Add(landing);
                    landed = true;
                    break;
                }

                arcPoints.Add(point);
                previous = point;
            }

            // Enganchado a un rival (asistencia del mando): otro color y el anillo late más grande.
            bool locked = atTarget && controller.AimAssistTarget != null;
            Color color = behind ? arcBehindColor : locked ? arcLockedColor : arcColor;
            if (spray && (sprayBlocked || !sprayOk)) color = sprayBlockedColor;
            Color outline = new(0.12f, 0.1f, 0.18f);
            // Rociando no hacen falta bolitas: ya se ve el chorro.
            if (spray) arcPoints.Clear();
            PlaceDots(color, outline);

            if (spray)
            {
                landed = sprayOk;
                landing = sprayPoint;
                landingNormal = Vector3.up;
            }

            landingRing.Visible = landed;

            if (landed)
            {
                landingRing.Transform.SetPositionAndRotation(
                    landing + landingNormal * 0.02f,
                    Quaternion.FromToRotation(Vector3.up, landingNormal));
                float beat = locked ? 1.35f + 0.18f * Mathf.Sin(Time.time * 16f) : 1f + 0.1f * Mathf.Sin(Time.time * 10f);
                landingRing.Transform.localScale = Vector3.one * (spray ? sprayRadius : landingRingRadius) * beat;
                landingRing.Colors(color, Color.Lerp(color, Color.white, 0.5f), outline);
            }

            rangeRing.Visible = atTarget;

            if (atTarget)
            {
                rangeRing.Transform.SetPositionAndRotation(transform.position + Vector3.up * 0.02f, Quaternion.identity);
                rangeRing.Transform.localScale = Vector3.one * controller.AimTargetRange;
                rangeRing.Colors(color, color, outline);
            }
        }

        // Puntos repartidos a distancia fija a lo largo del arco, avanzando poco a poco (efecto «hormigas»).
        void PlaceDots(Color color, Color outline)
        {
            float march = Mathf.Repeat(Time.time * ArcMarchSpeed, 1f) * arcDotSpacing;
            float nextDistance = march;
            float travelled = 0f;
            int dot = 0;

            for (int i = 1; i < arcPoints.Count && dot < arcDots.Count; i++)
            {
                Vector3 a = arcPoints[i - 1], b = arcPoints[i];
                float segment = Vector3.Distance(a, b);

                while (nextDistance <= travelled + segment && dot < arcDots.Count)
                {
                    float k = segment > 0f ? (nextDistance - travelled) / segment : 0f;
                    FlatPiece piece = arcDots[dot++];
                    piece.Transform.SetPositionAndRotation(Vector3.Lerp(a, b, k), FlatFx.Billboard());
                    piece.Transform.localScale = Vector3.one * arcDotSize;
                    piece.Colors(color, color, outline);
                    piece.Visible = true;
                    nextDistance += arcDotSpacing;
                }

                travelled += segment;
            }

            for (; dot < arcDots.Count; dot++)
                arcDots[dot].Visible = false;
        }

        void EnsureArc()
        {
            if (arcRoot != null)
                return;

            // Fuera del jugador: no gira ni escala con él.
            arcRoot = new GameObject(name + " (Aim)");
            Mesh dotMesh = FlatMeshes.Burst(2, 10, 1f, 0f, 0.18f);

            for (int i = 0; i < MaxArcDots; i++)
                arcDots.Add(new FlatPiece("ArcDot", arcRoot.transform, dotMesh, flatMaterial, 2));

            landingRing = new FlatPiece("LandingRing", arcRoot.transform, FlatMeshes.Arc(1f, 0f, 360f, 0.12f, 0f, 40), flatMaterial, 1);
            rangeRing = new FlatPiece("RangeRing", arcRoot.transform, FlatMeshes.Arc(1f, 0f, 360f, 0.008f, 0f, 96), flatMaterial);

        }

        void HideArc()
        {
            if (arcRoot == null)
                return;

            foreach (FlatPiece dot in arcDots)
                dot.Visible = false;

            landingRing.Visible = false;
            rangeRing.Visible = false;
        }
    }
}
