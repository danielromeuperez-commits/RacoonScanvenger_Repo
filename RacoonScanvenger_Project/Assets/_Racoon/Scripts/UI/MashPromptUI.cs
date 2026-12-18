using Racoon.Player;
using Racoon.UI.P5;
using Racoon.VFX;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Aviso de «¡MACHACA!» para levantarse tras pisar un plátano, en el estilo P5 pastel del HUD (P5PastelReactivo):
    /// rótulo de letras recortadas, el glifo del botón de Dash del mando que está usando (PS5, Xbox o teclado), un anillo
    /// que se llena con cada pulsación y un estallido detrás que salta al pulsar.
    ///
    /// Montaje: en la raíz de PF_HUD_AvisoMachacar (un Canvas Screen Space - Camera), que va anidado dentro de cada
    /// prefab de jugador (lo monta Racoon > UI > Montar aviso de machacar). Edita PF_HUD_AvisoMachacar y cambia en los
    /// tres: las piezas se pueden mover, escalar y retocar; la animación es relativa a cómo estén colocadas.
    /// Solo lo ve el jugador local, flotando al lado de su personaje (como el anillo de la bolsa); en pantalla
    /// compartida los avisos se apartan entre ellos. En los demás clientes no se enciende.
    /// Datos: PlayerController.ItemRecoveryStarted / ItemRecoveryMashed / ItemRecoveryFinished e ItemRecoveryNormalized.
    /// </summary>
    // Sin [RequireComponent(typeof(Canvas))]: al cargar un MashPromptUI que no estaba en un Canvas, Unity convertía esa
    // raíz (la del jugador) en RectTransform + Canvas World Space, y el aviso dejaba de verse.
    // Después de que la cámara (Cinemachine) se mueva en el frame, para ir pegado al personaje sin tirones.
    [DefaultExecutionOrder(1000)]
    public class MashPromptUI : MonoBehaviour
    {
        [Tooltip("Vacío = el del jugador en el que está anidado.")]
        [SerializeField] PlayerController controller;
        [SerializeField] InputGlyphSet glyphs;
        [Tooltip("Acción que hay que machacar (nombre en PlayerInput.inputactions).")]
        [SerializeField] string action = "Dash";

        [Header("Piezas")]
        [Tooltip("Todo el aviso: se coloca en Screen Position y se enciende / apaga.")]
        public RectTransform content;
        public CanvasGroup group;
        [Tooltip("Su alto manda; el ancho se ajusta al glifo (las teclas anchas, como ESPACIO, se alargan).")]
        public Image glyph;
        [Tooltip("Filled Radial 360: fillAmount = progreso.")]
        public Image ringFill;
        public Image burst;
        public P5Text labelText;

        [Header("Textos")]
        [SerializeField] string label = "¡MACHACA!";
        [SerializeField] string doneLabel = "¡ARRIBA!";

        [Header("Colores")]
        [Tooltip("Relleno del anillo: al empezar y lleno.")]
        [SerializeField] Color fillStart = new(1f, 0.78f, 0.2f);
        [SerializeField] Color fillFull = new(1f, 0.482f, 0.525f);
        [Tooltip("Lleno pero aún aturdido (parpadea con el de lleno): en cuanto acabe el aturdimiento se levanta.")]
        [SerializeField] Color fillReady = new(0.294f, 0.263f, 0.4f);
        [Tooltip("Tinte del estallido al pulsar.")]
        [SerializeField] Color burstFlash = new(1f, 0.678f, 0.439f);

        [Header("Animación")]
        [Tooltip("Aplastamiento del glifo al pulsar.")]
        [SerializeField] float pressSquash = 0.2f;
        [Tooltip("Pulsaciones por segundo del glifo cuando lleva un rato sin pulsar (recuerda que hay que machacar). 0 = no.")]
        [SerializeField] float idleHintRate = 3.5f;
        [Tooltip("Grados por segundo que gira el estallido.")]
        [SerializeField] float burstSpin = 25f;
        [Tooltip("Crecimiento del estallido al pulsar.")]
        [SerializeField] float burstKick = 0.22f;
        [Tooltip("Temblor del rótulo al pulsar (px).")]
        [SerializeField] float labelShake = 8f;

        [Header("Posición (flota junto al personaje, como el anillo de la bolsa)")]
        [Tooltip("Altura de la cabeza sobre los pies (m). Fija, para que no se mueva con la animación.")]
        [SerializeField] float headHeight = 0.55f;
        [Tooltip("Desplazamiento en pantalla desde la cabeza (px a 2560×1440): a su izquierda, donde va el glifo de " +
                 "robar (la bolsa va a la derecha).")]
        [SerializeField] Vector2 screenOffset = new(-170f, 10f);
        [Tooltip("Tamaño del aviso flotando (el prefab está hecho a tamaño grande, de cuando iba fijo abajo).")]
        [SerializeField, Range(0.1f, 1f)] float followScale = 0.42f;
        [Tooltip("Margen con los bordes de la pantalla (px).")]
        [SerializeField] float screenMargin = 90f;
        [Tooltip("Pantalla compartida: rapidez con la que se aparta de otro aviso que pisa.")]
        [SerializeField, Min(1f)] float separationSharpness = 14f;

        // Avisos encendidos ahora mismo: en pantalla compartida se apartan entre ellos para no solaparse.
        static readonly System.Collections.Generic.List<MashPromptUI> shown = new();
        Vector2 sharedDesired;      // dónde querría ir (sin apartarse), en unidades del canvas
        Vector2 sharedCurrent;      // cuánto se está apartando ahora
        bool sharedPlaced;

        Canvas canvas;
        RectTransform canvasRect, glyphRect, burstRect, labelRect;
        PlayerInputHandler input;

        // Cómo está colocado en el prefab: la animación va encima.
        Vector3 contentScale, glyphScale, burstScale, labelScale;
        Vector2 glyphPosition, labelPosition;
        Quaternion burstRotation, labelRotation;
        float glyphHeight;
        Color burstColor;

        float showTime = -1f, hideTime = -1f, lastMash = -10f, punch, shownFill;
        bool visible;

        void Awake()
        {
            canvas = GetComponent<Canvas>();
            if (canvas == null || !(transform is RectTransform))
            {
                Debug.LogError("MashPromptUI va en la raíz de PF_HUD_AvisoMachacar (un Canvas Screen Space - Camera).", this);
                enabled = false;
                return;
            }
            canvasRect = (RectTransform)transform;
            if (controller == null) controller = GetComponentInParent<PlayerController>();
            // Directo (no controller.InputHandler): el Awake del PlayerController puede no haber pasado aún.
            if (controller != null) input = controller.GetComponent<PlayerInputHandler>();
            // Fuera del jugador (si no, el canvas hereda su giro y tiembla); se destruye con él.
            if (controller != null) CanvasLayering.DetachFrom(transform, controller.gameObject);

            if (glyph != null)
            {
                glyphRect = glyph.rectTransform;
                glyphScale = glyphRect.localScale;
                glyphPosition = glyphRect.anchoredPosition;
                glyphHeight = glyphRect.sizeDelta.y;
            }
            if (burst != null)
            {
                burstRect = burst.rectTransform;
                burstScale = burstRect.localScale;
                burstRotation = burstRect.localRotation;
                burstColor = burst.color;
            }
            if (labelText != null)
            {
                labelRect = (RectTransform)labelText.transform;
                labelScale = labelRect.localScale;
                labelPosition = labelRect.anchoredPosition;
                labelRotation = labelRect.localRotation;
            }
            if (content != null)
            {
                contentScale = content.localScale;
                // En el prefab está encendido para poder editarlo; en partida, apagado hasta que haga falta.
                content.gameObject.SetActive(false);
            }
        }

        void OnEnable()
        {
            if (controller == null) return;
            // Solo se lanzan en el dueño: en los demás clientes el aviso no se enciende nunca.
            controller.ItemRecoveryStarted += OnStarted;
            controller.ItemRecoveryMashed += OnMashed;
            controller.ItemRecoveryFinished += OnFinished;
            if (input != null) input.ActiveKindChanged += OnKindChanged;
            Localization.Loc.Changed += OnLanguageChanged;
        }

        // Hay glifos con texto (ESPACIO / SPACE).
        void OnLanguageChanged()
        {
            if (visible) OnKindChanged(input != null ? input.ActiveKind : InputDeviceKind.KeyboardMouse);
        }

        void OnDisable()
        {
            Localization.Loc.Changed -= OnLanguageChanged;
            if (controller != null)
            {
                controller.ItemRecoveryStarted -= OnStarted;
                controller.ItemRecoveryMashed -= OnMashed;
                controller.ItemRecoveryFinished -= OnFinished;
                if (input != null) input.ActiveKindChanged -= OnKindChanged;
            }
            if (content != null) content.gameObject.SetActive(false);
            visible = false;
            shown.Remove(this);
        }

        // ---------------- Eventos ----------------

        void OnStarted()
        {
            if (content == null) return;
            if (labelText != null)
            {
                // Las fichas «del color del jugador» usan el de su P1 / P2 en el HUD de la partida.
                labelText.player = 0;
                if (PlayerHudColor.TryGet(controller, out Color color)) labelText.colorJugador = color;
                labelText.Rebuild();
            }

            // Delante del HUD (el tiempo, los retratos...), lo hayan montado con el orden que sea.
            if (canvas.worldCamera == null) canvas.worldCamera = Camera.main;
            CanvasLayering.BringToFront(canvas);

            content.gameObject.SetActive(true);
            visible = true;
            sharedPlaced = false;
            if (!shown.Contains(this)) shown.Add(this);
            showTime = Time.time;
            hideTime = -1f;
            shownFill = 0f;
            punch = 0f;
            if (labelText != null) labelText.SetText(Localization.Loc.T("hud.mash"));
            OnKindChanged(input != null ? input.ActiveKind : InputDeviceKind.KeyboardMouse);
        }

        void OnMashed(float progress)
        {
            lastMash = Time.time;
            punch = 1f;
        }

        void OnFinished()
        {
            if (!visible) return;
            hideTime = Time.time;
            punch = 1f;
            if (labelText != null) labelText.SetText(Localization.Loc.T("hud.mashdone"));
        }

        void OnKindChanged(InputDeviceKind kind)
        {
            if (glyph == null || glyphs == null) return;
            Sprite sprite = glyphs.Get(action, kind);
            glyph.sprite = sprite;
            glyph.enabled = sprite != null;
            if (sprite == null) return;
            // Mismo alto que en el prefab; el ancho, el del glifo.
            float aspect = sprite.rect.width / sprite.rect.height;
            glyphRect.sizeDelta = new Vector2(glyphHeight * aspect, glyphHeight);
        }

        // ---------------- Animación ----------------

        void LateUpdate()
        {
            if (controller == null)
            {
                Destroy(gameObject);
                return;
            }
            if (!visible || content == null) return;
            float time = Time.time;
            float dt = Time.deltaTime;

            // Entrada con rebote y salida (al levantarse) creciendo y desvaneciéndose.
            float appear = FlatFx.OutBack(FlatFx.Phase(time, showTime, showTime + 0.3f), 2.2f);
            float leave = hideTime >= 0f ? FlatFx.Phase(time, hideTime, hideTime + 0.35f) : 0f;
            if (leave >= 1f)
            {
                visible = false;
                shown.Remove(this);
                content.gameObject.SetActive(false);
                return;
            }
            if (group != null) group.alpha = 1f - FlatFx.InCubic(leave);
            content.localScale = contentScale * (appear * (1f + 0.25f * FlatFx.OutCubic(leave)) *
                                                 followScale);

            Place();

            punch = Mathf.MoveTowards(punch, 0f, dt / 0.18f);
            float kick = FlatFx.OutCubic(punch);

            // Glifo: aplastado al pulsar; si lleva un rato sin pulsar, se «pulsa solo» para recordar que hay que machacar.
            if (glyphRect != null)
            {
                bool idle = idleHintRate > 0f && time - lastMash > 0.35f && hideTime < 0f;
                float hint = idle ? Mathf.Max(0f, Mathf.Sin(time * Mathf.PI * 2f * idleHintRate)) : 0f;
                float squash = Mathf.Max(kick, hint * 0.6f);
                glyphRect.localScale = Vector3.Scale(glyphScale,
                    new Vector3(1f + pressSquash * 0.9f * squash, 1f - pressSquash * 1.1f * squash, 1f) * (1f + 0.12f * kick));
                glyphRect.anchoredPosition = glyphPosition + new Vector2(0f, -10f * squash);
            }

            // Anillo: sigue al progreso (que baja solo si deja de machacar) y pasa del color inicial al de lleno.
            if (ringFill != null)
            {
                float progress = hideTime >= 0f ? 1f : controller.ItemRecoveryNormalized;
                shownFill = Mathf.Lerp(shownFill, progress, 1f - Mathf.Exp(-18f * dt));
                ringFill.fillAmount = shownFill;
                Color fill = Color.Lerp(fillStart, fillFull, shownFill);
                if (progress >= 1f && hideTime < 0f && Mathf.Repeat(time * 6f, 1f) < 0.5f) fill = fillReady;
                ringFill.color = fill;
            }

            // Estallido: gira despacio, salta y se tiñe al pulsar.
            if (burstRect != null)
            {
                burstRect.localRotation = burstRotation * Quaternion.Euler(0f, 0f, time * burstSpin + 18f * kick);
                burstRect.localScale = burstScale * (1f + burstKick * kick + 0.03f * Mathf.Sin(time * 5f));
                burst.color = Color.Lerp(burstColor, burstFlash, kick);
            }

            // Rótulo: tiembla al pulsar.
            if (labelRect != null)
            {
                labelRect.anchoredPosition = labelPosition +
                    new Vector2(Random.Range(-1f, 1f) * labelShake * kick, 10f * kick);
                labelRect.localRotation = labelRotation * Quaternion.Euler(0f, 0f, Random.Range(-1f, 1f) * 4f * kick);
                labelRect.localScale = labelScale;
            }
        }

        static bool SharedScreen => Racoon.Network.GameSession.SharedScreen;

        void Place()
        {
            // Pegado a su personaje, como el anillo de la bolsa (sin retraso: el sitio del personaje en pantalla tal
            // cual). En pantalla compartida, además, se aparta de los demás avisos si se pisan (eso sí, suavizado).
            if (!UpdateDesired(out Vector2 half)) return;
            Vector2 push = Vector2.zero;
            if (SharedScreen) push = SeparationFrom(half);
            if (!sharedPlaced)
            {
                sharedCurrent = push;
                sharedPlaced = true;
            }
            sharedCurrent = Vector2.Lerp(sharedCurrent, push, 1f - Mathf.Exp(-separationSharpness * Time.unscaledDeltaTime));

            Vector2 mySize = HalfSize();
            Vector2 target = sharedDesired + sharedCurrent;
            float limitX = Mathf.Max(0f, half.x - Mathf.Max(screenMargin, mySize.x));
            float limitY = Mathf.Max(0f, half.y - Mathf.Max(screenMargin, mySize.y));
            content.anchoredPosition = new Vector2(Mathf.Clamp(target.x, -limitX, limitX), Mathf.Clamp(target.y, -limitY, limitY));
        }

        // Cuánto apartarse de los otros avisos encendidos (de los otros se usa su sitio de este frame o del anterior:
        // con el suavizado no se nota).
        Vector2 SeparationFrom(Vector2 half)
        {
            Vector2 target = Vector2.zero;
            Vector2 mySize = HalfSize();
            foreach (MashPromptUI other in shown)
            {
                if (other == this || other == null || !other.visible || !other.sharedPlaced) continue;
                Vector2 otherSize = other.HalfSize();
                Vector2 delta = sharedDesired - other.sharedDesired;
                float overlapX = mySize.x + otherSize.x - Mathf.Abs(delta.x);
                float overlapY = mySize.y + otherSize.y - Mathf.Abs(delta.y);
                if (overlapX <= 0f || overlapY <= 0f) continue;
                // Cada uno se aparta la mitad por el eje que menos se pisan, hacia su lado (los dos lo calculan
                // igual: no tiemblan). Si están justo uno encima del otro, desempata el id.
                float tie = GetInstanceID() < other.GetInstanceID() ? -1f : 1f;
                if (overlapY < overlapX * 0.6f)
                    target.y += (Mathf.Abs(delta.y) > 0.5f ? Mathf.Sign(delta.y) : tie) * overlapY * 0.5f;
                else
                    target.x += (Mathf.Abs(delta.x) > 0.5f ? Mathf.Sign(delta.x) : tie) * overlapX * 0.5f;
            }
            return target;
        }

        /// <summary>
        /// Cuánto tiene que moverse otro aviso (centro y medio tamaño en píxeles respecto al centro de la cámara
        /// <paramref name="cam"/>) para no pisar ningún «¡MACHACA!» encendido en esa cámara. Este manda: no se aparta.
        /// Lo usa el aviso de saquear (LootPromptUI) en multijugador local.
        /// </summary>
        public static Vector2 AvoidanceInPixels(Camera cam, Vector2 center, Vector2 half, float gap)
        {
            Vector2 push = Vector2.zero;
            foreach (MashPromptUI other in shown)
            {
                if (other == null || !other.visible || !other.sharedPlaced || other.content == null) continue;
                Camera otherCam = other.canvas.worldCamera != null ? other.canvas.worldCamera : Camera.main;
                if (otherCam != cam) continue;
                float scale = Mathf.Max(other.canvas.scaleFactor, 0.0001f);
                Vector2 otherCenter = other.content.anchoredPosition * scale;
                Vector2 otherHalf = other.HalfSize() * scale + new Vector2(gap, gap);
                Vector2 delta = center + push - otherCenter;
                float overlapX = half.x + otherHalf.x - Mathf.Abs(delta.x);
                float overlapY = half.y + otherHalf.y - Mathf.Abs(delta.y);
                if (overlapX <= 0f || overlapY <= 0f) continue;
                // Por el eje que menos se pisan, hacia su lado (justo encima: hacia arriba / a la izquierda).
                if (overlapY < overlapX)
                    push.y += (Mathf.Abs(delta.y) > 0.5f ? Mathf.Sign(delta.y) : 1f) * overlapY;
                else
                    push.x += (Mathf.Abs(delta.x) > 0.5f ? Mathf.Sign(delta.x) : -1f) * overlapX;
            }
            return push;
        }

        // Medio tamaño del aviso en unidades del canvas (con la escala de flotar junto al personaje).
        Vector2 HalfSize() =>
            Vector2.Scale(content.rect.size, new Vector2(Mathf.Abs(contentScale.x), Mathf.Abs(contentScale.y))) *
            (0.5f * followScale);

        // Dónde iría (al lado de la cabeza de su personaje, en unidades del canvas con el centro de la cámara = 0).
        // Directo de píxeles, sin pasar por el transform del canvas, que puede ir un frame por detrás de la cámara.
        bool UpdateDesired(out Vector2 half)
        {
            half = Vector2.zero;
            Camera cam = canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
            if (cam == null) return false;
            if (canvas.worldCamera == null) canvas.worldCamera = cam;
            float scale = Mathf.Max(canvas.scaleFactor, 0.0001f);
            Rect pixels = cam.pixelRect;
            half = pixels.size * 0.5f / scale;
            Vector3 screen = cam.WorldToScreenPoint(controller.transform.position + Vector3.up * headHeight);
            if (screen.z < 0f) return false;
            sharedDesired = (new Vector2(screen.x, screen.y) - pixels.center) / scale + screenOffset;
            return true;
        }
    }
}
