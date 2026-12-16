using System.Collections;
using System.Collections.Generic;
using Racoon.Cameras;
using Racoon.Feedback.Vibration;
using UnityEngine;

namespace Racoon.Player
{
    /// <summary>
    /// Lo que se ve y se siente mientras un jugador lleva pegado un despertador-mina (AlarmMine), hasta que se acaba
    /// (PlayerController.AlarmRemaining, lo escribe el servidor):
    ///  - Todos los clientes: el despertador pegado a la barriga, sonando y temblando, y el modelo del jugador
    ///    tiembla entero (PlayerAnimatorDriver.Shake).
    ///  - La persona que lo lleva: timbre en bucle, el mando vibra muy fuerte siguiendo el timbre y, si la pantalla
    ///    es suya (partida en red, no pantalla compartida), la cámara tiembla.
    /// El frenazo (no correr, andar más lento) lo aplica PlayerController. Lo añade PlayerController al despertar.
    /// </summary>
    public class PlayerAlarmStuck : MonoBehaviour
    {
        // «Intensísima»: los dos motores casi a tope, martilleo de la campana ~14 golpes por segundo.
        const float LowMotor = 0.75f, HighMotor = 0.95f;
        const float BellHz = 14f;
        static readonly CameraShakeProfile AlarmShake =
            new(1f, new Vector3(2.4f, 2.4f, 3.6f), new Vector3(0.08f, 0.08f, 0f), 28f);

        // Dónde va el modelo (local al jugador, pegado a la barriga) y su tamaño máximo.
        static readonly Vector3 StuckOffset = new(0f, 0.36f, 0.2f);
        const float MaxSize = 0.34f;
        // Temblor del modelo del jugador (PlayerAnimatorDriver): fuerte al pegarse y luego sostenido.
        const float ModelShake = 0.7f, ModelShakeKick = 1f;

        PlayerController controller;
        PlayerAnimatorDriver animatorDriver;
        GameObject visual;
        Vector3 visualScale;
        float attachTime;
        bool wasStuck;
        readonly object shakeKey = new();
        readonly object rumbleKey = new();
        readonly object triggerKey = new();

        // Canal de audio propio del timbre (AudioManager.PlayChannel): se corta sin tocar el resto de SFX.
        string alarmSfxChannel;

        void Awake()
        {
            controller = GetComponent<PlayerController>();
            animatorDriver = GetComponentInChildren<PlayerAnimatorDriver>(true);
            alarmSfxChannel = "AlarmStuck" + GetInstanceID();
        }

        void OnDisable() => StopOwnerEffects();

        void OnDestroy()
        {
            StopOwnerEffects();
            if (visual != null) Destroy(visual);
        }

        /// <summary>
        /// En todos los clientes, al pegarse (AlarmMine): copia el aspecto de <paramref name="source"/> (la mina, que
        /// va a desaparecer) y lo engancha a la barriga del jugador.
        /// </summary>
        public void AttachVisual(GameObject source)
        {
            if (visual != null) Destroy(visual);
            visual = null;
            if (source == null) return;
            StartCoroutine(BuildVisual(source));
        }

        // Copia solo visual (sin scripts, red ni física). Se limpia bajo un padre inactivo y se engancha al frame
        // siguiente: dentro de un RPC no se puede usar DestroyImmediate.
        IEnumerator BuildVisual(GameObject source)
        {
            var holder = new GameObject("AlarmVisualHolder");
            holder.SetActive(false);
            GameObject copy = Instantiate(source, holder.transform);
            copy.transform.localScale = source.transform.lossyScale;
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
            // Los avisos del suelo de la mina (anillo de armado) no viajan con el despertador.
            foreach (Transform child in copy.GetComponentsInChildren<Transform>(true))
                if (child != copy.transform && child.name.StartsWith("FX_")) Destroy(child.gameObject);

            yield return null;

            if (copy == null || controller == null || !controller.IsAlarmStuck)
            {
                Destroy(holder);
                yield break;
            }

            copy.transform.SetParent(transform, false);
            Destroy(holder);
            copy.SetActive(true);
            // La pompa de visión no recorta lo que lleva el jugador.
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>(true))
            {
                r.enabled = true;
                r.renderingLayerMask &= ~(1u << 30);
            }

            // Tamaño máximo (la mina del suelo es más grande para que se vea).
            var bounds = new Bounds(copy.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>())
            {
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            float size = any ? Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) : MaxSize;
            if (size > MaxSize) copy.transform.localScale *= MaxSize / size;
            copy.transform.localScale = Vector3.Scale(copy.transform.localScale,
                new Vector3(1f / transform.lossyScale.x, 1f / transform.lossyScale.y, 1f / transform.lossyScale.z));

            visual = copy;
            visualScale = copy.transform.localScale;
            attachTime = Time.time;
        }

        void LateUpdate()
        {
            bool stuck = controller != null && controller.IsAlarmStuck;

            if (!stuck && visual != null)
            {
                // Se acabó: se encoge y desaparece.
                StartCoroutine(ShrinkAway(visual));
                visual = null;
            }
            if (stuck && !wasStuck) attachTime = Time.time;
            wasStuck = stuck;

            if (visual != null) Animate();
            UpdateModelShake(stuck);
            UpdateOwnerEffects(stuck);
        }

        void Animate()
        {
            float t = Time.time;
            float pop = Mathf.Clamp01((t - attachTime) / 0.25f);
            pop = 1f + 2.2f * Mathf.Pow(pop - 1f, 3f) + 1.2f * Mathf.Pow(pop - 1f, 2f);   // OutBack
            Transform v = visual.transform;
            v.localScale = visualScale * pop;
            // Pegado delante, sonando: tiembla rápido y se ladea a golpes.
            v.localPosition = StuckOffset + new Vector3(Mathf.Sin(t * 61f), Mathf.Sin(t * 53f + 1f), 0f) * 0.016f;
            v.localRotation = Quaternion.Euler(-10f, 180f, Mathf.Sin(t * 47f) * 12f);
        }

        // Todo el modelo del jugador tiembla (lo ven todos), más fuerte el primer medio segundo.
        void UpdateModelShake(bool stuck)
        {
            if (animatorDriver == null) return;
            if (!stuck)
            {
                animatorDriver.Shake = 0f;
                return;
            }
            float since = Time.time - attachTime;
            float remaining = controller.AlarmRemaining;
            float kick = Mathf.Lerp(ModelShakeKick, ModelShake, Mathf.Clamp01(since / 0.5f));
            // Se calma un poco el último medio segundo, antes de callarse.
            animatorDriver.Shake = kick * Mathf.Clamp01(remaining / 0.5f);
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

        // ---------------- Timbre, mando y pantalla (solo la persona que lo lleva) ----------------

        void UpdateOwnerEffects(bool stuck)
        {
            bool ringing = stuck && controller != null && controller.IsLocalHuman;
            if (!ringing)
            {
                StopOwnerEffects();
                return;
            }
            ownerEffectsActive = true;

            // Timbre en bucle mientras lo lleva (PlayChannel no lo reinicia si ya está sonando).
            if (AudioManager.Instance != null)
                AudioManager.Instance.PlayChannel(alarmSfxChannel, SfxId.Alarm, loop: true);

            // Pantalla: solo si es suya (en pantalla compartida temblaría la de todos).
            CameraShaker.SetContinuous(shakeKey, AlarmShake, controller.OwnsScreenEffects ? 1f : 0f, 6f);

            // El mando sigue el SONIDO de verdad (su volumen instante a instante): cada martillazo de la campana se nota
            // justo cuando suena. Agobia a propósito (intense: el confort del mezclador no lo baja). Si no se puede leer
            // el audio, martilleo fijo.
            AudioSource source = AudioManager.Current != null ? AudioManager.Current.GetChannelSource(alarmSfxChannel) : null;
            if (TryAudioLevel(source, out float level))
                Haptics.SetContinuous(controller, rumbleKey,
                    LowMotor * (0.45f + 0.75f * level), HighMotor * (0.4f + 0.8f * level), 45f,
                    jitter: 0.2f, lowHz: 140f, highHz: 900f, intense: true);
            else
                Haptics.SetContinuous(controller, rumbleKey, LowMotor, HighMotor, 20f,
                    pulseHz: BellHz, pulseDuty: 0.65f, jitter: 0.3f, lowHz: 140f, highHz: 900f, intense: true);
            Haptics.SetTrigger(controller, TriggerSide.Right, triggerKey, TriggerEffect.Vibration(0, 8, 32), 5);
        }

        // ---------------- Vibración que sigue al audio ----------------

        const float EnvelopeWindow = 0.01f; // 10 ms por muestra de la envolvente
        static readonly Dictionary<AudioClip, float[]> envelopes = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetEnvelopes() => envelopes.Clear();

        // Nivel (0-1) de lo que está sonando ahora mismo en esa fuente, compensando lo que tarda el audio en salir.
        static bool TryAudioLevel(AudioSource source, out float level)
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

        bool ownerEffectsActive = true;

        void StopOwnerEffects()
        {
            // Una vez parados no se repite cada frame (antes lanzaba NRE sin AudioManager en las pruebas).
            if (!ownerEffectsActive) return;
            ownerEffectsActive = false;
            CameraShaker.SetContinuous(shakeKey, AlarmShake, 0f, 6f);
            Haptics.ClearContinuous(rumbleKey);
            Haptics.ClearTrigger(triggerKey);

            // Solo su canal. Current (no Instance) para no crear un AudioManager al destruirse.
            if (AudioManager.Current != null)
                AudioManager.Current.StopChannel(alarmSfxChannel);
        }
    }
}
