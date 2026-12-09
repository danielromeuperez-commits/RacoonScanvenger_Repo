using Racoon.Feedback.Vibration;
using Racoon.UI.Localization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI
{
    /// <summary>
    /// Opciones de vibración del mando en los menús de opciones (principal y pausa), sin tocar las escenas: copia el
    /// botón de «modo de pantalla» y crea debajo cuatro botones que cambian el ajuste al pulsarlos:
    ///  - Vibración: 0 % · 50 % · 100 % · 150 % (Haptics.Intensity).
    ///  - Gatillos adaptativos (DualSense): sí / no.
    ///  - Luz del mando (DualSense / DualShock 4): sí / no.
    ///  - Vibración en menús: sí / no.
    /// Al subir la vibración el mando da un toque de prueba para que se note el cambio.
    /// </summary>
    public class HapticsOptionsUI : MonoBehaviour
    {
        static readonly float[] IntensitySteps = { 0f, 0.5f, 1f, 1.5f };

        TMP_Text intensityText, triggersText, lightText, menusText;

        /// <summary>
        /// Crea los botones al lado del botón que contiene <paramref name="anchorText"/> (una sola vez por menú).
        /// </summary>
        public static void Attach(TMP_Text anchorText)
        {
            if (anchorText == null) return;
            Button anchor = anchorText.GetComponentInParent<Button>(true);
            if (anchor == null || anchor.transform.parent == null) return;
            Transform parent = anchor.transform.parent;
            if (parent.GetComponentInChildren<HapticsOptionsUI>(true) != null) return;

            HapticsOptionsUI ui = anchor.gameObject.AddComponent<HapticsOptionsUI>();
            ui.Build(anchor);
        }

        void Build(Button anchor)
        {
            Transform parent = anchor.transform.parent;
            bool layout = parent.GetComponent<LayoutGroup>() != null;
            var anchorRect = (RectTransform)anchor.transform;
            float step = anchorRect.rect.height * 1.15f;
            int index = anchor.transform.GetSiblingIndex();

            intensityText = Clone(anchor, parent, layout, anchorRect, step, 1, ++index, CycleIntensity);
            triggersText = Clone(anchor, parent, layout, anchorRect, step, 2, ++index, () => Haptics.TriggersEnabled = !Haptics.TriggersEnabled);
            lightText = Clone(anchor, parent, layout, anchorRect, step, 3, ++index, () => Haptics.LightEnabled = !Haptics.LightEnabled);
            menusText = Clone(anchor, parent, layout, anchorRect, step, 4, ++index, () => Haptics.MenusEnabled = !Haptics.MenusEnabled);
            Refresh();
        }

        TMP_Text Clone(Button anchor, Transform parent, bool layout, RectTransform anchorRect, float step, int row,
            int siblingIndex, System.Action onClick)
        {
            GameObject copy = Instantiate(anchor.gameObject, parent);
            copy.name = anchor.gameObject.name + "_Haptics" + row;
            // Fuera lo que traiga el original (este componente, textos traducidos fijos...).
            foreach (HapticsOptionsUI extra in copy.GetComponentsInChildren<HapticsOptionsUI>(true)) Destroy(extra);
            foreach (MonoBehaviour behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true))
                if (behaviour != null && behaviour.GetType().Name.Contains("Locali")) Destroy(behaviour);

            copy.transform.SetSiblingIndex(siblingIndex);
            if (!layout)
            {
                var rect = (RectTransform)copy.transform;
                rect.anchoredPosition = anchorRect.anchoredPosition - new Vector2(0f, step * row);
            }

            Button button = copy.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() =>
            {
                onClick();
                Refresh();
            });
            return copy.GetComponentInChildren<TMP_Text>(true);
        }

        void CycleIntensity()
        {
            float current = Haptics.Intensity;
            int next = 0;
            for (int i = 0; i < IntensitySteps.Length; i++)
                if (Mathf.Abs(IntensitySteps[i] - current) < 0.01f) next = (i + 1) % IntensitySteps.Length;
            Haptics.Intensity = IntensitySteps[next];
            // Toque de prueba con la intensidad nueva.
            if (Haptics.Intensity > 0f) Haptics.Play(UnityEngine.InputSystem.Gamepad.current, HapticPresets.CharacterReady, 1f, 0f, false);
        }

        void OnEnable()
        {
            Loc.Changed += Refresh;
            Refresh();
        }

        void OnDisable() => Loc.Changed -= Refresh;

        void Refresh()
        {
            if (intensityText != null)
                intensityText.text = Loc.F("options.haptics.intensity", Mathf.RoundToInt(Haptics.Intensity * 100f) + "%");
            if (triggersText != null) triggersText.text = Loc.F("options.haptics.triggers", OnOff(Haptics.TriggersEnabled));
            if (lightText != null) lightText.text = Loc.F("options.haptics.light", OnOff(Haptics.LightEnabled));
            if (menusText != null) menusText.text = Loc.F("options.haptics.menus", OnOff(Haptics.MenusEnabled));
        }

        static string OnOff(bool on) => Loc.T(on ? "options.on" : "options.off");
    }
}
