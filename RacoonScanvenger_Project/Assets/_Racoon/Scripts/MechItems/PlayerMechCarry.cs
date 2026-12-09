using System.Collections;
using Racoon.Cameras;
using Racoon.Feedback.Vibration;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>Objeto mecánico que lleva un jugador hasta venderlo (ver PlayerController.CarriedMech).</summary>
    public enum MechKind : byte
    {
        None = 0,
        Extintor = 1,
        Clock = 2,
    }

    /// <summary>
    /// Lo que se ve y se siente mientras un jugador lleva un objeto mecánico, hasta que lo vende:
    ///  - El modelo: el extintor a la espalda; el despertador delante, temblando (lo ven todos los clientes).
    ///    Mientras tanto el objeto de las cajas no se ve ni se puede usar (PlayerController / PlayerItemHandler).
    ///  - Despertador (solo el dueño): el mando vibra fuerte y la pantalla tiembla todo el rato hasta venderlo.
    /// Lo añade PlayerController la primera vez que hace falta; el estado manda (CarriedMech), el modelo es una
    /// copia solo visual del objeto que se ha cogido.
    /// </summary>
    public class PlayerMechCarry : MonoBehaviour
    {
        // Despertador: «muy fuerte» y continuo. El martillo de la campana golpea ~14 veces por segundo.
        const float ClockLowMotor = 0.4f, ClockHighMotor = 0.55f;
        const float ClockBellHz = 14f;
        static readonly CameraShakeProfile ClockShake =
            new(1f, new Vector3(1.6f, 1.6f, 2.4f), new Vector3(0.05f, 0.05f, 0f), 26f);

        // Dónde va el modelo (local al jugador) y su tamaño máximo.
        static readonly Vector3 BackOffset = new(0f, 0.5f, -0.24f);
        static readonly Vector3 FrontOffset = new(0f, 0.42f, 0.34f);
        const float MaxSize = 0.42f;

        PlayerController controller;
        GameObject visual;
        Vector3 visualScale;
        MechKind visualKind;
        float attachTime;
        readonly object shakeKey = new();
        readonly object rumbleKey = new();
        readonly object triggerKey = new();

        // Canal de audio propio del timbre (AudioManager.PlayChannel): antes secuestraba el sfxSource compartido, que
        // cualquier Stop() reiniciaba, y cambiaba su clip/loop para todos los demás SFX.
        string clockSfxChannel;

        void Awake()
        {
            controller = GetComponent<PlayerController>();
            clockSfxChannel = "Clock" + GetInstanceID();
        }

        void OnDisable() => StopOwnerEffects();

        void OnDestroy()
        {
            StopOwnerEffects();
            if (visual != null) Destroy(visual);
        }

        /// <summary>
        /// En todos los clientes, al cogerlo: copia el aspecto de <paramref name="source"/> (el objeto del suelo, que va
        /// a desaparecer) y lo coloca en el jugador.
        /// </summary>
        public void AttachVisual(MechKind kind, GameObject source)
        {
            if (visual != null) Destroy(visual);
            visual = null;
            if (source == null || kind == MechKind.None) return;
            StartCoroutine(BuildVisual(kind, source));
        }

        // Copia solo visual (sin scripts, red ni física). Se limpia bajo un padre inactivo y se engancha al frame
        // siguiente: dentro de un RPC no se puede usar DestroyImmediate.
        IEnumerator BuildVisual(MechKind kind, GameObject source)
        {
            var holder = new GameObject("MechVisualHolder");
            holder.SetActive(false);
            GameObject copy = Instantiate(source, holder.transform);
            copy.transform.localScale = source.transform.lossyScale;
            // La capa verde del objeto del suelo no viaja con el modelo: ya lo lleva alguien.
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
                if (r.name == MechPickupGlow.PieceName) Destroy(r.gameObject);
            MonoBehaviour[] behaviours = copy.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i] is Unity.Netcode.NetworkBehaviour) Destroy(behaviours[i]);
            for (int i = behaviours.Length - 1; i >= 0; i--)
                if (behaviours[i] != null && behaviours[i] is not Unity.Netcode.NetworkBehaviour) Destroy(behaviours[i]);
            foreach (Collider col in copy.GetComponentsInChildren<Collider>(true))
            {
                col.enabled = false;
                Destroy(col);
            }
            foreach (Rigidbody body in copy.GetComponentsInChildren<Rigidbody>(true)) Destroy(body);
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true)) r.enabled = true;

            yield return null;

            if (copy == null || controller == null || controller.CarriedMech != kind)
            {
                Destroy(holder);
                yield break;
            }

            copy.transform.SetParent(transform, false);
            Destroy(holder);
            copy.SetActive(true);
            // La pompa de visión no recorta lo que lleva el jugador (por si lo marcó antes de engancharlo).
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
                r.renderingLayerMask &= ~(1u << 30);

            // Tamaño máximo (los objetos del suelo están pensados para verse desde lejos).
            var bounds = new Bounds(copy.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>())
            {
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            float size = any ? Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) : MaxSize;
            if (size > MaxSize) copy.transform.localScale *= MaxSize / size;
            // Escala local respecto al jugador (por si el jugador no está a escala 1).
            copy.transform.localScale = Vector3.Scale(copy.transform.localScale,
                new Vector3(1f / transform.lossyScale.x, 1f / transform.lossyScale.y, 1f / transform.lossyScale.z));

            visual = copy;
            visualKind = kind;
            visualScale = copy.transform.localScale;
            attachTime = Time.time;
        }

        void LateUpdate()
        {
            MechKind carried = controller != null ? controller.CarriedMech : MechKind.None;

            if (carried != visualKind && visual != null)
            {
                // Vendido (o cambiado): se encoge y desaparece.
                StartCoroutine(ShrinkAway(visual));
                visual = null;
                visualKind = MechKind.None;
            }

            if (visual != null) Animate(carried);
            UpdateOwnerEffects(carried);
        }

        void Animate(MechKind kind)
        {
            float t = Time.time;
            float pop = Mathf.Clamp01((t - attachTime) / 0.25f);
            pop = 1f + 2.2f * Mathf.Pow(pop - 1f, 3f) + 1.2f * Mathf.Pow(pop - 1f, 2f);   // OutBack
            Transform v = visual.transform;
            v.localScale = visualScale * pop;
            if (kind == MechKind.Clock)
            {
                // Delante, sonando: tiembla rápido.
                v.localPosition = FrontOffset + new Vector3(Mathf.Sin(t * 61f), Mathf.Sin(t * 53f + 1f), 0f) * 0.012f;
                v.localRotation = Quaternion.Euler(0f, 180f, Mathf.Sin(t * 47f) * 9f);
            }
            else
            {
                // A la espalda, inclinado, con un bote suave.
                v.localPosition = BackOffset + Vector3.up * (Mathf.Sin(t * 3f) * 0.01f);
                v.localRotation = Quaternion.Euler(-12f, 0f, 8f);
            }
        }

        static IEnumerator ShrinkAway(GameObject go)
        {
            Vector3 scale = go.transform.localScale;
            for (float time = 0f; time < 0.18f && go != null; time += Time.deltaTime)
            {
                go.transform.localScale = scale * (1f - time / 0.18f);
                yield return null;
            }
            if (go != null) Destroy(go);
        }

        // ---------------- Despertador: mando y pantalla (solo el dueño) ----------------

        // ---------------- Despertador: mando y pantalla (solo el dueño) ----------------

        void UpdateOwnerEffects(MechKind carried)
        {
            // Sonido y mando: la persona que lo lleva. La sacudida de cámara solo si la pantalla es suya (no compartida).
            bool ringing = carried == MechKind.Clock && controller != null && controller.IsLocalHuman;
            if (!ringing)
            {
                StopOwnerEffects();
                return;
            }

            // Timbre en bucle mientras lo lleva (PlayChannel no lo reinicia si ya está sonando).
            if (AudioManager.Instance != null)
                AudioManager.Instance.PlayChannel(clockSfxChannel, SfxId.Alarm, loop: true); // 13 = índice del timbre

            CameraShaker.SetContinuous(shakeKey, ClockShake, controller.OwnsScreenEffects ? 1f : 0f, 6f);
            // Timbre del despertador: el mando sigue el SONIDO de verdad (su volumen instante a instante), así cada
            // martillazo de la campana y cada pausa del "ring-ring" se notan justo cuando suenan. Agobia a propósito
            // (intense: el confort del mezclador no lo baja). Si no se puede leer el audio, martilleo fijo.
            AudioSource source = AudioManager.Current != null ? AudioManager.Current.GetChannelSource(clockSfxChannel) : null;
            if (TryClockLevel(source, out float level))
                Haptics.SetContinuous(controller, rumbleKey,
                    ClockLowMotor * (0.3f + 0.9f * level), ClockHighMotor * (0.25f + 1.0f * level), 45f,
                    jitter: 0.15f, lowHz: 140f, highHz: 900f, intense: true);
            else
                Haptics.SetContinuous(controller, rumbleKey, ClockLowMotor, ClockHighMotor, 20f,
                    pulseHz: ClockBellHz, pulseDuty: 0.6f, jitter: 0.25f, lowHz: 140f, highHz: 900f, intense: true);
            Haptics.SetTrigger(controller, TriggerSide.Right, triggerKey, TriggerEffect.Vibration(0, 6, 28), 5);
        }

        // ---------------- Vibración que sigue al audio ----------------

        const float EnvelopeWindow = 0.01f; // 10 ms por muestra de la envolvente
        static readonly System.Collections.Generic.Dictionary<AudioClip, float[]> envelopes = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetEnvelopes() => envelopes.Clear();

        // Nivel (0-1) de lo que está sonando ahora mismo en esa fuente, compensando lo que tarda el audio en salir.
        static bool TryClockLevel(AudioSource source, out float level)
        {
            level = 0f;
            if (source == null || source.clip == null || !source.isPlaying) return false;
            float[] envelope = EnvelopeOf(source.clip);
            if (envelope == null || envelope.Length == 0) return false;
            float t = source.timeSamples / (float)Mathf.Max(1, source.clip.frequency) - Haptics.AudioLatency;
            if (t < 0f) t += source.clip.length;
            int index = Mathf.Clamp(Mathf.FloorToInt(t / EnvelopeWindow), 0, envelope.Length - 1);
            level = envelope[index];
            return true;
        }

        // Envolvente RMS del clip normalizada (se calcula una vez). Null si el clip no deja leer sus muestras
        // (streaming / comprimido en memoria): entonces se usa el martilleo fijo.
        static float[] EnvelopeOf(AudioClip clip)
        {
            if (envelopes.TryGetValue(clip, out float[] cached)) return cached;
            float[] result = null;
            try
            {
                if (clip.loadState == AudioDataLoadState.Loaded && clip.samples > 0 && clip.channels > 0)
                {
                    var data = new float[clip.samples * clip.channels];
                    if (clip.GetData(data, 0))
                    {
                        int window = Mathf.Max(1, Mathf.RoundToInt(clip.frequency * EnvelopeWindow)) * clip.channels;
                        int count = Mathf.CeilToInt(data.Length / (float)window);
                        result = new float[count];
                        float peak = 0f;
                        for (int w = 0; w < count; w++)
                        {
                            int start = w * window, end = Mathf.Min(data.Length, start + window);
                            double sum = 0;
                            for (int i = start; i < end; i++) sum += data[i] * data[i];
                            float rms = Mathf.Sqrt((float)(sum / Mathf.Max(1, end - start)));
                            result[w] = rms;
                            peak = Mathf.Max(peak, rms);
                        }
                        if (peak > 0.0001f)
                            for (int w = 0; w < count; w++) result[w] = Mathf.Clamp01(result[w] / peak);
                        else result = null;
                    }
                }
            }
            catch (System.Exception)
            {
                result = null;
            }
            // Solo se guarda cuando ya está cargado (si aún carga, se vuelve a intentar).
            if (result != null || clip.loadState != AudioDataLoadState.Loading) envelopes[clip] = result;
            return result;
        }

        void StopOwnerEffects()
        {
            CameraShaker.SetContinuous(shakeKey, ClockShake, 0f, 6f);
            Haptics.ClearContinuous(rumbleKey);
            Haptics.ClearTrigger(triggerKey);

            // Solo su canal: no toca el resto de SFX. Current (no Instance) para no crear un AudioManager al destruirse.
            if (AudioManager.Current != null)
                AudioManager.Current.StopChannel(clockSfxChannel);
        }
    }
}