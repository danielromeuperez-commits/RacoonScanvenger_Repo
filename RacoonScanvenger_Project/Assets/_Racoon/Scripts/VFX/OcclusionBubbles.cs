using System.Collections.Generic;
using Racoon.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Racoon.VFX
{
    /// <summary>
    /// «Pompa de visión»: cuando algo tapa a un jugador (al tuyo o al rival), se abre un círculo a su alrededor para
    /// verle. El recorte lo hace el shader (Visuals/Shaders/RaccoonBubble.hlsl, con tramado: sin transparencias ni
    /// ordenar); aquí se le pasan cada frame los jugadores y se preparan los objetos:
    ///  - Solo se tocan los objetos de las capas elegidas en OcclusionBubbleSettings (Settings/Resources).
    ///  - Muebles grandes: se recortan en un círculo en pantalla de borde orgánico (bit de rendering layer 30).
    ///  - Objetos pequeños (productos...): no se recortan a trozos, se desvanecen enteros. El nivel va en los bits
    ///    25-29 de su rendering layer (no rompe el SRP Batcher).
    ///  - La pompa de cada jugador se abre solo cuando algo de esas capas se cruza entre la cámara y él, y se cierra
    ///    suave cuando deja de taparle.
    ///  - Sirve con materiales FlatKit Stylized Surface, URP Lit y URP Unlit; a los Lit / Unlit se les pone su copia
    ///    con pompa (SH_Racoon_LitPompa / SH_Racoon_UnlitPompa, se ven igual). Otros shaders no se recortan.
    /// No hace falta montarlo: se crea solo al arrancar el juego.
    /// </summary>
    public class OcclusionBubbles : MonoBehaviour
    {
        const int MaxBubbles = 4;                        // igual que RACCOON_MAX_BUBBLES en el shader
        const uint BubbleRenderingLayer = 1u << 30;      // igual que RACCOON_BUBBLE_LAYER en el shader
        const int FadeShift = 25;                        // igual que RACCOON_FADE_SHIFT
        const uint FadeMask = 31u;                       // igual que RACCOON_FADE_MASK
        const uint AllOurBits = BubbleRenderingLayer | (FadeMask << FadeShift);
        const string LitShaderName = "Universal Render Pipeline/Lit";
        const string UnlitShaderName = "Universal Render Pipeline/Unlit";

        static readonly int BubblesId = Shader.PropertyToID("_RaccoonBubbles");
        static readonly int OpenId = Shader.PropertyToID("_RaccoonBubbleOpen");
        static readonly int ParamsId = Shader.PropertyToID("_RaccoonBubbleParams");
        static readonly int ShapeId = Shader.PropertyToID("_RaccoonBubbleShape");

        // Un objeto de las capas de la pompa (caja guardada al buscarlos: son casi todos fijos).
        sealed class Entry
        {
            public Renderer renderer;
            public Bounds bounds;
            public float size;          // radio aproximado (m)
            public bool small;
            public float fade;          // 0-1 (solo los pequeños)
            public uint level;          // nivel escrito en el rendering layer
        }

        // Estado de la pompa de cada jugador (por jugador, no por hueco: si cambia el orden no salta).
        sealed class Bubble
        {
            public float open, lastBlocked = -99f, seed;
        }

        OcclusionBubbleSettings settings;
        readonly Vector4[] bubbles = new Vector4[MaxBubbles];
        readonly Vector4[] opens = new Vector4[MaxBubbles];
        readonly List<PlayerController> players = new();
        readonly Dictionary<PlayerController, Bubble> states = new();
        readonly Dictionary<Renderer, Entry> entries = new();
        readonly List<Entry> bigs = new(), props = new();
        readonly Dictionary<Material, Material> bubbleCopies = new();
        readonly List<Renderer> scratch = new();
        float nextPlayerRefresh, nextScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (FindFirstObjectByType<OcclusionBubbles>() != null) return;
            var go = new GameObject("[Pompa de visión]") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go);
            go.AddComponent<OcclusionBubbles>();
        }

        void Awake()
        {
            settings = Resources.Load<OcclusionBubbleSettings>("OcclusionBubbleSettings");
            if (settings == null) settings = ScriptableObject.CreateInstance<OcclusionBubbleSettings>();
        }

        void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            nextScan = 0f;
        }

        void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Shader.SetGlobalVector(ParamsId, Vector4.zero);
        }

        void OnDestroy()
        {
            foreach (Material copy in bubbleCopies.Values)
                if (copy != null) Destroy(copy);
            bubbleCopies.Clear();
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            nextScan = 0f;
            states.Clear();
        }

        void LateUpdate()
        {
            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;
            if (now >= nextScan)
            {
                nextScan = settings.rescanInterval > 0f ? now + settings.rescanInterval : float.PositiveInfinity;
                PrepareRenderers();
            }

            if (now >= nextPlayerRefresh)
            {
                nextPlayerRefresh = now + 0.5f;
                players.Clear();
                players.AddRange(PlayerController.All);
            }

            Camera cam = Camera.main;
            int count = 0;
            foreach (PlayerController player in players)
            {
                if (count >= MaxBubbles) break;
                if (player == null || !player.isActiveAndEnabled || !player.IsSpawned) continue;
                if (!states.TryGetValue(player, out Bubble state))
                    states[player] = state = new Bubble { seed = Random.Range(0f, 100f) };

                Vector3 feet = player.transform.position;
                Vector3 chest = feet + Vector3.up * settings.chestHeight;
                if (cam != null && IsBlocked(cam.transform.position, chest)) state.lastBlocked = now;
                bool wanted = now - state.lastBlocked <= settings.closeDelay;
                state.open = Mathf.MoveTowards(state.open, wanted ? 1f : 0f,
                    dt / (wanted ? settings.openTime : settings.closeTime));

                // Apertura con un poco de rebote (sale como una burbuja).
                float shown = wanted ? OutBack(state.open) : state.open * state.open * (3f - 2f * state.open);
                bubbles[count] = new Vector4(chest.x, chest.y, chest.z, feet.y);
                opens[count] = new Vector4(shown, state.seed, 0f, 0f);
                count++;
            }

            Shader.SetGlobalVectorArray(BubblesId, bubbles);
            Shader.SetGlobalVectorArray(OpenId, opens);
            Shader.SetGlobalVector(ParamsId, new Vector4(count, settings.radius, settings.edge, settings.frontMargin));
            Shader.SetGlobalVector(ShapeId, new Vector4(settings.bodyRadius, settings.sideMargin, 0f, 0f));

            UpdateProps(cam, count, dt);
        }

        static float OutBack(float t)
        {
            const float c = 1.70158f;
            float x = t - 1f;
            return 1f + (c + 1f) * x * x * x + c * x * x;
        }

        // ¿Algo de las capas de la pompa se cruza entre la cámara y este punto? (cajas guardadas, sin físicas: no
        // depende de que los muebles tengan colliders).
        bool IsBlocked(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float length = delta.magnitude;
            if (length < 0.01f) return false;
            var ray = new Ray(from, delta / length);
            float stop = length - 0.35f;          // lo que tiene pegado detrás o debajo no cuenta
            float grow = settings.occlusionProbeRadius;
            if (Blocks(bigs, ray, stop, grow)) return true;
            return Blocks(props, ray, stop, grow);
        }

        static bool Blocks(List<Entry> list, Ray ray, float stop, float grow)
        {
            foreach (Entry entry in list)
            {
                if (entry.renderer == null || !entry.renderer.enabled) continue;
                Bounds bounds = entry.bounds;
                // Una malla enorme que envuelve la cámara (la tienda entera de una pieza) taparía siempre: esa no cuenta.
                if (bounds.Contains(ray.origin)) continue;
                bounds.Expand(grow * 2f);
                if (bounds.IntersectRay(ray, out float distance) && distance < stop) return true;
            }
            return false;
        }

        // Objetos pequeños: los que tapan una pompa abierta se desvanecen enteros (suave).
        void UpdateProps(Camera cam, int count, float dt)
        {
            if (props.Count == 0) return;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            Vector3 camForward = cam != null ? cam.transform.forward : Vector3.forward;
            float step = dt / settings.propFadeTime;
            float max = settings.propMaxFade;

            foreach (Entry entry in props)
            {
                if (entry.renderer == null) continue;
                bool hide = false;
                if (cam != null)
                {
                    for (int i = 0; i < count && !hide; i++)
                    {
                        float open = opens[i].x;
                        if (open <= 0.01f) continue;
                        hide = Covers(entry, bubbles[i], open, camPos, camForward);
                    }
                }

                float target = hide ? max : 0f;
                if (Mathf.Approximately(entry.fade, target) && entry.level == Level(entry.fade)) continue;
                entry.fade = Mathf.MoveTowards(entry.fade, target, step * max);
                uint level = Level(entry.fade);
                if (level == entry.level) continue;
                entry.level = level;
                uint layers = entry.renderer.renderingLayerMask & ~AllOurBits;
                entry.renderer.renderingLayerMask = layers | (level << FadeShift);
            }
        }

        static uint Level(float fade) => (uint)Mathf.Clamp(Mathf.RoundToInt(fade * 31f), 0, 31);

        // Mismo criterio que el shader con los muebles, pero para todo el objeto (su centro y su tamaño).
        bool Covers(Entry entry, Vector4 bubble, float open, Vector3 camPos, Vector3 camForward)
        {
            Vector3 chest = bubble;
            Vector3 center = entry.bounds.center;
            Vector3 toPlayer = chest - camPos;
            Vector3 toCenter = center - camPos;
            if (center.y + entry.bounds.extents.y < bubble.w + 0.08f) return false;            // en el suelo
            if (Vector3.Dot(toCenter, camForward) >= Vector3.Dot(toPlayer, camForward) - settings.frontMargin) return false;
            float centerDistance = toCenter.magnitude;
            if (centerDistance < 0.01f) return false;
            Vector3 dir = toCenter / centerDistance;
            float along = Vector3.Dot(toPlayer, dir);
            float away = (dir * along - toPlayer).magnitude;
            // Su tamaño, llevado a la distancia del jugador (más cerca de la cámara se ve más grande).
            float size = entry.size * along / centerDistance;
            float radius = settings.radius * open;
            if (away >= radius + size * 0.25f) return false;

            // Delante de él en el suelo: lo que tiene al lado no cuenta (mismo margen creciente que el shader).
            Vector2 flat = new(toPlayer.x, toPlayer.z);
            float flatLength = flat.magnitude;
            if (flatLength <= 0.5f) return true;
            float ahead = Vector2.Dot(new Vector2(chest.x - center.x, chest.z - center.z), flat / flatLength) +
                          entry.bounds.extents.magnitude * 0.5f;
            float need = settings.sideMargin *
                         Mathf.Clamp01((away - settings.bodyRadius) / Mathf.Max(radius - settings.bodyRadius, 0.001f));
            return ahead > need - 0.05f;
        }

        static bool IsItemObject(Renderer renderer) =>
            renderer.GetComponentInParent<Racoon.Items.BananaTrap>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.TomatoProjectile>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.PopcornBomb>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.MushroomCloud>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.AlarmMine>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.AntifasCloak>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.ItemStatusAura>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.FoamWall>(true) != null ||
            renderer.GetComponentInParent<Racoon.Items.DiscardedItem>(true) != null;

        // Clasifica cada renderer (mueble grande / objeto pequeño / nada), lo marca y pasa sus materiales a la copia
        // con pompa si hace falta.
        void PrepareRenderers()
        {
            int mask = settings.includedLayers.value;
            bigs.Clear();
            props.Clear();
            scratch.Clear();
            foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (renderer is not MeshRenderer && renderer is not SkinnedMeshRenderer) continue;
                bool included = (mask & (1 << renderer.gameObject.layer)) != 0;
                // Lo que lleva encima un jugador (objeto a la espalda, extintor, despertador...) nunca se recorta.
                if (included && renderer.GetComponentInParent<PlayerController>(true) != null) included = false;
                // Lo que sale de las Item Boxes (plátanos, proyectiles, minas, objetos gastados...) tampoco: se tiene
                // que ver siempre. La mancha del tomate en el suelo sí se recorta, como el resto del escenario.
                if (included && IsItemObject(renderer)) included = false;

                uint layers = renderer.renderingLayerMask;
                if (!included)
                {
                    // Por si venía con «Everything»: sin nuestros bits, nunca se recorta ni se desvanece.
                    if ((layers & AllOurBits) != 0) renderer.renderingLayerMask = layers & ~AllOurBits;
                    entries.Remove(renderer);
                    continue;
                }

                Bounds bounds = renderer.bounds;
                float longest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
                bool small = longest <= settings.smallPropSize;
                if (!entries.TryGetValue(renderer, out Entry entry))
                    entries[renderer] = entry = new Entry { renderer = renderer };
                entry.bounds = bounds;
                entry.size = bounds.extents.magnitude;
                if (entry.small != small) entry.fade = 0f;
                entry.small = small;
                scratch.Add(renderer);

                uint wanted = layers & ~AllOurBits;
                if (small)
                {
                    entry.level = Level(entry.fade);
                    wanted |= entry.level << FadeShift;
                    props.Add(entry);
                }
                else
                {
                    wanted |= BubbleRenderingLayer;
                    bigs.Add(entry);
                }
                if (wanted != layers) renderer.renderingLayerMask = wanted;

                SwapToBubbleMaterials(renderer);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                WarnIfUnsupported(renderer);
#endif
            }

            // Los que ya no existen o han cambiado de capa.
            if (entries.Count != scratch.Count)
            {
                var alive = new HashSet<Renderer>(scratch);
                var gone = new List<Renderer>();
                foreach (Renderer key in entries.Keys)
                    if (key == null || !alive.Contains(key)) gone.Add(key);
                foreach (Renderer key in gone) entries.Remove(key);
            }
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // Shaders que incluyen RaccoonBubble.hlsl (los demás no se pueden recortar).
        static readonly string[] SupportedShaders =
        {
            "FlatKit/Stylized Surface", "Racoon/Lit (Pompa", "Racoon/Unlit (Pompa", "StylizedLuces",
        };
        readonly HashSet<Shader> warnedShaders = new();

        // Aviso (una vez por shader) de los objetos de las capas de la pompa que NO se recortan: su shader no la incluye.
        void WarnIfUnsupported(Renderer renderer)
        {
            foreach (Material material in renderer.sharedMaterials)
            {
                if (material == null || material.shader == null) continue;
                Shader shader = material.shader;
                if (warnedShaders.Contains(shader)) continue;
                bool supported = shader == settings.litBubbleShader || shader == settings.unlitBubbleShader;
                foreach (string name in SupportedShaders)
                    if (shader.name.Contains(name)) supported = true;
                if (supported) continue;
                warnedShaders.Add(shader);
                Debug.LogWarning($"Pompa de visión: «{renderer.name}» (material «{material.name}», shader «{shader.name}») " +
                                 "está en una capa de la pompa pero su shader no la incluye: no se recortará. Usa un " +
                                 "material FlatKit Stylized Surface / URP Lit / URP Unlit o quita el objeto de esas capas.",
                                 renderer);
            }
        }
#endif

        void SwapToBubbleMaterials(Renderer renderer)
        {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material source = materials[i];
                if (source == null || source.shader == null) continue;
                Shader target = source.shader.name == LitShaderName ? settings.litBubbleShader
                    : source.shader.name == UnlitShaderName ? settings.unlitBubbleShader
                    : null;
                if (target == null) continue;
                if (!bubbleCopies.TryGetValue(source, out Material copy) || copy == null)
                {
                    // Mismas propiedades y keywords: se ve igual que el original.
                    copy = new Material(source) { name = source.name + " (pompa)", shader = target };
                    copy.CopyPropertiesFromMaterial(source);
                    copy.shaderKeywords = source.shaderKeywords;
                    copy.renderQueue = source.renderQueue;
                    bubbleCopies[source] = copy;
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed) renderer.sharedMaterials = materials;
        }
    }
}
