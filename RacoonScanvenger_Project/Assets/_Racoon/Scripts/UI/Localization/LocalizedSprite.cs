using UnityEngine;
using UnityEngine.UI;

namespace Racoon.UI.Localization
{
    /// <summary>
    /// Pone en el Image del mismo objeto el sprite del idioma actual y lo cambia al cambiar de idioma.
    /// Para imágenes con texto dibujado (p. ej. el glifo de la barra espaciadora: ESPACIO / SPACE).
    /// </summary>
    [RequireComponent(typeof(Image))]
    public class LocalizedSprite : MonoBehaviour
    {
        [SerializeField] Sprite english;
        [SerializeField] Sprite spanish;

        void OnEnable()
        {
            Loc.Changed += Apply;
            Apply();
        }

        void OnDisable() => Loc.Changed -= Apply;

        public void Apply()
        {
            Sprite sprite = Loc.Language == GameLanguage.Spanish ? spanish : english;
            if (sprite == null) sprite = english != null ? english : spanish;
            if (sprite != null) GetComponent<Image>().sprite = sprite;
        }
    }
}
