using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Racoon.Items
{
    /// <summary>
    /// Manchas de tomate en la pantalla de quien recibe el tomatazo (solo en su máquina). Va en PF_UI_TomatoSplat:
    /// Canvas Screen Space - Camera con un orden POR DEBAJO del HUD (sortingOrder -50; el HUD va de 0 en adelante),
    /// así las manchas tapan el juego pero nunca la GameplayUI ni los marcadores. Por encima de CameraFX (-100).
    ///
    /// Cada tomatazo tapa entre el 35 y el 65 % de la pantalla (<see cref="coverageRange"/>, al azar): elige un objetivo
    /// y va clonando <see cref="template"/> (RawImage desactivada del prefab) a tamaños, giros y posiciones aleatorias,
    /// cada mancha sobre la parte aún limpia, hasta llegar (lo cuenta en una rejilla de la pantalla con la forma media
    /// de la mancha). Aparecen con un «plaf», se quedan un rato resbalando un poco y se desvanecen.
    /// La forma la dibuja el material del template (M_UI_TomatoSplat, Shader Graph SG_UI_TomatoSplat con el ruido de
    /// Unity): sin textura. El color del vértice no tiñe: R y G son la semilla del ruido (cada mancha distinta) y A la
    /// transparencia. Los colores y el tamaño de las gotas se ajustan en el material.
    /// </summary>
    public class TomatoSplatOverlay : MonoBehaviour
    {
        [SerializeField] Canvas canvas;
        [Tooltip("Zona donde pueden caer las manchas (normalmente el propio canvas, a pantalla completa).")]
        [SerializeField] RectTransform area;
        [Tooltip("RawImage desactivada que se clona por cada mancha (con el material M_UI_TomatoSplat).")]
        [SerializeField] RawImage template;

        [Header("Cuánta pantalla y cómo")]
        [Tooltip("Parte de la pantalla que tapa cada tomatazo (mín, máx; se elige al azar entre las dos).")]
        [SerializeField] Vector2 coverageRange = new(0.35f, 0.65f);
        [Tooltip("Tamaño de cada mancha (el cuadrado de la RawImage) respecto al alto de la pantalla (mín, máx).")]
        [SerializeField] Vector2 sizeRange = new(0.45f, 0.95f);
        [Tooltip("Radio medio de la mancha dentro de su cuadrado (0-1, 1 = toca el borde). Con SG_UI_TomatoSplat, ~0,6.")]
        [SerializeField, Range(0.1f, 1f)] float shapeRadius = 0.6f;
        [Tooltip("Máximo de manchas por tomatazo.")]
        [SerializeField, Min(1)] int maxSplats = 14;
        [Tooltip("Margen de los bordes donde no cae el centro de ninguna mancha (0-0,5 de la pantalla).")]
        [SerializeField, Range(0f, 0.45f)] float edgeMargin = 0.04f;

        [Header("Tiempos")]
        [SerializeField, Min(0.01f)] float popTime = 0.12f;
        [Tooltip("Segundos que se quedan enteras antes de empezar a desvanecerse.")]
        [SerializeField, Min(0f)] float holdTime = 2.5f;
        [SerializeField, Min(0.01f)] float fadeTime = 1.2f;
        [Tooltip("Cuánto resbala hacia abajo cada mancha mientras está (fracción del alto de la pantalla).")]
        [SerializeField, Min(0f)] float dripDistance = 0.05f;

        static TomatoSplatOverlay instance;

        /// <summary>Solo en la máquina del que ha recibido el tomatazo. Crea el overlay la primera vez.</summary>
        public static void Show(TomatoSplatOverlay prefab)
        {
            if (instance == null)
            {
                if (prefab == null)
                {
                    Debug.LogWarning("TomatoSplatOverlay: falta el prefab PF_UI_TomatoSplat en el tomate.");
                    return;
                }
                instance = Instantiate(prefab);
                instance.name = prefab.name;
            }

            instance.Splat();
        }

        void Awake()
        {
            if (canvas == null) canvas = GetComponent<Canvas>();
            if (area == null) area = (RectTransform)transform;
            if (template != null) template.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        void LateUpdate()
        {
            // Como CameraFX: pegado al plano cercano para que el escenario no lo tape (el orden lo pone sortingOrder).
            Camera cam = Camera.main;
            if (canvas == null || cam == null || canvas.worldCamera == cam) return;
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = cam;
            canvas.planeDistance = cam.nearClipPlane + 0.05f;
        }

        const int GridX = 64, GridY = 36;

        /// <summary>Parte de la pantalla que ha tapado el último tomatazo según la rejilla (0-1).</summary>
        public static float LastCoverage { get; private set; }

        void Splat()
        {
            if (template == null || area == null) return;

            Rect rect = area.rect;
            float target = Random.Range(coverageRange.x, coverageRange.y);
            bool[] grid = new bool[GridX * GridY];
            int covered = 0, total = grid.Length, placed = 0;
            List<int> free = new(total);

            for (int attempt = 0; attempt < maxSplats * 3 && placed < maxSplats && covered < target * total; attempt++)
            {
                // Centro sobre una celda aún limpia (así cada mancha suma), sin salirse del margen.
                free.Clear();
                for (int i = 0; i < total; i++)
                {
                    if (grid[i]) continue;
                    float u = (i % GridX + 0.5f) / GridX, v = (i / GridX + 0.5f) / GridY;
                    if (u > edgeMargin && u < 1f - edgeMargin && v > edgeMargin && v < 1f - edgeMargin) free.Add(i);
                }
                if (free.Count == 0) break;
                int cell = free[Random.Range(0, free.Count)];
                Vector2 center = new(((cell % GridX) + Random.value) / GridX, ((cell / GridX) + Random.value) / GridY); // 0-1

                // Que no se pase mucho del objetivo: si tapa demasiado, más pequeña.
                float size = Random.Range(sizeRange.x, sizeRange.y);
                int adds = 0;
                for (int shrink = 0; shrink < 5; shrink++)
                {
                    adds = Mark(grid, center, size, rect, false);
                    if (covered + adds <= (target + 0.05f) * total || size <= sizeRange.x * 0.4f) break;
                    size *= 0.75f;
                }
                if (adds <= 0) continue;
                covered += Mark(grid, center, size, rect, true);

                RawImage splat = Instantiate(template, template.transform.parent);
                splat.gameObject.name = "Splat";
                var rt = (RectTransform)splat.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                float pixels = rect.height * size;
                rt.sizeDelta = new Vector2(pixels, pixels);
                rt.anchoredPosition = new Vector2((center.x - 0.5f) * rect.width, (center.y - 0.5f) * rect.height);
                rt.localRotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));
                rt.SetAsLastSibling();

                splat.gameObject.SetActive(true);
                StartCoroutine(Animate(splat, rect.height * dripDistance * Random.Range(0.5f, 1.5f), placed * 0.04f));
                placed++;
            }

            LastCoverage = covered / (float)total;
        }

        // Celdas de la rejilla dentro de la mancha (círculo de radio medio). commit = marcarlas; si no, solo contar las nuevas.
        int Mark(bool[] grid, Vector2 center, float size, Rect rect, bool commit)
        {
            float aspect = rect.width / Mathf.Max(rect.height, 1f);
            float radius = size * 0.5f * shapeRadius; // en altos de pantalla
            int added = 0;
            for (int y = 0; y < GridY; y++)
            {
                float dy = (y + 0.5f) / GridY - center.y;
                if (Mathf.Abs(dy) > radius) continue;
                for (int x = 0; x < GridX; x++)
                {
                    float dx = ((x + 0.5f) / GridX - center.x) * aspect;
                    if (dx * dx + dy * dy > radius * radius) continue;
                    int i = y * GridX + x;
                    if (grid[i]) continue;
                    added++;
                    if (commit) grid[i] = true;
                }
            }
            return added;
        }

        IEnumerator Animate(RawImage splat, float drip, float delay)
        {
            var rt = (RectTransform)splat.transform;
            Vector2 start = rt.anchoredPosition;
            // Semilla del ruido en R y G (el shader no tiñe con el color del vértice).
            float seedR = Random.value, seedG = Random.value;
            splat.color = new Color(seedR, seedG, 1f, 0f);
            rt.localScale = Vector3.zero;

            if (delay > 0f) yield return new WaitForSeconds(delay);

            float total = popTime + holdTime + fadeTime;
            for (float time = 0f; time < total && splat != null; time += Time.deltaTime)
            {
                // «Plaf»: entra grande y se asienta.
                float pop = Mathf.Clamp01(time / popTime);
                float scale = pop < 1f ? Mathf.Lerp(1.35f, 1f, pop * pop) : 1f;
                rt.localScale = Vector3.one * (pop < 1f ? scale * pop + (1f - pop) * 0.6f : 1f);

                float fade = Mathf.Clamp01((time - popTime - holdTime) / fadeTime);
                splat.color = new Color(seedR, seedG, 1f, 1f - fade);

                // Resbala despacio hacia abajo.
                float slide = Mathf.Clamp01((time - popTime) / (holdTime + fadeTime));
                rt.anchoredPosition = start + Vector2.down * (drip * slide * slide);

                yield return null;
            }

            if (splat != null) Destroy(splat.gameObject);
        }
    }
}
