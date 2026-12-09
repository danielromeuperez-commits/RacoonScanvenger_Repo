using TMPro;
using UnityEngine;

namespace Racoon.VFX
{
    /// <summary>
    /// Texto flotante en el mundo («+12», «2/3»...): aparece con un pequeño rebote, sube y se desvanece. Mira siempre
    /// a la cámara. Se crea con <see cref="Spawn"/> y se destruye solo; usa el tiempo sin escalar para que el hitstop
    /// no lo congele.
    /// </summary>
    public class WorldPopupText : MonoBehaviour
    {
        TextMeshPro text;
        Color baseColor;
        float duration;
        float age;
        float rise;
        float baseScale;
        Vector3 startPosition;
        Transform follow;
        Vector3 followOffset;

        /// <summary>
        /// Crea un texto en <paramref name="position"/>. Con <paramref name="follow"/> el texto sigue a ese transform
        /// (manteniendo la separación inicial) mientras sube.
        /// </summary>
        public static WorldPopupText Spawn(Vector3 position, string message, Color color, float size = 1f,
            float duration = 0.9f, float rise = 1.1f, Transform follow = null)
        {
            var go = new GameObject("WorldPopupText");
            go.transform.position = position;
            var popup = go.AddComponent<WorldPopupText>();
            popup.Init(message, color, size, duration, rise, follow);
            return popup;
        }

        void Init(string message, Color color, float size, float life, float riseDistance, Transform target)
        {
            text = gameObject.AddComponent<TextMeshPro>();
            text.text = message;
            text.fontSize = 6f;
            text.fontStyle = FontStyles.Bold;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.color = color;
            text.outlineWidth = 0.25f;
            text.outlineColor = new Color32(0, 0, 0, 220);
            text.sortingOrder = 50;
            text.rectTransform.sizeDelta = new Vector2(6f, 2f);

            baseColor = color;
            duration = Mathf.Max(0.1f, life);
            rise = riseDistance;
            baseScale = 0.25f * Mathf.Max(0.1f, size);
            startPosition = transform.position;
            follow = target;
            if (follow != null) followOffset = startPosition - follow.position;
            transform.localScale = Vector3.zero;
            FaceCamera();
        }

        void LateUpdate()
        {
            age += Time.unscaledDeltaTime;
            float u = Mathf.Clamp01(age / duration);
            if (u >= 1f)
            {
                Destroy(gameObject);
                return;
            }

            // Rebote de entrada (0 → 1.25 → 1) en el primer 20 % y luego se encoge un poco al desvanecerse.
            float pop = u < 0.2f ? Mathf.Sin(u / 0.2f * Mathf.PI * 0.5f) * 1.25f : Mathf.Lerp(1.25f, 1f, Mathf.Clamp01((u - 0.2f) / 0.15f));
            if (u > 0.75f) pop *= Mathf.Lerp(1f, 0.8f, (u - 0.75f) / 0.25f);
            transform.localScale = Vector3.one * (baseScale * pop);

            Vector3 origin = follow != null ? follow.position + followOffset : startPosition;
            float eased = 1f - (1f - u) * (1f - u);
            transform.position = origin + Vector3.up * (rise * eased);

            Color c = baseColor;
            c.a = baseColor.a * (u > 0.6f ? 1f - (u - 0.6f) / 0.4f : 1f);
            text.color = c;

            FaceCamera();
        }

        void FaceCamera()
        {
            Camera cam = Camera.main;
            if (cam == null && Camera.allCamerasCount > 0) cam = Camera.allCameras[0];
            if (cam != null) transform.rotation = Quaternion.LookRotation(cam.transform.forward, cam.transform.up);
        }
    }
}
