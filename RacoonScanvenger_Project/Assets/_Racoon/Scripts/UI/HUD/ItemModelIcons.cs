using System.Collections.Generic;
using Racoon.Items;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Racoon.UI.HUD
{
    /// <summary>
    /// Iconos del HUD sacados del MODELO 3D de cada objeto (ItemData.heldVisualPrefab, el mismo que se ve en la mano),
    /// en vez del sprite. La primera vez que se pide un objeto se le hace una «foto» de tres cuartos con fondo
    /// transparente y se guarda; si no tiene modelo, se usa su sprite (ItemData.icon) como antes.
    /// </summary>
    public static class ItemModelIcons
    {
        const int Layer = 29;          // capa sin uso: solo la ve la cámara de la foto
        const int Size = 256;
        const int Outline = 9;                                   // grosor del contorno (px del icono)
        static readonly Color32 Ink = new(75, 67, 102, 255);    // tinta del HUD (#4b4366)
        static readonly Vector3 StudioPosition = new(0f, -900f, 0f);
        static readonly Dictionary<ItemData, Sprite> cache = new();
        static readonly Dictionary<ItemData, int> failures = new();
        static readonly Dictionary<ItemData, float> retryAt = new();   // fotos fallidas: no repetir cada frame

        /// <summary>Icono del objeto (del modelo si lo tiene; si no, su sprite). Null si no tiene ninguno.</summary>
        public static Sprite Get(ItemData item)
        {
            if (item == null) return null;
            if (cache.TryGetValue(item, out Sprite sprite) && sprite != null) return sprite;
            if (retryAt.TryGetValue(item, out float retry) && Time.unscaledTime < retry) return item.icon;
            sprite = item.heldVisualPrefab != null ? Render(item.heldVisualPrefab, item.name) : null;
            if (sprite == null)
            {
                // Foto fallida (salió casi negra o vacía): se usa el sprite y se vuelve a intentar más tarde, sin
                // guardar la mala en caché (antes se quedaba como silueta negra toda la partida).
                failures.TryGetValue(item, out int failed);
                failures[item] = ++failed;
                // Tres intentos; si sigue saliendo mal, se queda con su sprite
                if (item.heldVisualPrefab != null && failed < 3) retryAt[item] = Time.unscaledTime + 1f;
                else { cache[item] = item.icon; retryAt[item] = float.MaxValue; }
                return item.icon;
            }
            cache[item] = sprite;
            return sprite;
        }

        public static bool Has(ItemData item) => item != null && (item.icon != null || item.heldVisualPrefab != null);

        static Sprite Render(GameObject prefab, string name)
        {
            GameObject model = BuildModel(prefab);
            if (model == null) return null;

            var bounds = new Bounds(model.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in model.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (!any)
            {
                Object.DestroyImmediate(model);
                return null;
            }

            var camGo = new GameObject("Foto icono");
            var lightGo = new GameObject("Luz icono");
            var texture = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32);
            texture.antiAliasing = 4;
            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.clear;
                cam.cullingMask = 1 << Layer;
                cam.orthographic = true;
                cam.targetTexture = texture;
                var data = cam.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = false;
                data.renderShadows = false;
                data.antialiasing = AntialiasingMode.None;

                // Tres cuartos, un poco desde arriba: se lee la forma del objeto.
                Quaternion view = Quaternion.Euler(22f, -35f, 0f);
                float radius = bounds.extents.magnitude;
                cam.transform.rotation = view;
                cam.transform.position = bounds.center - view * Vector3.forward * (radius * 4f);
                cam.orthographicSize = radius * 1.2f;   // sitio para el contorno
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = radius * 8f;

                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.25f;
                light.cullingMask = 1 << Layer;
                light.renderingLayerMask = ~0;   // los shaders «Luces URP por capa» filtran por rendering layer
                light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(40f, -60f, 0f);

                RenderIsolated(cam, light);

                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = texture;
                var pixels = new Texture2D(Size, Size, TextureFormat.RGBA32, true) { name = "Icono " + name };
                pixels.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                RenderTexture.active = previous;
                if (LooksFailed(pixels))
                {
                    Object.Destroy(pixels);
                    return null;
                }


                LiftDarkIcon(pixels);   // antes del contorno: la tinta no cuenta como objeto
                AddOutline(pixels);
                pixels.Apply(true, false);
                return Sprite.Create(pixels, new Rect(0, 0, Size, Size), new Vector2(0.5f, 0.5f), 100f);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(texture);
                // Inmediato: si no, la cámara de la partida llegaría a ver el modelo en este frame.
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(lightGo);
                Object.DestroyImmediate(model);
            }
        }

        // La foto no puede depender de la luz de la escena. Antes, URP usaba como luz principal el sol de la escena (no la
        // del estudio): según el nivel, el momento o hacia dónde mirase el sol, el modelo salía en sombra (FlatKit lo
        // pinta con el color de sombra) y el icono quedaba casi negro, como una silueta, y así se quedaba en caché.
        // Durante el Render (síncrono) la luz del estudio es el sol, las demás luces no ven la capa del estudio y la
        // luz ambiente es plana y clara; después se restaura todo.
        static void RenderIsolated(Camera cam, Light studioLight)
        {
            Light previousSun = RenderSettings.sun;
            AmbientMode previousMode = RenderSettings.ambientMode;
            Color previousAmbient = RenderSettings.ambientLight;
            float previousIntensity = RenderSettings.ambientIntensity;
            SphericalHarmonicsL2 previousProbe = RenderSettings.ambientProbe;
            var touched = new List<(Light light, int mask)>();
            try
            {
                foreach (Light other in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                {
                    if (other == studioLight || (other.cullingMask & (1 << Layer)) == 0) continue;
                    touched.Add((other, other.cullingMask));
                    other.cullingMask &= ~(1 << Layer);
                }
                RenderSettings.sun = studioLight;
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.62f, 0.6f, 0.66f);
                RenderSettings.ambientIntensity = 1f;
                // URP lee la luz ambiente del probe (SH), no de ambientLight: se pone plano también ahí.
                var flat = new SphericalHarmonicsL2();
                flat.AddAmbientLight(RenderSettings.ambientLight);
                RenderSettings.ambientProbe = flat;
                cam.Render();
            }
            finally
            {
                foreach ((Light other, int mask) in touched)
                    if (other != null) other.cullingMask = mask;
                RenderSettings.sun = previousSun;
                RenderSettings.ambientMode = previousMode;
                RenderSettings.ambientLight = previousAmbient;
                RenderSettings.ambientIntensity = previousIntensity;
                RenderSettings.ambientProbe = previousProbe;
            }
        }

        // Contorno de tinta alrededor de la silueta, como el resto del HUD: así se ve sobre cualquier color de caja
        // (p. ej. un objeto verde sobre la caja verde del jugador).
        static void AddOutline(Texture2D texture)
        {
            Color32[] src = texture.GetPixels32();
            var dst = (Color32[])src.Clone();
            int r2 = Outline * Outline;
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                if (src[i].a >= 200) continue;
                // Opacidad del contorno según lo cerca que quede la silueta (borde suave).
                float best = 0f;
                for (int dy = -Outline; dy <= Outline && best < 1f; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= Size) continue;
                    for (int dx = -Outline; dx <= Outline; dx++)
                    {
                        int xx = x + dx, d2 = dx * dx + dy * dy;
                        if (xx < 0 || xx >= Size || d2 > r2) continue;
                        if (src[yy * Size + xx].a < 128) continue;
                        float edge = Mathf.Clamp01(Outline + 0.5f - Mathf.Sqrt(d2));
                        if (edge > best) best = edge;
                    }
                }
                if (best <= 0f) continue;
                // El objeto (con su borde antialias) va encima de la tinta.
                Color ink = Ink;
                ink.a = best;
                Color over = src[i];
                float a = over.a + ink.a * (1f - over.a);
                Color rgb = a > 0f ? (over * over.a + ink * ink.a * (1f - over.a)) / a : ink;
                rgb.a = a;
                dst[i] = rgb;
            }
            texture.SetPixels32(dst);
        }

        static bool IsEffectRenderer(Renderer renderer)
        {
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null || material.shader == null) continue;
                string shader = material.shader.name;
                if (shader.Contains("VFX") || shader.Contains("Particles") || shader.Contains("Smoke") ||
                    shader.Contains("Skybox") || shader.Contains("UI"))
                    return true;
            }
            return false;
        }

        // Foto sin objeto o prácticamente negra (la luz del estudio no le llegó): no vale como icono.
        static bool LooksFailed(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            float sum = 0f;
            int count = 0;
            foreach (Color32 p in pixels)
            {
                if (p.a < 128) continue;
                sum += (0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b) / 255f;
                count++;
            }
            return count < 40 || sum / count < 0.06f;
        }



        // Objetos de color muy oscuro (el placeholder del Antifas es casi negro): en el HUD se leían como una silueta.
        // Se aclaran los píxeles del objeto, conservando el tono, hasta un brillo medio mínimo. Solo en el icono.
        const float MinIconLuminance = 0.32f;

        static void LiftDarkIcon(Texture2D texture)
        {
            Color32[] pixels = texture.GetPixels32();
            float sum = 0f;
            int count = 0;
            foreach (Color32 p in pixels)
            {
                if (p.a < 128) continue;
                sum += (0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b) / 255f;
                count++;
            }
            if (count == 0) return;
            float average = sum / count;
            if (average >= MinIconLuminance) return;
            // Mezcla hacia un tono claro en vez de solo multiplicar: el negro puro también se aclara.
            float lift = Mathf.Clamp01((MinIconLuminance - average) / Mathf.Max(0.01f, 1f - average));
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 p = pixels[i];
                if (p.a == 0) continue;
                Color c = p;
                Color lighter = Color.Lerp(c, new Color(0.75f, 0.72f, 0.82f), lift);
                // Conserva el tono: se multiplica también un poco el color original.
                Color boosted = c * (1f + 3f * lift);
                Color result = Color.Lerp(lighter, boosted, 0.5f);
                result.a = c.a;
                pixels[i] = result;
            }
            texture.SetPixels32(pixels);
        }

        // Solo la malla: sin scripts, red, física ni efectos (se limpia antes de activarlo).
        static GameObject BuildModel(GameObject prefab)
        {
            var holder = new GameObject("holder icono");
            holder.SetActive(false);
            GameObject copy = Object.Instantiate(prefab, holder.transform, false);
            // Al revés: primero los que dependen de otros (los NetworkBehaviour antes que su NetworkObject).
            MonoBehaviour[] behaviours = copy.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i] != null) Object.DestroyImmediate(behaviours[i]);
            foreach (Collider col in copy.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(col);
            foreach (Rigidbody body in copy.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(body);
            foreach (Renderer renderer in copy.GetComponentsInChildren<Renderer>(true))
            {
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                if (renderer is not MeshRenderer && renderer is not SkinnedMeshRenderer) renderer.enabled = false;
                // Las piezas de efectos que llevan algunos prefabs (sombra plana oscura, anillo de armado, humo...) no
                // son el objeto: salían en la foto como una mancha oscura que tapaba el objeto y lo encogía.
                else if (IsEffectRenderer(renderer)) renderer.enabled = false;
            }
            foreach (Transform t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;
            copy.transform.SetParent(null, false);
            copy.transform.SetPositionAndRotation(StudioPosition, Quaternion.identity);
            Object.DestroyImmediate(holder);
            copy.SetActive(true);
            return copy;
        }
    }
}
