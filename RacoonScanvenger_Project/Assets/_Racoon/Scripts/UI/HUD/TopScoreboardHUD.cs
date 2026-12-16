using System;
using System.Collections.Generic;
using Racoon.Gameplay;
using Racoon.Items;
using Racoon.Player;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using Random = UnityEngine.Random;

namespace Racoon.UI.HUD
{
    /// <summary>
    /// Marcador superior de 1 a 4 jugadores (colocación tipo party game). Las fichas llenan primero las esquinas:
    /// P1 arriba a la izquierda, P2 arriba a la derecha, P3 y P4 al lado de ellos hacia el centro. El centro queda libre
    /// para el reloj. Las fichas de la derecha van en espejo (retrato hacia fuera).
    /// Cada ficha usa las piezas de P5Pastel: retrato con el render en vivo del jugador y panel de puntos con rodillos.
    ///  - Puntos (de <see cref="MatchStandings"/>): los rodillos giran hacia el valor nuevo y saltan, como en P5Pastel.
    ///    «+N» dorado al vender («¡VENTA!» si es mucho); robo: «-N» rojo al robado, «+N» morado y «¡ROBO!» al ladrón;
    ///    loot perdido de la bolsa: «-N» naranja.
    ///  - Render en vivo: el mismo que P5Pastel si ese HUD ya graba a ese jugador (P1 y P2); si no, una cámara propia
    ///    (la HUDPortraitCamera del prefab del jugador o una grúa automática) en una capa propia por ficha.
    ///  - Objetos: solo los de los jugadores de este ordenador (uno: abajo a la derecha; varios: bajo sus fichas),
    ///    siempre con su color (la ruleta enseña los iconos de verdad, nunca siluetas).
    /// Montaje: PF_HUD_MarcadorSuperior (Canvas Screen Space - Camera; la cámara la pone CanvasCameraBinder).
    /// </summary>
    public class TopScoreboardHUD : MonoBehaviour
    {
        [Serializable]
        public class Card
        {
            public RectTransform root;
            public CanvasGroup group;
            [Tooltip("Piezas que se tiñen del color del jugador.")]
            public Image[] tinted = new Image[0];
            [Tooltip("Render en vivo del jugador (dentro de la máscara del círculo).")]
            public RawImage portrait;
            [Tooltip("Lo que se ve mientras no hay render.")]
            public GameObject portraitPlaceholder;
            public RectTransform portraitFrame;
            public TMP_Text label;
            [Header("Puntos (rodillos de P5Pastel)")]
            public RectTransform scorePanel;
            public RectTransform[] reels = new RectTransform[4];
            [Tooltip("Tiras 0-9,0-9,0,1: para ver el dígito d, anchoredPosition.y = reelOffset + d * reelPitch.")]
            public RectTransform[] reelStrips = new RectTransform[4];
            [Header("Avisos y objeto")]
            [Tooltip("Plantilla de «+N» / «-N» (desactivada).")]
            public TMP_Text popTemplate;
            [Tooltip("Plantilla del rótulo («¡VENTA!», «¡ROBO!»; desactivada).")]
            public TMP_Text wordTemplate;
            public RectTransform itemBox;
            public Image itemIcon;
            public GameObject itemEmpty;
            public RectTransform crown;
        }

        [SerializeField] Card[] cards = new Card[4];

        [Header("Objetos del jugador local (uno solo en este ordenador)")]
        [SerializeField] RectTransform localItemBox;
        [SerializeField] Image localItemIcon;
        [SerializeField] GameObject localItemEmpty;

        [Header("Colocación (px a 2560×1440)")]
        [SerializeField] float cardWidth = 360f;
        [Tooltip("Distancia del borde de la pantalla a la ficha de la esquina.")]
        [SerializeField] float edgeMargin = 40f;
        [Tooltip("Separación entre centros de las dos fichas de un mismo lado.")]
        [SerializeField] float spacing = 380f;
        [SerializeField] float topMargin = 30f;

        [Header("Rodillos")]
        [SerializeField] float reelPitch = 100f;
        [SerializeField] float reelOffset = 50f;

        [Header("Render en vivo")]
        [Tooltip("Primera capa libre para los retratos propios: la ficha i usa esta + i (sin colisiones, nadie más la usa).")]
        [SerializeField, Range(8, 28)] int firstPortraitLayer = 24;
        [SerializeField, Min(64)] int portraitResolution = 384;
        [SerializeField, Range(10f, 60f)] float craneFieldOfView = 28f;

        [Header("Colores")]
        [SerializeField] Color[] fallbackColors =
        {
            new(0.98f, 0.45f, 0.5f), new(0.4f, 0.62f, 1f), new(0.45f, 0.85f, 0.55f), new(1f, 0.78f, 0.3f),
        };
        [SerializeField] Color gainColor = new(1f, 0.82f, 0.2f);
        [SerializeField] Color lossColor = new(1f, 0.3f, 0.35f);
        [SerializeField] Color stealColor = new(0.72f, 0.45f, 1f);
        [SerializeField] Color dropColor = new(1f, 0.6f, 0.2f);
        [SerializeField] Color outlineColor = new(0.294f, 0.263f, 0.4f);

        [Header("Puntos")]
        [Tooltip("A partir de estos puntos en una venta sale «¡VENTA!» y el salto es mayor.")]
        [SerializeField] int bigSale = 50;

        [Header("Vista previa (sin partida)")]
        [Tooltip("0 = apagado. 1-4: simula ese número de jugadores con eventos al azar si no hay partida.")]
        [SerializeField, Range(0, 4)] int previewPlayers;

        static readonly Color[] EnergyColors =
        {
            new Color32(0xE0, 0x27, 0x35, 0xFF), new Color32(0xFF, 0x9A, 0x2E, 0xFF), new Color32(0xFF, 0xE0, 0x4A, 0xFF),
            new Color32(0x3F, 0xD0, 0x7A, 0xFF), new Color32(0x3F, 0xB8, 0xF5, 0xFF), new Color32(0x7A, 0x5C, 0xF5, 0xFF),
        };

        const float ReelTime = .75f, HopTime = .45f, BobPeriod = 1.6f, RouletteTime = .6f;
        static float Now => Time.unscaledTime;

        class Crane
        {
            public PlayerController player;
            public Camera camera;
            public HUDPortraitCamera rig;
            public RenderTexture texture;
            public readonly List<(GameObject go, int layer)> moved = new();
            public int sourceMask;
            public float height = 1f;
            public bool placed;
        }

        class Slot
        {
            public MatchStandings.Standing standing;
            public Action inventoryHandler;
            public Action<PlayerState> actionHandler;
            public int banked, itemCount;
            public bool saleThisFrame, leader, energized, mirrored;
            public float hop = -10f, hopSize = 1f, shake = -10f, wobble, crownChange = -10f, itemBounce = -10f, rouletteEnd = -10f;
            public ItemData item;
            public Vector2 crownRest, itemRest;
            public readonly Vector2[] reelRest = new Vector2[4];
            public readonly float[] reelPos = new float[4], reelFrom = new float[4], reelTo = new float[4];
            public readonly float[] reelStart = { -99f, -99f, -99f, -99f };
            public readonly int[] reelDigit = new int[4];
            public readonly List<(RectTransform rect, Vector2 rest)> children = new();
            public readonly Crane crane = new();
        }

        readonly Slot[] slots = new Slot[4];
        readonly List<(TMP_Text text, RectTransform rect, float start, float life, Vector2 from, Vector2 to, float scale)> pops = new();
        readonly List<(RectTransform rect, Image image, float start, Vector2 from)> flying = new();
        readonly List<ItemData> pool = new();
        MatchStandings standings;
        HUDPlayerColors colors;
        HUDLivePortraits sharedPortraits;
        int shownCount = -1, localOwner = -1;
        bool itemsUnderCards;
        Vector2 localItemRest;
        float nextSearch, nextPreviewEvent, nextCameraSync;

        void Awake()
        {
            if (localItemBox) localItemRest = localItemBox.anchoredPosition;
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i] = new Slot();
                var card = Get(i);
                if (card == null) continue;
                int index = i;
                slot.inventoryHandler = () => OnInventory(index);
                slot.actionHandler = state => OnAction(index, state);
                foreach (RectTransform child in card.root) slot.children.Add((child, child.anchoredPosition));
                if (card.crown) slot.crownRest = card.crown.anchoredPosition;
                if (card.itemBox) slot.itemRest = card.itemBox.anchoredPosition;
                for (int r = 0; r < 4; r++)
                    if (Reel(card, r)) slot.reelRest[r] = Reel(card, r).anchoredPosition;
                if (card.popTemplate) card.popTemplate.gameObject.SetActive(false);
                if (card.wordTemplate) card.wordTemplate.gameObject.SetActive(false);
                if (card.crown) card.crown.gameObject.SetActive(false);
                if (card.label)
                {
                    card.label.outlineWidth = 0.2f;
                    card.label.outlineColor = outlineColor;
                }
                SetPortrait(i, null);
                SetScore(i, 0, false);
                ShowItem(i, null);
            }
        }

        Card Get(int i) => cards != null && i < cards.Length && cards[i] != null && cards[i].root ? cards[i] : null;
        static RectTransform Reel(Card c, int i) => c.reels != null && i < c.reels.Length ? c.reels[i] : null;
        static RectTransform Strip(Card c, int i) => c.reelStrips != null && i < c.reelStrips.Length ? c.reelStrips[i] : null;

        void OnEnable()
        {
            standings = FindFirstObjectByType<MatchStandings>();
            colors = FindFirstObjectByType<HUDPlayerColors>();
            sharedPortraits = FindFirstObjectByType<HUDLivePortraits>();
            Subscribe(true);
            Rebind();
        }

        void OnDisable()
        {
            Subscribe(false);
            for (int i = 0; i < slots.Length; i++)
            {
                Unbind(i);
                ReleaseCrane(i);
            }
        }

        void Subscribe(bool on)
        {
            if (!standings) return;
            if (on)
            {
                standings.PlayersChanged += Rebind;
                standings.Scored += OnScored;
                standings.PendingChanged += OnPending;
                standings.LeaderChanged += RefreshLeader;
            }
            else
            {
                standings.PlayersChanged -= Rebind;
                standings.Scored -= OnScored;
                standings.PendingChanged -= OnPending;
                standings.LeaderChanged -= RefreshLeader;
            }
        }

        // ---------------- Jugadores ----------------

        void Rebind()
        {
            if (!standings) return;
            var players = standings.Players;
            for (int i = 0; i < slots.Length; i++)
            {
                var standing = i < players.Count ? players[i] : null;
                if (slots[i].standing != standing) Bind(i, standing);
            }
            RefreshLeader();
        }

        void Unbind(int i)
        {
            var slot = slots[i];
            var standing = slot?.standing;
            if (standing == null) return;
            if (standing.Inventory) standing.Inventory.InventoryChanged -= slot.inventoryHandler;
            if (standing.Controller) standing.Controller.ActionStarted -= slot.actionHandler;
            slot.standing = null;
        }

        void Bind(int i, MatchStandings.Standing standing)
        {
            Unbind(i);
            ReleaseCrane(i);
            var slot = slots[i];
            slot.standing = standing;
            slot.banked = standing != null ? standing.Banked : 0;
            slot.leader = false;
            slot.rouletteEnd = -10f;
            SetScore(i, slot.banked, false);
            if (standing == null) return;
            if (standing.Inventory)
            {
                standing.Inventory.InventoryChanged += slot.inventoryHandler;
                FillPool(standing.Inventory.Database);
            }
            if (standing.Controller) standing.Controller.ActionStarted += slot.actionHandler;
            slot.itemCount = standing.Inventory ? standing.Inventory.Count : 0;
            slot.item = CurrentItem(standing.Inventory);
            ShowItem(i, slot.item);
            var card = Get(i);
            if (card != null && card.label) card.label.text = "P" + (i + 1);
        }

        int ActiveCount()
        {
            if (standings && standings.Players.Count > 0) return Mathf.Min(standings.Players.Count, 4);
            return previewPlayers;
        }

        Color PlayerColor(int i) =>
            colors ? colors.Get(i + 1) : fallbackColors != null && i < fallbackColors.Length ? fallbackColors[i] : Color.white;

        // ---------------- Eventos ----------------

        void OnScored(MatchStandings.Standing standing, int gained)
        {
            int i = IndexOf(standing);
            if (i >= 0) slots[i].saleThisFrame = true; // la venta la anima CheckBanked con el resto de cambios
        }

        void OnPending(MatchStandings.Standing standing, int before, int now)
        {
            int i = IndexOf(standing);
            if (i < 0) return;
            var slot = slots[i];
            // Bajada sin venta: ha perdido loot (golpe fuerte, plátano)
            if (now < before && standing.Banked == slot.banked && !slot.saleThisFrame)
            {
                Pop(i, "-" + (before - now), dropColor, 0.65f, false);
                slot.shake = Now;
            }
        }

        void OnInventory(int i)
        {
            var slot = slots[i];
            var inventory = slot.standing?.Inventory;
            int count = inventory ? inventory.Count : 0;
            var item = CurrentItem(inventory);
            if (count > slot.itemCount)
            {
                // Recogido: la caja bota y hace una ruleta corta (con los iconos de verdad) antes de enseñar el objeto
                slot.itemBounce = Now;
                slot.rouletteEnd = Now + RouletteTime;
            }
            else if (count < slot.itemCount && slot.item)
            {
                // Usado: el icono sale disparado
                FlyIcon(i);
                slot.itemBounce = Now;
                slot.rouletteEnd = -10f;
            }
            slot.itemCount = count;
            slot.item = item;
            if (Now >= slot.rouletteEnd) ShowItem(i, item);
        }

        void OnAction(int i, PlayerState state)
        {
            if (state.IsStun()) slots[i].shake = Now;
        }

        void RefreshLeader()
        {
            for (int i = 0; i < slots.Length; i++)
            {
                bool leader = standings && slots[i].standing != null && standings.Leader == slots[i].standing;
                SetLeader(i, leader);
            }
        }

        void SetLeader(int i, bool leader)
        {
            var slot = slots[i];
            if (slot.leader == leader) return;
            slot.leader = leader;
            slot.crownChange = Now;
            var card = Get(i);
            if (card != null && card.crown && leader) card.crown.gameObject.SetActive(true);
        }

        int IndexOf(MatchStandings.Standing standing)
        {
            for (int i = 0; i < slots.Length; i++)
                if (slots[i].standing == standing && standing != null) return i;
            return -1;
        }

        static ItemData CurrentItem(PlayerInventory inventory)
        {
            if (!inventory || !inventory.IsSpawned) return null;
            return inventory.HasEquipped ? inventory.EquippedItem : inventory.GetItemAt(0);
        }

        void FillPool(ItemDatabase database)
        {
            if (!database || pool.Count > 0) return;
            for (int id = 0; id < database.Count; id++)
            {
                var item = database.Get(id);
                if (ItemModelIcons.Has(item)) pool.Add(item);
            }
        }

        // ---------------- Fotograma a fotograma ----------------

        void Update()
        {
            if (!standings && Now >= nextSearch)
            {
                nextSearch = Now + 1f;
                standings = FindFirstObjectByType<MatchStandings>();
                if (standings)
                {
                    Subscribe(true);
                    Rebind();
                }
            }
            if (Now >= nextSearch - 0.5f)
            {
                if (!colors) colors = FindFirstObjectByType<HUDPlayerColors>();
                if (!sharedPortraits) sharedPortraits = FindFirstObjectByType<HUDLivePortraits>();
            }

            int count = ActiveCount();
            if (count != shownCount) Layout(count);
            bool preview = previewPlayers > 0 && (!standings || standings.Players.Count == 0);
            if (preview) TickPreview(count);
            UpdateItemOwners(count, preview);

            for (int i = 0; i < slots.Length; i++)
            {
                var card = Get(i);
                if (card == null || i >= count) continue;
                if (!preview) CheckBanked(i);
                TickCard(i, card);
            }
            TickPops();
        }

        void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < slots.Length; i++) TickPortrait(i, dt);
            if (Now >= nextCameraSync) SyncOtherCameras();
        }

        // Esquinas primero: P1 izquierda, P2 derecha, P3 junto a P1, P4 junto a P2. Las de la derecha, en espejo.
        void Layout(int count)
        {
            shownCount = count;
            for (int i = 0; i < slots.Length; i++)
            {
                var card = Get(i);
                if (card == null) continue;
                bool on = i < count;
                if (card.root.gameObject.activeSelf != on) card.root.gameObject.SetActive(on);
                if (!on) continue;
                bool right = i % 2 == 1;
                int column = i / 2; // 0 = esquina, 1 = hacia el centro
                float x = edgeMargin + cardWidth * 0.5f + spacing * column;
                card.root.anchorMin = card.root.anchorMax = new Vector2(right ? 1f : 0f, 1f);
                card.root.pivot = new Vector2(0.5f, 1f);
                card.root.anchoredPosition = new Vector2(right ? -x : x, -topMargin);
                Mirror(slots[i], right);
                Hop(slots[i], 0.5f); // entrada
            }
        }

        // Las piezas de la ficha (retrato, panel, corona, caja...) cambian de lado; su contenido no se voltea
        static void Mirror(Slot slot, bool mirrored)
        {
            slot.mirrored = mirrored;
            float sign = mirrored ? -1f : 1f;
            foreach (var (rect, rest) in slot.children)
                if (rect) rect.anchoredPosition = new Vector2(rest.x * sign, rest.y);
        }

        static Vector2 Rest(Slot slot, Vector2 rest) => slot.mirrored ? new Vector2(-rest.x, rest.y) : rest;

        // Quién ve sus objetos y dónde: un solo jugador local → caja abajo a la derecha; varios → bajo sus fichas
        void UpdateItemOwners(int count, bool preview)
        {
            int locals = 0, last = -1;
            for (int i = 0; i < count; i++)
                if (IsLocal(i, preview)) { locals++; last = i; }
            int owner = locals == 1 ? last : -1;
            bool under = locals > 1;
            bool changed = owner != localOwner || under != itemsUnderCards;
            localOwner = owner;
            itemsUnderCards = under;
            if (localItemBox && localItemBox.gameObject.activeSelf != (localOwner >= 0)) localItemBox.gameObject.SetActive(localOwner >= 0);
            for (int i = 0; i < slots.Length; i++)
            {
                var card = Get(i);
                if (card == null || !card.itemBox) continue;
                bool on = itemsUnderCards && i < count && IsLocal(i, preview);
                if (card.itemBox.gameObject.activeSelf != on)
                {
                    card.itemBox.gameObject.SetActive(on);
                    changed = true;
                }
            }
            if (!changed) return;
            for (int i = 0; i < slots.Length; i++)
                if (Now >= slots[i].rouletteEnd) ShowItem(i, slots[i].item);
        }

        bool IsLocal(int i, bool preview)
        {
            if (preview) return i == 0;
            var controller = slots[i].standing?.Controller;
            return controller && controller.IsLocalHuman;
        }

        // Caja donde se ven los objetos de este jugador (ninguna si no es de este ordenador)
        bool ItemView(int i, out RectTransform box, out Image icon, out GameObject empty, out Vector2 rest)
        {
            box = null; icon = null; empty = null; rest = Vector2.zero;
            if (i == localOwner && localItemBox)
            {
                box = localItemBox; icon = localItemIcon; empty = localItemEmpty; rest = localItemRest;
                return true;
            }
            var card = Get(i);
            if (!itemsUnderCards || card == null || !card.itemBox || !card.itemBox.gameObject.activeSelf) return false;
            box = card.itemBox; icon = card.itemIcon; empty = card.itemEmpty; rest = Rest(slots[i], slots[i].itemRest);
            return true;
        }

        // Cambios de puntos asegurados: venta, robo (dar o recibir)
        void CheckBanked(int i)
        {
            var slot = slots[i];
            var standing = slot.standing;
            if (standing == null) return;
            int banked = standing.Banked;
            if (banked == slot.banked)
            {
                slot.saleThisFrame = false;
                return;
            }
            int delta = banked - slot.banked;
            slot.banked = banked;
            SetScore(i, banked, true);
            if (delta > 0 && slot.saleThisFrame)
            {
                bool big = delta >= bigSale;
                Pop(i, "+" + delta, gainColor, big ? 1f : 0.8f, true);
                Hop(slot, big ? 1.3f : 1f);
                if (big) Word(i, "¡VENTA!", gainColor);
            }
            else if (delta > 0)
            {
                Pop(i, "+" + delta, stealColor, 0.85f, true);
                Hop(slot, 1f);
                Word(i, "¡ROBO!", stealColor);
            }
            else
            {
                Pop(i, delta.ToString(), lossColor, 0.85f, false);
                slot.shake = Now;
            }
            slot.saleThisFrame = false;
        }

        static void Hop(Slot slot, float size)
        {
            slot.hop = Now;
            slot.hopSize = size;
        }

        // Rodillos como en P5Pastel: cada dígito gira siempre hacia delante hasta el nuevo
        void SetScore(int i, int total, bool animate)
        {
            var card = Get(i);
            if (card == null) return;
            var slot = slots[i];
            string digits = Mathf.Clamp(total, 0, 9999).ToString("0000");
            for (int r = 0; r < 4; r++)
            {
                int digit = digits[r] - '0';
                if (!animate)
                {
                    slot.reelDigit[r] = digit;
                    slot.reelPos[r] = digit;
                    slot.reelStart[r] = -99f;
                    PlaceStrip(card, r, digit);
                    continue;
                }
                if (digit == slot.reelDigit[r]) continue;
                float from = Mathf.Repeat(slot.reelPos[r], 10f);
                float to = digit;
                while (to <= from + .001f) to += 10f;
                slot.reelFrom[r] = from;
                slot.reelTo[r] = to;
                slot.reelStart[r] = Now;
                slot.reelDigit[r] = digit;
            }
        }

        void PlaceStrip(Card card, int r, float position)
        {
            var strip = Strip(card, r);
            if (strip) strip.anchoredPosition = new Vector2(strip.anchoredPosition.x, reelOffset + position * reelPitch);
        }

        void TickCard(int i, Card card)
        {
            var slot = slots[i];
            var controller = slot.standing?.Controller;
            slot.energized = controller && controller.EnergyDrinkVisible;
            bool dizzy = controller && controller.State.IsGrounded();

            Color color = slot.energized ? EnergyColors[Mathf.FloorToInt(Now / 0.07f) % EnergyColors.Length] : PlayerColor(i);
            foreach (var image in card.tinted)
                if (image) image.color = color;

            TickReels(card, slot);

            // Temblor (golpes, pérdidas) y tambaleo suave mientras está en el suelo
            float shake = 1f - Mathf.Clamp01((Now - slot.shake) / 0.45f);
            slot.wobble = Mathf.MoveTowards(slot.wobble, dizzy ? 1f : 0f, Time.unscaledDeltaTime * 4f);
            if (card.portraitFrame)
            {
                card.portraitFrame.localRotation = Quaternion.Euler(0f, 0f,
                    slot.wobble * 4f * Mathf.Sin(Now * 5f) + shake * 3f * Mathf.Sin(shake * 45f));
                float p = slot.energized ? 1f + 0.03f * Mathf.Sin(Now * 18f) : 1f;
                card.portraitFrame.localScale = new Vector3(p, p, 1f);
            }
            if (card.scorePanel) card.scorePanel.localRotation = Quaternion.Euler(0f, 0f, shake * 2f * Mathf.Sin(shake * 60f));
            if (card.group) card.group.alpha = 1f;

            TickItem(i, slot);
            TickCrown(card, slot);
        }

        void TickReels(Card card, Slot slot)
        {
            for (int r = 0; r < 4; r++)
            {
                if (slot.reelStart[r] < 0f) continue;
                float t = (Now - slot.reelStart[r]) / ReelTime;
                if (t >= 1f)
                {
                    slot.reelPos[r] = slot.reelTo[r] >= 10f ? slot.reelTo[r] - 10f : slot.reelTo[r];
                    slot.reelStart[r] = -99f;
                }
                else slot.reelPos[r] = Mathf.LerpUnclamped(slot.reelFrom[r], slot.reelTo[r], HUDAnim.Reel.Evaluate(t));
                PlaceStrip(card, r, slot.reelPos[r]);
            }

            // Al puntuar saltan los cuatro; el resto del tiempo se balancean (como P5Pastel)
            float hop = (Now - slot.hop) / HopTime;
            for (int r = 0; r < 4; r++)
            {
                var reel = Reel(card, r);
                if (!reel) continue;
                float y, scale = 1f;
                if (hop < 1f)
                {
                    y = HUDAnim.Peak(hop, .35f, 28f * slot.hopSize, HUDAnim.Bounce);
                    scale += HUDAnim.Peak(hop, .35f, .12f * slot.hopSize, HUDAnim.Bounce);
                }
                else
                {
                    float delay = r == 3 ? -1f : r % 2 == 1 ? -.5f : 0f;
                    y = HUDAnim.ReelBob(HUDAnim.Phase(Now, BobPeriod, delay));
                }
                reel.anchoredPosition = slot.reelRest[r] + new Vector2(0f, y);
                reel.localScale = new Vector3(scale, scale, 1f);
            }
        }

        void TickItem(int i, Slot slot)
        {
            if (!ItemView(i, out var box, out var icon, out var empty, out var rest))
            {
                // Sin caja a la vista: que la ruleta no se quede a medias para cuando vuelva
                if (slot.rouletteEnd > 0f && Now >= slot.rouletteEnd) slot.rouletteEnd = -10f;
                return;
            }
            float b = (Now - slot.itemBounce) / 0.4f;
            float s = b < 1f ? 1f + 0.15f * Mathf.Exp(-6f * b) * Mathf.Cos(b * 18f) : 1f;
            box.localScale = new Vector3(s, s, 1f);
            box.anchoredPosition = rest + new Vector2(0f, b < 1f ? 6f * Mathf.Sin(b * Mathf.PI) : 0f);

            if (Now < slot.rouletteEnd && pool.Count > 0 && icon)
            {
                // Ruleta corta con los iconos de verdad (con su color)
                var sprite = ItemModelIcons.Get(pool[Mathf.FloorToInt(Now / 0.06f) % pool.Count]);
                icon.sprite = sprite;
                icon.enabled = sprite;
                icon.color = Color.white;
                if (empty) empty.SetActive(false);
            }
            else if (slot.rouletteEnd > 0f)
            {
                slot.rouletteEnd = -10f;
                ShowItem(i, slot.item);
                slot.itemBounce = Now;
            }
            else if (icon && icon.enabled && icon.color != Color.white) icon.color = Color.white; // nunca oscuro
        }

        void TickCrown(Card card, Slot slot)
        {
            if (!card.crown || !card.crown.gameObject.activeSelf) return;
            Vector2 rest = Rest(slot, slot.crownRest);
            float t = Now - slot.crownChange;
            if (slot.leader)
            {
                float k = Mathf.Clamp01(t / 0.35f);
                float y = 120f * (1f - k * k);
                if (t > 0.35f && t < 0.65f) y = 8f * Mathf.Sin(Mathf.PI * (t - 0.35f) / 0.3f);
                card.crown.anchoredPosition = rest + new Vector2(0f, y);
                card.crown.localRotation = Quaternion.Euler(0f, 0f, 2f * Mathf.Sin(Now * 2.4f));
            }
            else
            {
                float k = t / 0.5f;
                if (k >= 1f)
                {
                    card.crown.gameObject.SetActive(false);
                    return;
                }
                card.crown.anchoredPosition = rest + new Vector2(80f * k, 120f * k - 500f * k * k);
                card.crown.localRotation = Quaternion.Euler(0f, 0f, -200f * k);
            }
        }

        void ShowItem(int i, ItemData item)
        {
            if (!ItemView(i, out _, out var icon, out var empty, out _)) return;
            var sprite = item ? ItemModelIcons.Get(item) : null;
            if (icon)
            {
                icon.sprite = sprite;
                icon.enabled = sprite;
                icon.color = Color.white;
                icon.preserveAspect = true;
            }
            if (empty) empty.SetActive(!sprite);
        }

        // ---------------- Render en vivo ----------------

        void SetPortrait(int i, Texture texture)
        {
            var card = Get(i);
            if (card == null) return;
            bool has = texture != null;
            if (card.portrait)
            {
                if (card.portrait.texture != texture) card.portrait.texture = texture;
                card.portrait.enabled = has;
            }
            if (card.portraitPlaceholder && card.portraitPlaceholder.activeSelf == has) card.portraitPlaceholder.SetActive(!has);
        }

        void TickPortrait(int i, float dt)
        {
            var slot = slots[i];
            if (slot == null) return;
            var player = i < shownCount ? slot.standing?.Controller : null;
            var crane = slot.crane;
            if (!player)
            {
                if (crane.camera) ReleaseCrane(i);
                SetPortrait(i, null);
                return;
            }
            // P1 y P2: si el HUD de P5Pastel ya los graba, se usa su textura (no se puede grabar a nadie dos veces)
            bool sharedHandles = sharedPortraits && sharedPortraits.isActiveAndEnabled && i < 2;
            if (sharedHandles)
            {
                if (crane.camera) ReleaseCrane(i);
                SetPortrait(i, sharedPortraits.TextureOf(player));
                return;
            }
            if (crane.camera && crane.player != player) ReleaseCrane(i);
            if (!crane.camera) SetupCrane(i, player);
            if (crane.camera && !crane.rig) PlaceCrane(crane, slot.mirrored ? -1f : 1f, dt);
            SetPortrait(i, crane.texture);
        }

        void SetupCrane(int i, PlayerController player)
        {
            var crane = slots[i].crane;
            var animator = player.GetComponentInChildren<Animator>(true);
            var model = animator ? animator.transform : player.transform;
            int layer = firstPortraitLayer + i;
            crane.player = player;

            // Solo las mallas del modelo y sus ojos (ni partículas ni estelas ni colisionadores)
            var bounds = new Bounds(model.position, Vector3.zero);
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer is not (SkinnedMeshRenderer or MeshRenderer or SpriteRenderer)) continue;
                if (renderer.GetComponent<Collider>()) continue;
                crane.moved.Add((renderer.gameObject, renderer.gameObject.layer));
                crane.sourceMask |= 1 << renderer.gameObject.layer;
                renderer.gameObject.layer = layer;
                bounds.Encapsulate(renderer.bounds);
            }
            crane.height = Mathf.Max(.3f, bounds.max.y - player.transform.position.y);
            crane.texture = new RenderTexture(portraitResolution, portraitResolution, 24, RenderTextureFormat.ARGB32)
                { name = $"Retrato marcador P{i + 1}", antiAliasing = 4 };

            // La cámara del prefab del jugador: la de P1 (mira a la derecha) en las fichas de la izquierda y al revés
            crane.rig = player.GetComponentInChildren<HUDPortraitCamera>(true);
            crane.camera = crane.rig ? crane.rig.Use(slots[i].mirrored ? 2 : 1, crane.texture, 1 << layer) : null;
            if (!crane.camera) crane.rig = null;
            if (!crane.camera)
            {
                var go = new GameObject($"Grúa marcador P{i + 1}");
                crane.camera = go.AddComponent<Camera>();
                crane.camera.clearFlags = CameraClearFlags.SolidColor;
                crane.camera.backgroundColor = Color.clear;
                crane.camera.cullingMask = 1 << layer;
                crane.camera.fieldOfView = craneFieldOfView;
                crane.camera.nearClipPlane = .05f;
                crane.camera.farClipPlane = 50f;
                crane.camera.depth = -50f;
                crane.camera.targetTexture = crane.texture;
            }
            var data = crane.camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = false; // sin efectos: el fondo se queda transparente
            data.renderShadows = false;
            data.antialiasing = AntialiasingMode.None;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.requiresDepthOption = CameraOverrideOption.Off;
            crane.placed = false;
            nextCameraSync = 0f;
        }

        void ReleaseCrane(int i)
        {
            var crane = slots[i]?.crane;
            if (crane == null) return;
            foreach (var (go, layer) in crane.moved)
                if (go) go.layer = layer;
            crane.moved.Clear();
            crane.sourceMask = 0;
            if (crane.rig) crane.rig.Stop();
            else if (crane.camera) Destroy(crane.camera.gameObject);
            if (crane.texture)
            {
                crane.texture.Release();
                Destroy(crane.texture);
            }
            crane.rig = null;
            crane.camera = null;
            crane.texture = null;
            crane.player = null;
            SetPortrait(i, null);
        }

        // Grúa automática (jugadores sin HUDPortraitCamera): de frente a tres cuartos, abierta hacia el centro
        void PlaceCrane(Crane crane, float side, float dt)
        {
            var root = crane.player.transform;
            var facing = Vector3.ProjectOnPlane(root.forward, Vector3.up);
            var forward = facing.sqrMagnitude > 1e-4f ? facing.normalized : Vector3.forward;
            var target = root.position + Vector3.up * (crane.height * .45f);
            float distance = crane.height * .5f / Mathf.Tan(craneFieldOfView * .5f * Mathf.Deg2Rad);
            var direction = Quaternion.AngleAxis(side * 25f, Vector3.up) * forward;
            direction = Quaternion.AngleAxis(-2f, Vector3.Cross(direction, Vector3.up)) * direction;
            var position = target + direction * distance;
            var rotation = Quaternion.LookRotation(target - position, Vector3.up);
            var t = crane.camera.transform;
            if (!crane.placed)
            {
                t.SetPositionAndRotation(position, rotation);
                crane.placed = true;
                return;
            }
            float k = 1f - Mathf.Exp(-10f * dt);
            t.SetPositionAndRotation(Vector3.Lerp(t.position, position, k), Quaternion.Slerp(t.rotation, rotation, k));
        }

        // Las cámaras que veían al personaje en su capa original lo siguen viendo en la del retrato
        void SyncOtherCameras()
        {
            nextCameraSync = Now + 1f;
            int source = 0, portraits = 0;
            foreach (var slot in slots)
            {
                if (slot == null || !slot.crane.camera) continue;
                source |= slot.crane.sourceMask;
                portraits |= slot.crane.camera.cullingMask;
            }
            if (source == 0) return;
            foreach (var camera in Camera.allCameras)
            {
                bool own = false;
                foreach (var slot in slots)
                    if (slot != null && slot.crane.camera == camera) own = true;
                if (own) continue;
                if ((camera.cullingMask & source) != 0 && (camera.cullingMask & portraits) != portraits)
                    camera.cullingMask |= portraits;
            }
        }

        // ---------------- «+N», rótulos e icono volando ----------------

        void Pop(int i, string text, Color color, float scale, bool up)
        {
            var card = Get(i);
            if (card == null || !card.popTemplate) return;
            var pop = Instantiate(card.popTemplate, card.popTemplate.transform.parent);
            pop.gameObject.SetActive(true);
            pop.text = text;
            pop.color = color;
            pop.outlineWidth = 0.22f;
            pop.outlineColor = outlineColor;
            Vector2 from = card.popTemplate.rectTransform.anchoredPosition;
            pops.Add((pop, pop.rectTransform, Now, 1.1f, from, from + new Vector2(Random.Range(-10f, 10f), up ? 50f : -60f), scale));
        }

        void Word(int i, string text, Color color)
        {
            var card = Get(i);
            if (card == null || !card.wordTemplate) return;
            var word = Instantiate(card.wordTemplate, card.wordTemplate.transform.parent);
            word.gameObject.SetActive(true);
            word.text = text;
            word.color = color;
            word.outlineWidth = 0.22f;
            word.outlineColor = outlineColor;
            var rect = word.rectTransform;
            rect.localRotation = Quaternion.Euler(0f, 0f, Random.Range(-5f, 5f));
            Vector2 from = card.wordTemplate.rectTransform.anchoredPosition;
            pops.Add((word, rect, Now, 0.9f, from, from + new Vector2(0f, -20f), 0.8f));
        }

        void FlyIcon(int i)
        {
            if (!ItemView(i, out var box, out var icon, out _, out _) || !icon || !icon.enabled) return;
            var copy = Instantiate(icon, box.parent);
            copy.color = Color.white;
            var rect = copy.rectTransform;
            rect.position = icon.rectTransform.position;
            flying.Add((rect, copy, Now, rect.anchoredPosition));
        }

        void TickPops()
        {
            for (int k = pops.Count - 1; k >= 0; k--)
            {
                var (text, rect, start, life, from, to, scale) = pops[k];
                float t = (Now - start) / life;
                if (!text || t >= 1f)
                {
                    if (text) Destroy(text.gameObject);
                    pops.RemoveAt(k);
                    continue;
                }
                float pop = t < 0.2f ? Mathf.Lerp(0.6f, 1.15f, t / 0.2f) : Mathf.Lerp(1.15f, 1f, Mathf.Clamp01((t - 0.2f) / 0.2f));
                rect.localScale = Vector3.one * (pop * scale);
                rect.anchoredPosition = Vector2.Lerp(from, to, 1f - Mathf.Pow(1f - t, 2f));
                var c = text.color;
                c.a = t < 0.6f ? 1f : 1f - (t - 0.6f) / 0.4f;
                text.color = c;
            }
            for (int k = flying.Count - 1; k >= 0; k--)
            {
                var (rect, image, start, from) = flying[k];
                float t = (Now - start) / 0.45f;
                if (!rect || t >= 1f)
                {
                    if (rect) Destroy(rect.gameObject);
                    flying.RemoveAt(k);
                    continue;
                }
                rect.anchoredPosition = from + new Vector2(0f, 90f * t * (2f - t));
                rect.localScale = Vector3.one * Mathf.Lerp(1f, 1.5f, t);
                rect.localRotation = Quaternion.Euler(0f, 0f, 90f * t);
                var c = image.color;
                c.a = 1f - t;
                image.color = c;
            }
        }

        // ---------------- Vista previa ----------------

        void TickPreview(int count)
        {
            if (Now < nextPreviewEvent) return;
            nextPreviewEvent = Now + Random.Range(0.6f, 1.4f);
            int i = Random.Range(0, count);
            var slot = slots[i];
            switch (Random.Range(0, 6))
            {
                case 0:
                case 1:
                    int gain = Random.Range(5, 70);
                    slot.banked += gain;
                    SetScore(i, slot.banked, true);
                    Pop(i, "+" + gain, gainColor, gain >= bigSale ? 1f : 0.8f, true);
                    Hop(slot, gain >= bigSale ? 1.3f : 1f);
                    if (gain >= bigSale) Word(i, "¡VENTA!", gainColor);
                    break;
                case 2:
                    int j = (i + 1) % Mathf.Max(1, count);
                    int stolen = Mathf.Min(slots[j].banked, Random.Range(5, 25));
                    if (j == i || stolen <= 0) goto case 0;
                    slots[j].banked -= stolen;
                    SetScore(j, slots[j].banked, true);
                    Pop(j, "-" + stolen, lossColor, 0.85f, false);
                    slots[j].shake = Now;
                    slot.banked += stolen;
                    SetScore(i, slot.banked, true);
                    Pop(i, "+" + stolen, stealColor, 0.85f, true);
                    Hop(slot, 1f);
                    Word(i, "¡ROBO!", stealColor);
                    break;
                case 3:
                    slot.itemBounce = Now;
                    slot.rouletteEnd = Now + RouletteTime;
                    slot.item = pool.Count > 0 ? pool[Random.Range(0, pool.Count)] : null;
                    break;
                case 4:
                    Pop(i, "-" + Random.Range(5, 20), dropColor, 0.65f, false);
                    slot.shake = Now;
                    break;
                case 5:
                    int best = 0;
                    for (int k = 1; k < count; k++) if (slots[k].banked > slots[best].banked) best = k;
                    for (int k = 0; k < count; k++) SetLeader(k, k == best);
                    break;
            }
        }
    }
}
