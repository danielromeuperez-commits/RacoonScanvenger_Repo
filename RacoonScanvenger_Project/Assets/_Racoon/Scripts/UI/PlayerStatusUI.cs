using Racoon.Feedback;
using Racoon.Player;
using Racoon.UI.P5;
using Racoon.VFX;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Anillo de la bolsa a la derecha de la cabeza del jugador local (en pantalla, mire hacia donde mire), como la
    /// rueda de estamina de Breath of the Wild, en el estilo P5 pastel: amarillo dorado, se llena con los puntos sin
    /// vender hasta BagCapacity (100) y tiene una marca en FullWeightPoints (80), donde el peso llega a su máximo.
    /// Llena, late y dice «¡LLENA!»; si intenta saquear así, tiembla. Se ve mientras lleva algo en la bolsa.
    /// Dentro del anillo, los puntos que ganará al vender (PlayerLoot.PendingPoints): cuenta hasta el valor nuevo,
    /// cada botín nuevo da un golpe de escala con destello y giro; al perder botín tiembla en rojo; llena, late en rojo.
    /// También crea el anillo de estamina del suelo (StaminaFloorRing) bajo el jugador.
    ///
    /// Montaje: en la raíz de PF_HUD_EstadoJugador (un Canvas Screen Space - Camera), anidado dentro de cada prefab de
    /// jugador. Edita PF_HUD_EstadoJugador y cambia en los tres; la animación es relativa a cómo estén colocadas las
    /// piezas. Solo lo ve el dueño del jugador. Se coloca después de que la cámara (Cinemachine) se haya movido en el
    /// frame, así va pegado al jugador sin retraso ni tirones.
    /// Datos: PlayerLoot (PendingPoints, BagCapacity, FullWeightPoints, BagFullRejected).
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class PlayerStatusUI : MonoBehaviour
    {
        static readonly int CompactId = Animator.StringToHash("Compact");

        [Tooltip("Vacío = el del jugador en el que está anidado.")]
        [SerializeField] PlayerController controller;

        [Header("Bolsa")]
        public RectTransform bagGroup;
        public CanvasGroup bagCanvasGroup;
        [Tooltip("Filled Radial 360: fillAmount = puntos sin vender / capacidad.")]
        public Image bagFill;
        [Tooltip("Gira alrededor del centro del anillo hasta el punto de peso máximo (su hijo es la marca en el borde).")]
        public RectTransform weightMark;
        public Image weightMarkImage;
        public P5Text bagLabel;
        [Tooltip("Puntos que ganará al vender, en el centro del anillo.")]
        public TMP_Text bagCount;

        [Header("Contador de puntos")]
        [SerializeField] Color countColor = Color.white;
        [SerializeField] Color countFlashColor = new(1f, 0.86f, 0.3f);
        [SerializeField] Color countLostColor = new(1f, 0.35f, 0.4f);
        [SerializeField] Color countOutlineColor = new(0.294f, 0.263f, 0.4f);
        [Range(0f, 1f)] [SerializeField] float countOutline = 0.28f;
        [Tooltip("Segundos entre cada paso de la cuenta.")]
        [SerializeField] float countStepTime = 0.035f;
        [Tooltip("Pasos que tarda la cuenta en llegar al valor nuevo (sube de varios en varios si el salto es grande).")]
        [SerializeField] int countSteps = 8;

        [Header("Estamina en el suelo")]
        [Tooltip("PF_VFX_StaminaRing: se crea al empezar y sigue al jugador local.")]
        [SerializeField] StaminaFloorRing staminaRingPrefab;

        [Header("Indicador «YOU» (encima del jugador local)")]
        [Tooltip("Ficha + flecha (arte de Photoshop, balanceo en su Animator). Se coloca encima de la cabeza.")]
        public RectTransform youGroup;
        [Tooltip("Partes «_Tinte» que se tiñen del color del jugador.")]
        public Image[] youTinted = new Image[0];
        [Tooltip("Rótulo «YOU» (letras recortadas en el color del jugador).")]
        public P5Text youLabel;
        [Tooltip("Altura sobre los pies (m) de la punta de la flecha.")]
        [SerializeField] float youHeight = 1.05f;
        [Tooltip("Animator del indicador: con Compact se va el rótulo y queda solo la flecha, más pequeña.")]
        public Animator youAnimator;
        [Tooltip("Segundos con el rótulo «YOU» antes de quedarse solo con la flecha.")]
        [SerializeField] float youLabelTime = 5f;

        [Header("Textos")]
        [SerializeField] string bagFullText = "¡LLENA!";

        [Header("Colores")]
        [Tooltip("Relleno de la bolsa (amarillo dorado).")]
        [SerializeField] Color bagColor = new(1f, 0.78f, 0.2f);
        [Tooltip("Relleno con la bolsa llena (parpadea con el normal).")]
        [SerializeField] Color bagFullColor = new(1f, 0.93f, 0.62f);
        [Tooltip("Marca de peso máximo: sin llegar y ya pasada.")]
        [SerializeField] Color markColor = new(0.294f, 0.263f, 0.4f);
        [SerializeField] Color markReachedColor = new(1f, 0.482f, 0.525f);

        [Header("Animación")]
        [SerializeField] float fillSmoothing = 14f;

        [Header("Posición")]
        [Tooltip("Altura de la cabeza sobre los pies (m). Fija, para que no se mueva con la animación. El jugador mide 0,7.")]
        [SerializeField] float headHeight = 0.55f;
        [Tooltip("Desplazamiento en pantalla de la bolsa desde la cabeza (px a 2560×1440): a su derecha.")]
        [SerializeField] Vector2 bagOffset = new(80f, 0f);
        [Tooltip("Margen con los bordes de la pantalla (px).")]
        [SerializeField] float screenMargin = 90f;

        [Header("Sonido (pendiente: arrastra los clips cuando los haya)")]
        [Tooltip("SFX al intentar saquear con la bolsa llena: «bzzt» corto.")]
        [SerializeField] SfxCue refusedSfx = new();

        Canvas canvas;
        RectTransform canvasRect, bagLabelRect;
        PlayerLoot loot;

        // Cómo está colocado en el prefab: la animación va encima.
        Vector3 bagScale, bagLabelScale, countScale = Vector3.one;

        // Contador de objetos
        int countShown, countWanted, countFrom;
        float countNextStep, countBump = -10f, countLost = -10f, countTilt;

        float bagShown, bagAlpha, bagShake = -10f, nextColorTry, youShownSince = -1f;
        bool layered, colored;
        Color appliedColor;

        void Awake()
        {
            canvas = GetComponent<Canvas>();
            if (canvas == null || !(transform is RectTransform))
            {
                Debug.LogError("PlayerStatusUI va en la raíz de PF_HUD_EstadoJugador (un Canvas Screen Space - Camera).", this);
                enabled = false;
                return;
            }
            canvasRect = (RectTransform)transform;
            if (controller == null) controller = GetComponentInParent<PlayerController>();
            if (controller != null) loot = controller.GetComponent<PlayerLoot>();
            // Fuera del jugador: colgado de él, el canvas heredaba su giro y su movimiento hasta que Unity lo volvía a
            // pegar a la cámara, y el anillo saltaba de lado a lado y parpadeaba al moverse. Se destruye con él.
            if (controller != null) CanvasLayering.DetachFrom(transform, controller.gameObject);

            if (bagGroup != null) bagScale = bagGroup.localScale;
            if (bagLabel != null)
            {
                bagLabelRect = (RectTransform)bagLabel.transform;
                bagLabelScale = bagLabelRect.localScale;
                bagLabel.SetText(Localization.Loc.T("hud.bagfull"));
            }
            if (bagCount != null)
            {
                countScale = bagCount.rectTransform.localScale;
                bagCount.outlineWidth = countOutline;
                bagCount.outlineColor = countOutlineColor;
                bagCount.text = "0";
            }
            if (staminaRingPrefab != null && controller != null)
                Instantiate(staminaRingPrefab).Bind(controller);
            // En el prefab está encendido para poder editarlo; en partida, apagado hasta que haga falta.
            SetVisible(0f);
        }

        void OnEnable()
        {
            if (loot != null) loot.BagFullRejected += OnBagFullRejected;
        }

        void OnDisable()
        {
            if (loot != null) loot.BagFullRejected -= OnBagFullRejected;
        }

        // Solo en el dueño.
        void OnBagFullRejected()
        {
            bagShake = Time.time;
            refusedSfx.Play(controller.transform.position);
        }

        // ---------------- Animación ----------------

        void LateUpdate()
        {
            // El jugador ya no existe (desconexión, fin de partida): fuera con él.
            if (controller == null)
            {
                Destroy(gameObject);
                return;
            }
            if (loot == null || bagGroup == null || !controller.IsLocalHuman)
            {
                SetVisible(0f);
                SetYouVisible(false);
                return;
            }

            float time = Time.time;
            float dt = Time.deltaTime;
            if (!layered && canvas.worldCamera != null)
            {
                // Delante del HUD, lo hayan montado con el orden que sea.
                CanvasLayering.BringToFront(canvas);
                layered = true;
            }
            // Las fichas «del color del jugador» del rótulo: el de su P1 / P2 en el HUD de la partida (hasta que el HUD
            // le dé puesto, se reintenta).
            // Se repregunta siempre: el HUD puede cambiar el color después (colores de personaje, orden en local)
            if (time >= nextColorTry)
            {
                nextColorTry = time + 0.5f;
                if (PlayerHudColor.TryGet(controller, out Color color) && (!colored || color != appliedColor)) ApplyLabelColor(color);
            }

            UpdateBag(time, dt);
            Follow();
            SetYouVisible(true);
            if (youShownSince < 0f) youShownSince = time;
            if (youAnimator != null) youAnimator.SetBool(CompactId, time - youShownSince >= youLabelTime);
            FollowYou();
        }

        void ApplyLabelColor(Color color)
        {
            colored = true;
            appliedColor = color;
            foreach (Image image in youTinted)
                if (image != null) image.color = color;
            if (youLabel != null)
            {
                youLabel.colorJugador = color;
                youLabel.Rebuild();
            }
            if (bagLabel == null) return;
            bagLabel.colorJugador = color;
            bagLabel.Rebuild();
        }

        void UpdateBag(float time, float dt)
        {
            float fill = loot.BagFillNormalized;
            bool full = loot.IsBagFull;
            bagShown = Mathf.Lerp(bagShown, fill, 1f - Mathf.Exp(-fillSmoothing * dt));

            // Se ve mientras lleva algo (y mientras el anillo se vacía al vender).
            bool show = loot.PendingPoints > 0 || bagShown > 0.01f;
            bagAlpha = Mathf.MoveTowards(bagAlpha, show ? 1f : 0f, dt / 0.2f);
            SetVisible(bagAlpha);
            if (bagAlpha <= 0f) return;

            float shake = 1f - FlatFx.Phase(time, bagShake, bagShake + 0.35f);
            float pulse = full ? 0.05f * Mathf.Sin(time * Mathf.PI * 2f * 2.5f) : 0f;
            bagGroup.localScale = bagScale * (FlatFx.OutBack(bagAlpha, 2f) * (1f + pulse + 0.12f * shake));
            bagGroup.localRotation = Quaternion.Euler(0f, 0f, Mathf.Sin(time * 60f) * 8f * shake);

            if (bagFill != null)
            {
                bagFill.fillAmount = bagShown;
                bagFill.color = full && Mathf.Repeat(time * 3f, 1f) < 0.5f ? bagFullColor : bagColor;
            }

            // Marca del peso máximo: donde está FullWeightPoints en el anillo; pasada, cambia de color.
            float weightAt = Mathf.Clamp01((float)loot.FullWeightPoints / loot.BagCapacity);
            if (weightMark != null) weightMark.localRotation = Quaternion.Euler(0f, 0f, -360f * weightAt);
            if (weightMarkImage != null) weightMarkImage.color = bagShown >= weightAt ? markReachedColor : markColor;

            UpdateCount(time, full);

            if (bagLabel != null)
            {
                bool label = full || shake > 0f;
                if (bagLabel.gameObject.activeSelf != label) bagLabel.gameObject.SetActive(label);
                if (label) bagLabelRect.localScale = bagLabelScale * (1f + 0.25f * shake);
            }
        }

        // El número cuenta hasta los puntos que ganará al vender; cada botín nuevo, un golpe
        void UpdateCount(float time, bool full)
        {
            if (bagCount == null) return;
            int wanted = Mathf.Max(0, loot.PendingPoints);
            if (wanted != countWanted)
            {
                if (wanted > countWanted)
                {
                    countBump = time;
                    countTilt = Random.Range(8f, 16f) * (Random.value < 0.5f ? -1f : 1f);
                }
                else if (wanted > 0) countLost = time;
                countFrom = countShown;
                countWanted = wanted;
            }
            if (countWanted == 0 && countShown != 0)
            {
                // Vendido o bolsa vacía: a cero sin cuenta atrás (el anillo ya se está yendo)
                countShown = 0;
                bagCount.text = "0";
            }
            if (countShown != countWanted && time >= countNextStep)
            {
                int step = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(countWanted - countFrom) / (float)Mathf.Max(1, countSteps)));
                countShown = countWanted > countShown ? Mathf.Min(countWanted, countShown + step) : Mathf.Max(countWanted, countShown - step);
                countNextStep = time + countStepTime;
                bagCount.text = countShown.ToString();
            }

            var rect = bagCount.rectTransform;
            float bump = Mathf.Clamp01((time - countBump) / 0.4f);
            float lost = 1f - Mathf.Clamp01((time - countLost) / 0.45f);
            // Golpe: ×1,7 al instante y vuelve con rebote elástico; en reposo respira
            float scale = bump < 1f ? 1f + 0.7f * Mathf.Exp(-7f * bump) * Mathf.Cos(bump * 14f) : 1f + 0.04f * Mathf.Sin(time * 3f);
            if (full) scale *= 1f + 0.08f * (0.5f + 0.5f * Mathf.Sin(time * Mathf.PI * 2f * 2.5f));
            rect.localScale = countScale * scale;
            float degrees = bump < 1f ? countTilt * Mathf.Exp(-6f * bump) * Mathf.Cos(bump * 18f) : 0f;
            degrees += 14f * lost * Mathf.Sin(lost * 40f);
            rect.localRotation = Quaternion.Euler(0f, 0f, degrees);
            rect.anchoredPosition = new Vector2(7f * lost * Mathf.Sin(lost * 55f), 0f);

            Color color = countColor;
            if (full) color = Color.Lerp(countColor, countLostColor, 0.5f + 0.5f * Mathf.Sin(time * Mathf.PI * 2f * 2.5f));
            if (bump < 1f) color = Color.Lerp(countFlashColor, color, bump);
            if (lost > 0f) color = Color.Lerp(color, countLostColor, lost);
            bagCount.color = color;
        }

        void Follow()
        {
            Camera cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
            if (cam == null) return;
            if (canvas.worldCamera == null) canvas.worldCamera = cam;
            Vector3 screen = cam.WorldToScreenPoint(controller.transform.position + Vector3.up * headHeight);
            if (screen.z < 0f) return;
            // Directo de píxeles a unidades del canvas (centro de la cámara = 0), sin pasar por el transform del
            // canvas, que puede ir un frame por detrás de la cámara.
            float scale = Mathf.Max(canvas.scaleFactor, 0.0001f);
            Rect pixels = cam.pixelRect;
            Vector2 local = (new Vector2(screen.x, screen.y) - pixels.center) / scale;
            Vector2 half = pixels.size * 0.5f / scale;
            Vector2 target = local + bagOffset;
            bagGroup.anchoredPosition = new Vector2(
                Mathf.Clamp(target.x, -half.x + screenMargin, half.x - screenMargin),
                Mathf.Clamp(target.y, -half.y + screenMargin, half.y - screenMargin));
        }

        void SetYouVisible(bool on)
        {
            if (youGroup != null && youGroup.gameObject.activeSelf != on) youGroup.gameObject.SetActive(on);
        }

        // La punta de la flecha, encima de la cabeza (la animación del Animator va en los hijos).
        void FollowYou()
        {
            if (youGroup == null) return;
            Camera cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
            if (cam == null) return;
            Vector3 screen = cam.WorldToScreenPoint(controller.transform.position + Vector3.up * youHeight);
            if (screen.z < 0f) return;
            float scale = Mathf.Max(canvas.scaleFactor, 0.0001f);
            Rect pixels = cam.pixelRect;
            Vector2 local = (new Vector2(screen.x, screen.y) - pixels.center) / scale;
            Vector2 half = pixels.size * 0.5f / scale;
            youGroup.anchoredPosition = new Vector2(
                Mathf.Clamp(local.x, -half.x + screenMargin, half.x - screenMargin),
                Mathf.Clamp(local.y, -half.y + screenMargin, half.y - screenMargin));
        }

        void SetVisible(float alpha)
        {
            if (bagGroup == null) return;
            bool on = alpha > 0f;
            if (bagGroup.gameObject.activeSelf != on) bagGroup.gameObject.SetActive(on);
            if (bagCanvasGroup != null) bagCanvasGroup.alpha = alpha;
        }
    }
}
