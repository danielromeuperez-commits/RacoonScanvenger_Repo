using System;
using System.Collections.Generic;
using Racoon.Gameplay;
using Racoon.Items;
using Racoon.Player;
using Racoon.UI.P5;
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
    ///  - Objetos: solo los de los jugadores de este ordenador (uno: abajo a la derecha; varios: bajo sus fichas). Dos
    ///    cajas como en P5Pastel: principal (la grande, el equipado) y reserva; siempre con su color.
    ///  - Tamaño: con menos jugadores, fichas y reloj más grandes (cardScaleByPlayers / timerScaleByPlayers).
    ///  - Reloj en el centro de arriba (MatchTimer): m:ss, barra, losa roja y latido en los últimos segundos.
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
            [Tooltip("Chapa «Pn» (P5Text con su ficha detrás), del color del jugador.")]
            public P5Text label;
            [Tooltip("Cabecera «PUNTOS» (P5Text), del color del jugador.")]
            public P5Text header;
            [Header("Puntos (rodillos de P5Pastel)")]
            public RectTransform scorePanel;
            public RectTransform[] reels = new RectTransform[4];
            [Tooltip("Tiras 0-9,0-9,0,1: para ver el dígito d, anchoredPosition.y = reelOffset + d * reelPitch.")]
            public RectTransform[] reelStrips = new RectTransform[4];
            [Header("Avisos y objeto")]
            [Tooltip("Plantilla de «+N» / «-N»: P5Text con pastilla detrás + CanvasGroup (desactivada).")]
            public P5Text popTemplate;
            [Tooltip("Plantilla del rótulo («¡VENTA!», «¡ROBO!»): P5Text con insignia + CanvasGroup (desactivada).")]
            public P5Text wordTemplate;
            [Tooltip("Cajas de objetos bajo la ficha (solo con varios jugadores en este ordenador).")]
            public ItemSlots items = new();
            public RectTransform crown;
        }

        /// <summary>Las dos cajas de objetos, como en P5Pastel: la principal (el que lleva equipado, más grande) y la reserva.</summary>
        [Serializable]
        public class ItemSlots
        {
            public RectTransform group;
            public RectTransform mainBox;
            public Image mainIcon;
            public GameObject mainEmpty;
            public RectTransform reserveBox;
            public Image reserveIcon;
            public GameObject reserveEmpty;
        }

        [SerializeField] Card[] cards = new Card[4];

        [Header("Objetos del jugador local (uno solo en este ordenador): abajo a la derecha")]
        [SerializeField] ItemSlots localItems = new();
        [Tooltip("Piezas de las cajas locales que se tiñen del color de ese jugador.")]
        [SerializeField] Image[] localTinted = new Image[0];

        [Header("Reloj (centro arriba)")]
        [SerializeField] RectTransform timerRoot;
        [Tooltip("Late en los últimos segundos.")]
        [SerializeField] RectTransform timerDigits;
        [SerializeField] TMP_Text timerText;
        [Tooltip("Filled Horizontal: tiempo restante / duración.")]
        [SerializeField] Image timerBar;
        [Tooltip("Losa roja de los últimos segundos.")]
        [SerializeField] GameObject timerUrgent;
        [SerializeField] float urgentSeconds = 30f;
        [SerializeField] Color timerColor = new(0.294f, 0.263f, 0.4f);
        [SerializeField] Color timerUrgentColor = Color.white;

        [Header("Colocación (px a 2560×1440)")]
        [SerializeField] float cardWidth = 360f;
        [Tooltip("Escala de las fichas según cuántos juegan (x = 1, y = 2, z = 3, w = 4): con menos gente, más grandes.")]
        [SerializeField] Vector4 cardScaleByPlayers = new(1.45f, 1.45f, 1.15f, 1f);
        [Tooltip("Escala del reloj según cuántos juegan (x = 1 ... w = 4).")]
        [SerializeField] Vector4 timerScaleByPlayers = new(1.2f, 1.2f, 1.05f, 0.95f);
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
            public ItemData main, reserve;
            public bool rouletteMain;
            public float mainBounce = -10f, reserveBounce = -10f;
            public Vector2 crownRest;
            public readonly Vector2[] reelRest = new Vector2[4];
            public readonly float[] reelPos = new float[4], reelFrom = new float[4], reelTo = new float[4];
            public readonly float[] reelStart = { -99f, -99f, -99f, -99f };
            public readonly int[] reelDigit = new int[4];
            public readonly List<(RectTransform rect, Vector2 rest)> children = new();
            public readonly Crane crane = new();
        }

        readonly Slot[] slots = new Slot[4];
        readonly List<(CanvasGroup group, RectTransform rect, float start, float life, Vector2 from, Vector2 to, float scale)> pops = new();
        readonly Color[] shownColors = new Color[4];
        Canvas canvas;
        bool matchVisible = true;
        float nextTimerSearch;
        readonly List<(RectTransform rect, Image image, float start, Vector2 from)> flying = new();
        readonly List<ItemData> pool = new();
        MatchStandings standings;
        HUDPlayerColors colors;
        HUDLivePortraits sharedPortraits;
        int shownCount = -1, localOwner = -1;
        bool itemsUnderCards;
        MatchTimer matchTimer;
        Vector3 timerScale = Vector3.one;
        Vector2 mainRest, reserveRest, localMainRest, localReserveRest;
        int shownSeconds = -1;
        float nextSearch, nextPreviewEvent, nextCameraSync, cardScale = 1f;

        void Awake()
        {
            canvas = GetComponent<Canvas>();
            if (localItems.mainBox) localMainRest = localItems.mainBox.anchoredPosition;
            if (localItems.reserveBox) localReserveRest = localItems.reserveBox.anchoredPosition;
            if (timerRoot) timerScale = timerRoot.localScale;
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
                if (i == 0 && card.items.mainBox) mainRest = card.items.mainBox.anchoredPosition;
                if (i == 0 && card.items.reserveBox) reserveRest = card.items.reserveBox.anchoredPosition;
                for (int r = 0; r < 4; r++)
                    if (Reel(card, r)) slot.reelRest[r] = Reel(card, r).anchoredPosition;
                if (card.popTemplate) card.popTemplate.gameObject.SetActive(false);
                if (card.wordTemplate) card.wordTemplate.gameObject.SetActive(false);
                if (card.crown) card.crown.gameObject.SetActive(false);
                SetPortrait(i, null);
                SetScore(i, 0, false);
                ShowItems(i);
            }
        }

        Card Get(int i) => cards != null && i < cards.Length && cards[i] != null && cards[i].root ? cards[i] : null;
        static RectTransform Reel(Card c, int i) => c.reels != null && i < c.reels.Length ? c.reels[i] : null;
        static RectTransform Strip(Card c, int i) => c.reelStrips != null && i < c.reelStrips.Length ? c.reelStrips[i] : null;

        void OnEnable()
        {
            standings = FindFirstObjectByType<MatchStandings>();
            colors = FindFirstObjectByType<HUDPlayerColors>(FindObjectsInactive.Include);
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
            ReadItems(standing.Inventory, out slot.main, out slot.reserve);
            ShowItems(i);
            var card = Get(i);
            if (card != null && card.label) card.label.SetText("P" + (i + 1));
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

        // Como P5Pastel: recoger → ruleta en la caja donde entra; usar → el principal sale volando y la reserva pasa a
        // principal; cambiar → las dos cajas se intercambian con un bote
        void OnInventory(int i)
        {
            var slot = slots[i];
            var inventory = slot.standing?.Inventory;
            int count = inventory ? inventory.Count : 0;
            ReadItems(inventory, out var main, out var reserve);
            if (count > slot.itemCount)
            {
                slot.rouletteMain = !slot.main;
                slot.rouletteEnd = Now + RouletteTime;
                if (slot.rouletteMain) slot.mainBounce = Now;
                else slot.reserveBounce = Now;
            }
            else if (count < slot.itemCount && slot.main)
            {
                FlyIcon(i);
                slot.rouletteEnd = -10f;
                slot.mainBounce = Now;
                if (reserve != slot.reserve) slot.reserveBounce = Now;
            }
            else if (main != slot.main || reserve != slot.reserve)
            {
                slot.mainBounce = Now;
                slot.reserveBounce = Now;
            }
            slot.itemCount = count;
            slot.main = main;
            slot.reserve = reserve;
            ShowItems(i);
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

        // Principal = el equipado; reserva = el otro (igual que el HUD de P5Pastel)
        static void ReadItems(PlayerInventory inventory, out ItemData main, out ItemData reserve)
        {
            main = reserve = null;
            if (!inventory || !inventory.IsSpawned) return;
            if (inventory.HasEquipped)
            {
                main = inventory.EquippedItem;
                for (int k = 0; k < inventory.Count; k++)
                    if (k != inventory.EquippedSlot)
                    {
                        reserve = inventory.GetItemAt(k);
                        break;
                    }
            }
            else
            {
                main = inventory.GetItemAt(0);
                reserve = inventory.GetItemAt(1);
            }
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
                // Sin el HUD de P5 en la escena (lo creaba él), la tabla la pone el marcador
                if (!standings) standings = gameObject.AddComponent<MatchStandings>();
                if (standings)
                {
                    Subscribe(true);
                    Rebind();
                }
            }
            if (Now >= nextSearch - 0.5f)
            {
                if (!colors) colors = FindFirstObjectByType<HUDPlayerColors>(FindObjectsInactive.Include);
                if (!sharedPortraits) sharedPortraits = FindFirstObjectByType<HUDLivePortraits>();
            }

            // Solo durante la partida (o el entrenamiento): nada en los menús de antes
            bool visible = InMatch();
            if (canvas && canvas.enabled != visible) canvas.enabled = visible;
            matchVisible = visible;
            if (!visible) return;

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
            TickTimer(count);
        }

        // Hay partida en marcha: reloj corriendo o acabado (o entrenamiento con jugadores). Sin red: la vista previa.
        bool InMatch()
        {
            if (!matchTimer && Now >= nextTimerSearch)
            {
                nextTimerSearch = Now + 1f;
                matchTimer = FindFirstObjectByType<MatchTimer>();
            }
            bool players = standings && standings.Players.Count > 0;
            if (Racoon.Network.GameSession.IsTraining) return players;
            if (matchTimer && matchTimer.IsSpawned && (matchTimer.IsRunning || matchTimer.IsFinished)) return true;
            // Respaldo (p. ej. multijugador local): ya se juega si algún jugador de este equipo tiene el control
            if (players)
                foreach (PlayerController player in PlayerController.LocalPlayers)
                    if (player && player.IsLocalHuman && player.InputHandler != null && player.InputHandler.IsInputEnabled)
                        return true;
            // Vista previa solo en escenas sin MatchTimer (nunca en los menús de antes de la partida)
            return !matchTimer && previewPlayers > 0 && !players &&
                   !(Unity.Netcode.NetworkManager.Singleton && Unity.Netcode.NetworkManager.Singleton.IsListening);
        }

        void LateUpdate()
        {
            if (!matchVisible)
            {
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i]?.crane.camera) ReleaseCrane(i);
                return;
            }
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < slots.Length; i++) TickPortrait(i, dt);
            if (Now >= nextCameraSync) SyncOtherCameras();
        }

        // Esquinas primero: P1 izquierda, P2 derecha, P3 junto a P1, P4 junto a P2. Las de la derecha, en espejo.
        void Layout(int count)
        {
            shownCount = count;
            // Con menos gente, todo más grande (siempre cabe: con 4 queda el hueco del reloj en el centro)
            int n = Mathf.Clamp(count, 1, 4);
            cardScale = Mathf.Max(0.1f, cardScaleByPlayers[n - 1]);
            if (timerRoot) timerRoot.localScale = timerScale * Mathf.Max(0.1f, timerScaleByPlayers[n - 1]);
            for (int i = 0; i < slots.Length; i++)
            {
                var card = Get(i);
                if (card == null) continue;
                bool on = i < count;
                if (card.root.gameObject.activeSelf != on) card.root.gameObject.SetActive(on);
                if (!on) continue;
                bool right = i % 2 == 1;
                int column = i / 2; // 0 = esquina, 1 = hacia el centro
                float x = edgeMargin + (cardWidth * 0.5f + spacing * column) * cardScale;
                card.root.localScale = new Vector3(cardScale, cardScale, 1f);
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

        // Quién ve sus objetos y dónde: un solo jugador local → cajas abajo a la derecha; varios → bajo sus fichas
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
            var localGroup = localItems.group;
            if (localGroup && localGroup.gameObject.activeSelf != (localOwner >= 0)) localGroup.gameObject.SetActive(localOwner >= 0);
            for (int i = 0; i < slots.Length; i++)
            {
                var card = Get(i);
                if (card == null || !card.items.group) continue;
                bool on = itemsUnderCards && i < count && IsLocal(i, preview);
                if (card.items.group.gameObject.activeSelf != on)
                {
                    card.items.group.gameObject.SetActive(on);
                    changed = true;
                }
            }
            if (!changed) return;
            for (int i = 0; i < slots.Length; i++) ShowItems(i);
        }

        bool IsLocal(int i, bool preview)
        {
            if (preview) return i == 0;
            var controller = slots[i].standing?.Controller;
            return controller && controller.IsLocalHuman;
        }

        // Cajas donde se ven los objetos de este jugador (ninguna si no es de este ordenador)
        bool ItemView(int i, out ItemSlots view, out Vector2 main, out Vector2 reserve)
        {
            view = null; main = reserve = Vector2.zero;
            if (i == localOwner && localItems.group)
            {
                view = localItems; main = localMainRest; reserve = localReserveRest;
                return true;
            }
            var card = Get(i);
            if (!itemsUnderCards || card == null || !card.items.group || !card.items.group.gameObject.activeSelf) return false;
            view = card.items; main = mainRest; reserve = reserveRest;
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
            if (shownColors[i] != color)
            {
                shownColors[i] = color;
                foreach (var text in new[] { card.label, card.header })
                    if (text)
                    {
                        text.colorJugador = color;
                        text.Rebuild();
                    }
            }
            if (i == localOwner)
                foreach (var image in localTinted)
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
            if (!ItemView(i, out var view, out var mainRestPos, out var reserveRestPos))
            {
                if (slot.rouletteEnd > 0f && Now >= slot.rouletteEnd) slot.rouletteEnd = -10f;
                return;
            }
            Bounce(view.mainBox, mainRestPos, slot.mainBounce);
            Bounce(view.reserveBox, reserveRestPos, slot.reserveBounce);

            if (Now < slot.rouletteEnd && pool.Count > 0)
            {
                // Ruleta corta con los iconos de verdad (con su color) en la caja donde entra
                var icon = slot.rouletteMain ? view.mainIcon : view.reserveIcon;
                var empty = slot.rouletteMain ? view.mainEmpty : view.reserveEmpty;
                if (icon)
                {
                    var sprite = ItemModelIcons.Get(pool[Mathf.FloorToInt(Now / 0.06f) % pool.Count]);
                    icon.sprite = sprite;
                    icon.enabled = sprite;
                    icon.color = Color.white;
                }
                if (empty) empty.SetActive(false);
            }
            else if (slot.rouletteEnd > 0f)
            {
                slot.rouletteEnd = -10f;
                if (slot.rouletteMain) slot.mainBounce = Now;
                else slot.reserveBounce = Now;
                ShowItems(i);
            }
        }

        static void Bounce(RectTransform box, Vector2 rest, float start)
        {
            if (!box) return;
            float b = (Now - start) / 0.4f;
            float s = b < 1f ? 1f + 0.15f * Mathf.Exp(-6f * b) * Mathf.Cos(b * 18f) : 1f;
            box.localScale = new Vector3(s, s, 1f);
            box.anchoredPosition = rest + new Vector2(0f, b < 1f ? 6f * Mathf.Sin(b * Mathf.PI) : 0f);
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

        void ShowItems(int i)
        {
            if (!ItemView(i, out var view, out _, out _)) return;
            var slot = slots[i];
            bool rolling = Now < slot.rouletteEnd;
            if (!(rolling && slot.rouletteMain)) ShowSlot(view.mainIcon, view.mainEmpty, slot.main);
            if (!(rolling && !slot.rouletteMain)) ShowSlot(view.reserveIcon, view.reserveEmpty, slot.reserve);
        }

        // Siempre con su color: nunca silueta
        static void ShowSlot(Image icon, GameObject empty, ItemData item)
        {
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

        // ---------------- Reloj ----------------

        void TickTimer(int count)
        {
            if (!timerRoot || !timerText) return;
            if (Racoon.Network.GameSession.IsTraining)
            {
                SetTime("--:--", -2);
                if (timerBar) timerBar.fillAmount = 1f;
                if (timerUrgent && timerUrgent.activeSelf) timerUrgent.SetActive(false);
                return;
            }
            float remaining = matchTimer ? Mathf.Max(0f, matchTimer.TimeRemaining) : 0f;
            float duration = matchTimer ? matchTimer.Duration : 0f;
            bool running = matchTimer && matchTimer.IsRunning, finished = matchTimer && matchTimer.IsFinished;
            int seconds = Mathf.CeilToInt(remaining);
            if (matchTimer) SetTime($"{seconds / 60}:{seconds % 60:00}", seconds);
            if (timerBar) timerBar.fillAmount = duration > 0f ? remaining / duration : 0f;
            bool urgent = (running || finished) && remaining <= urgentSeconds;
            if (timerUrgent && timerUrgent.activeSelf != urgent) timerUrgent.SetActive(urgent);
            timerText.color = urgent ? timerUrgentColor : timerColor;
            float beatScale = urgent && running ? HUDAnim.Beat(Mathf.Repeat(-remaining, 1f)) : 1f;
            if (timerDigits) timerDigits.localScale = new Vector3(beatScale, beatScale, 1f);
        }

        void SetTime(string text, int seconds)
        {
            if (seconds == shownSeconds) return;
            shownSeconds = seconds;
            timerText.text = text;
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

        // «+N» en una pastilla de P5Pastel del color del suceso (nunca texto suelto)
        void Pop(int i, string text, Color color, float scale, bool up)
        {
            var card = Get(i);
            if (card == null || !card.popTemplate) return;
            var group = Spawn(card.popTemplate, text, color, out var rect);
            Vector2 from = card.popTemplate.GetComponent<RectTransform>().anchoredPosition;
            pops.Add((group, rect, Now, 1.1f, from, from + new Vector2(Random.Range(-10f, 10f), up ? 50f : -60f), scale));
        }

        void Word(int i, string text, Color color)
        {
            var card = Get(i);
            if (card == null || !card.wordTemplate) return;
            var group = Spawn(card.wordTemplate, text, color, out var rect);
            rect.localRotation = Quaternion.Euler(0f, 0f, Random.Range(-5f, 5f));
            Vector2 from = card.wordTemplate.GetComponent<RectTransform>().anchoredPosition;
            pops.Add((group, rect, Now, 0.9f, from, from + new Vector2(0f, -20f), 0.8f));
        }

        static CanvasGroup Spawn(P5Text template, string text, Color color, out RectTransform rect)
        {
            var copy = Instantiate(template, template.transform.parent);
            copy.colorJugador = color;
            copy.SetText(text);
            copy.gameObject.SetActive(true);
            copy.Rebuild();
            rect = (RectTransform)copy.transform;
            var group = copy.GetComponent<CanvasGroup>();
            if (!group) group = copy.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = group.interactable = false;
            return group;
        }

        void FlyIcon(int i)
        {
            if (!ItemView(i, out var view, out _, out _)) return;
            var icon = view.mainIcon;
            if (!icon || !icon.enabled || !view.mainBox) return;
            var copy = Instantiate(icon, view.mainBox);
            copy.color = Color.white;
            var rect = copy.rectTransform;
            rect.position = icon.rectTransform.position;
            flying.Add((rect, copy, Now, rect.anchoredPosition));
        }

        void TickPops()
        {
            for (int k = pops.Count - 1; k >= 0; k--)
            {
                var (group, rect, start, life, from, to, scale) = pops[k];
                float t = (Now - start) / life;
                if (!group || t >= 1f)
                {
                    if (group) Destroy(group.gameObject);
                    pops.RemoveAt(k);
                    continue;
                }
                float pop = t < 0.2f ? Mathf.Lerp(0.6f, 1.15f, t / 0.2f) : Mathf.Lerp(1.15f, 1f, Mathf.Clamp01((t - 0.2f) / 0.2f));
                rect.localScale = Vector3.one * (pop * scale);
                rect.anchoredPosition = Vector2.Lerp(from, to, 1f - Mathf.Pow(1f - t, 2f));
                group.alpha = t < 0.6f ? 1f : 1f - (t - 0.6f) / 0.4f;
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
                    var picked = pool.Count > 0 ? pool[Random.Range(0, pool.Count)] : null;
                    slot.rouletteMain = !slot.main;
                    slot.rouletteEnd = Now + RouletteTime;
                    if (slot.rouletteMain) { slot.main = picked; slot.mainBounce = Now; }
                    else if (!slot.reserve) { slot.reserve = picked; slot.reserveBounce = Now; }
                    else
                    {
                        // Llenas: usa el principal (la reserva pasa a principal)
                        slot.rouletteEnd = -10f;
                        FlyIcon(i);
                        slot.main = slot.reserve;
                        slot.reserve = null;
                        slot.mainBounce = slot.reserveBounce = Now;
                        ShowItems(i);
                    }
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
