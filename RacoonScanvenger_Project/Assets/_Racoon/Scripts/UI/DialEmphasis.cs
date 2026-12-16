using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Hace que un dial (anillo Filled Radial 360) se lea mejor sin hacerlo más grande ni salirse de la paleta:
    ///  - Pista teñida de lila (en vez de crema): el relleno dorado destaca sobre ella.
    ///  - Punta clara en el borde que avanza (los últimos grados del relleno en crema), para ver que se mueve.
    ///  - Mientras avanza, late; cuanto más lleno, más rápido.
    ///  - Al completarse: destello que sale del anillo y se desvanece.
    /// No cambia el progreso: lo pone el script del aviso (SellPromptUI, MashPromptUI, LootPromptUI, PlayerStatusUI);
    /// este va después en el frame y solo retoca cómo se ve. Va en la raíz del prefab del aviso.
    /// </summary>
    [DefaultExecutionOrder(1100)]
    public class DialEmphasis : MonoBehaviour
    {
        [Tooltip("Relleno del dial (Filled Radial 360).")]
        [SerializeField] Image fill;
        [Tooltip("Fondo / pista del dial.")]
        [SerializeField] Image track;

        [Header("Colores (paleta del HUD)")]
        [Tooltip("Tinte de la pista: lila de la paleta, para que el relleno contraste.")]
        [SerializeField] Color trackTint = new(0.86f, 0.83f, 0.93f);
        [Tooltip("Color de la punta del relleno (crema de la paleta).")]
        [SerializeField] Color tipColor = new(1f, 0.973f, 0.925f);
        [Tooltip("Si está marcado, el relleno pasa de startColor a endColor según avanza (si no, el color lo pone el aviso).")]
        [SerializeField] bool driveFillColor = true;
        [SerializeField] Color startColor = new(1f, 0.78f, 0.2f);
        [SerializeField] Color endColor = new(1f, 0.482f, 0.525f);

        [Header("Animación")]
        [Tooltip("Tamaño de la punta (fracción de vuelta).")]
        [SerializeField, Range(0f, 0.1f)] float tipSize = 0.035f;
        [Tooltip("Latido mientras avanza (fracción de escala).")]
        [SerializeField, Range(0f, 0.15f)] float beat = 0.06f;
        [SerializeField] float flashTime = 0.35f;
        [SerializeField, Range(1f, 2f)] float flashScale = 1.35f;

        Image tip, flash;
        RectTransform fillRect, trackRect;
        Vector3 fillScale, trackScale;
        float source, lastWritten = -1f, previous, lastRise = -10f, flashStart = -10f;

        void Awake()
        {
            if (fill == null) { enabled = false; return; }
            fillRect = fill.rectTransform;
            fillScale = fillRect.localScale;
            if (track != null)
            {
                trackRect = track.rectTransform;
                trackScale = trackRect.localScale;
                track.color = trackTint;
            }
            // Punta: copia del relleno justo debajo; el relleno se queda un poco corto y asoma la punta
            tip = Copy(fill, "Punta", fill.transform.GetSiblingIndex());
            // Destello: copia de la pista (o del relleno) que crece y se desvanece al completar
            flash = Copy(track != null ? track : fill, "Destello", fill.transform.GetSiblingIndex() + 2);
            flash.type = Image.Type.Simple;
            flash.enabled = false;
        }

        static Image Copy(Image source, string name, int sibling)
        {
            var go = new GameObject(source.name + " " + name, typeof(RectTransform)) { layer = source.gameObject.layer };
            var rect = (RectTransform)go.transform;
            rect.SetParent(source.transform.parent, false);
            var from = source.rectTransform;
            rect.anchorMin = from.anchorMin;
            rect.anchorMax = from.anchorMax;
            rect.pivot = from.pivot;
            rect.anchoredPosition = from.anchoredPosition;
            rect.sizeDelta = from.sizeDelta;
            rect.localScale = from.localScale;
            rect.SetSiblingIndex(Mathf.Min(sibling, rect.parent.childCount - 1));
            var image = go.AddComponent<Image>();
            image.sprite = source.sprite;
            image.type = source.type;
            image.fillMethod = source.fillMethod;
            image.fillOrigin = source.fillOrigin;
            image.fillClockwise = source.fillClockwise;
            image.preserveAspect = source.preserveAspect;
            image.raycastTarget = false;
            return image;
        }

        void LateUpdate()
        {
            // Lo que ha puesto el aviso este frame (si no lo ha tocado, sigue valiendo el último)
            if (!Mathf.Approximately(fill.fillAmount, lastWritten)) source = fill.fillAmount;
            float time = Time.unscaledTime;
            float value = Mathf.Clamp01(source);

            if (value > previous + 0.0005f) lastRise = time;
            if (value >= 0.999f && previous < 0.999f) flashStart = time;
            previous = value;

            if (driveFillColor) fill.color = Color.Lerp(startColor, endColor, value * value);

            // Punta clara en el borde que avanza
            bool rising = time - lastRise < 0.25f && value > 0.001f && value < 0.999f;
            float shownTip = rising ? tipSize : 0f;
            lastWritten = Mathf.Max(0f, value - shownTip);
            fill.fillAmount = lastWritten;
            tip.enabled = value > 0.001f && fill.isActiveAndEnabled;
            tip.fillAmount = value;
            tip.color = rising ? tipColor : fill.color;
            tip.rectTransform.localScale = fillRect.localScale;

            // Latido mientras avanza (más rápido cuanto más lleno)
            float pulse = 1f;
            if (rising) pulse += beat * (0.5f + 0.5f * Mathf.Sin(time * Mathf.Lerp(8f, 20f, value)));
            float f = (time - flashStart) / flashTime;
            if (f < 1f) pulse += beat * 1.5f * Mathf.Sin(f * Mathf.PI);
            fillRect.localScale = fillScale * pulse;
            tip.rectTransform.localScale = fillScale * pulse;
            if (trackRect != null) trackRect.localScale = trackScale * pulse;

            // Destello al completarse
            flash.enabled = f < 1f && fill.isActiveAndEnabled;
            if (flash.enabled)
            {
                Color c = tipColor;
                c.a = 0.85f * (1f - f);
                flash.color = c;
                flash.rectTransform.localScale = (trackRect != null ? trackScale : fillScale) * Mathf.Lerp(1f, flashScale, 1f - (1f - f) * (1f - f));
            }
        }
    }
}
