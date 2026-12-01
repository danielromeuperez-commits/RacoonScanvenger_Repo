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

    /// <summary>
    /// Un efecto completo = varias envolventes a la vez (p. ej. el chasquido agudo de un golpe + el retumbe grave
    /// que llega unos milisegundos después). Es lo que hace que la vibración "suene" a algo concreto.
    /// </summary>
    [Serializable]
    public class HapticCue
    {
        public string name;
        public HapticEnvelope[] layers;

        public HapticCue(string name, params HapticEnvelope[] layers)
        {
            this.name = name;
            this.layers = layers;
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
