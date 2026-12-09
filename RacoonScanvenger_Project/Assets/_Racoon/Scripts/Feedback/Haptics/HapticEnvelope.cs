using System;
using UnityEngine;

namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Una "nota" de vibración: cuánto vibra cada actuador y cómo evoluciona en el tiempo.
    ///  - low  = motor/actuador grave (empuñadura IZQUIERDA en Xbox, DualShock y DualSense): golpes, pesos, impactos.
    ///  - high = motor/actuador agudo (empuñadura DERECHA): chasquidos, texturas, zumbidos.
    /// Forma: retardo → ataque (sube) → mantenido → caída (curva con <see cref="releasePower"/>).
    /// Encima puede llevar una "textura": pulsos on/off (<see cref="pulseHz"/>) y/o ruido (<see cref="jitter"/>).
    /// En el Pro Controller de Switch (HD Rumble) <see cref="lowHz"/>/<see cref="highHz"/> eligen la frecuencia real
    /// de cada banda; en el resto de mandos se ignoran.
    /// </summary>
    [Serializable]
    public struct HapticEnvelope
    {
        [Range(0f, 1f)] public float low;
        [Range(0f, 1f)] public float high;
        [Min(0f)] public float delay;
        [Min(0f)] public float attack;
        [Min(0f)] public float hold;
        [Min(0f)] public float release;
        [Tooltip("Forma de la caída: 1 = lineal, >1 = cae rápido al principio (golpe seco), <1 = cola larga.")]
        [Min(0.05f)] public float releasePower;
        [Tooltip("Pulsos por segundo encima de la envolvente (0 = continuo).")]
        [Min(0f)] public float pulseHz;
        [Tooltip("Fracción de cada pulso que está encendida.")]
        [Range(0.05f, 1f)] public float pulseDuty;
        [Tooltip("Ruido aleatorio (0-1): rugosidad, crujidos, tierra.")]
        [Range(0f, 1f)] public float jitter;
        [Tooltip("Switch HD Rumble: frecuencia de la banda grave (Hz). 0 = 160.")]
        public float lowHz;
        [Tooltip("Switch HD Rumble: frecuencia de la banda aguda (Hz). 0 = 320.")]
        public float highHz;

        public float Duration => delay + attack + hold + release;

        public HapticEnvelope(float low, float high, float attack, float hold, float release,
            float releasePower = 1.6f, float delay = 0f, float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f,
            float lowHz = 0f, float highHz = 0f)
        {
            this.low = low;
            this.high = high;
            this.delay = delay;
            this.attack = attack;
            this.hold = hold;
            this.release = release;
            this.releasePower = releasePower;
            this.pulseHz = pulseHz;
            this.pulseDuty = pulseDuty;
            this.jitter = jitter;
            this.lowHz = lowHz;
            this.highHz = highHz;
        }

        /// <summary>
        /// Ganancia MÁXIMA entre <paramref name="t0"/> y <paramref name="t1"/> (lo que ha pasado desde el último envío
        /// al mando). Así un golpe de 20-40 ms nunca se pierde entre dos frames: el pico siempre llega.
        /// Negativo = ya acabó en <paramref name="t1"/>.
        /// </summary>
        public float PeakGain(float t0, float t1, float seed)
        {
            float end = t1 - delay;
            if (end < 0f) return 0f;
            if (end >= attack + hold + release && t0 - delay >= attack + hold + release) return -1f;
            float start = Mathf.Max(0f, t0 - delay);
            float holdStart = attack, holdEnd = attack + hold;

            float gain;
            if (start <= holdEnd && end >= holdStart) gain = 1f;                    // el intervalo toca el pico
            else if (end < holdStart) gain = attack > 0f ? end / attack : 1f;        // aún subiendo
            else
            {
                float r = start - holdEnd;                                           // ya cayendo
                gain = r < release ? Mathf.Pow(1f - r / release, Mathf.Max(0.05f, releasePower)) : 0f;
            }

            if (pulseHz > 0f && (end - start) * pulseHz < 1f)
            {
                float a = Mathf.Repeat(start * pulseHz, 1f);
                float b = Mathf.Repeat(end * pulseHz, 1f);
                bool on = a <= pulseDuty || b <= pulseDuty || b < a;
                if (!on) gain = 0f;
            }
            if (jitter > 0f)
                gain *= 1f - jitter * Mathf.PerlinNoise(seed * 31.7f, Time.unscaledTime * 47f);
            return gain;
        }

        /// <summary>Ganancia 0-1 en el instante <paramref name="t"/> (segundos desde que empezó). Negativo = ya acabó.</summary>
        public float Gain(float t, float seed)
        {
            t -= delay;
            if (t < 0f) return 0f;
            float local = t;
            float gain;
            if (t < attack) gain = attack > 0f ? t / attack : 1f;
            else if ((t -= attack) < hold) gain = 1f;
            else if ((t -= hold) < release) gain = Mathf.Pow(1f - t / release, Mathf.Max(0.05f, releasePower));
            else return -1f;

            if (pulseHz > 0f)
            {
                float phase = Mathf.Repeat(local * pulseHz, 1f);
                if (phase > pulseDuty) gain = 0f;
            }
            if (jitter > 0f)
                gain *= 1f - jitter * Mathf.PerlinNoise(seed * 31.7f, Time.unscaledTime * 47f);
            return gain;
        }
    }

    /// <summary>Qué gatillo(s) toca un pulso.</summary>
    public enum TriggerTarget { Left, Right, Both }

    /// <summary>
    /// Un efecto de gatillo con duración, dentro de un <see cref="HapticCue"/>: durante <see cref="duration"/> manda
    /// sobre el estado normal del gatillo (pedal de correr...) y luego lo devuelve. Así un golpe se nota también en los
    /// dedos que reposan sobre L2/R2.
    /// </summary>
    [Serializable]
    public struct TriggerPulse
    {
        public TriggerTarget target;
        public TriggerEffect effect;
        public float delay;
        public float duration;
        [Tooltip("Mandos sin gatillos adaptativos: fuerza del toque de motor que lo sustituye (negativo = automático).")]
        public float fallback;

        public TriggerPulse(TriggerTarget target, TriggerEffect effect, float duration, float delay = 0f, float fallback = -1f)
        {
            this.target = target;
            this.effect = effect;
            this.duration = duration;
            this.delay = delay;
            this.fallback = fallback;
        }
    }

    /// <summary>
    /// Un efecto completo = varias envolventes a la vez (p. ej. el chasquido agudo de un golpe + el retumbe grave
    /// que llega unos milisegundos después). Es lo que hace que la vibración "suene" a algo concreto.
    /// </summary>
    [Serializable]
    public class HapticCue
    {
        public string name;
        public HapticEnvelope[] layers;
        /// <summary>Lo que hacen los gatillos (DualSense) a la vez que los motores. En los demás mandos se replica con motor.</summary>
        public TriggerPulse[] triggers;

        public HapticCue(string name, params HapticEnvelope[] layers)
        {
            this.name = name;
            this.layers = layers;
        }

        /// <summary>
        /// Ganancia propia del efecto (1 = tal cual). Los efectos que se repiten mucho (pasos, coger, tics...) van más
        /// bajos para que no cansen y los importantes destaquen por contraste.
        /// </summary>
        public float gain = 1f;

        /// <summary>Fija la ganancia del efecto (se encadena en la definición del preset).</summary>
        public HapticCue Gain(float value)
        {
            gain = value;
            return this;
        }

        /// <summary>Añade pulsos de gatillo al efecto (se encadena en la definición del preset).</summary>
        public HapticCue With(params TriggerPulse[] pulses)
        {
            triggers = pulses;
            return this;
        }

        public float Duration
        {
            get
            {
                float d = 0f;
                if (layers != null)
                    foreach (HapticEnvelope layer in layers) d = Mathf.Max(d, layer.Duration);
                return d;
            }
        }
    }
}
