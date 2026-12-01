using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Mezclador de vibración de UN mando. Junta en cada frame:
    ///  - Efectos puntuales (<see cref="HapticCue"/>): golpes, pasos, dash... cada uno con su envolvente y su panorama.
    ///  - Capas continuas con clave (correr, cansancio, despertador...): suben y bajan suaves hacia su objetivo.
    ///  - Gatillos adaptativos con prioridad (DualSense).
    ///  - Barra de luz (color base + destellos) y LEDs de jugador.
    /// La suma es "saturante" (1 - Π(1 - v)): muchos efectos a la vez llenan el motor sin recortar feo.
    /// Solo se manda al mando cuando cambia algo (o cuando el mando necesita refresco).
    /// </summary>
    public sealed class HapticDevice
    {
        struct Voice
        {
            public HapticCue cue;
            public float start;
            public float strength;
            public float pan;
            public float seed;
        }

        sealed class Layer
        {
            public float targetLow, targetHigh, low, high, fade;
            public float pulseHz, pulseDuty = 0.5f, jitter, lowHz, highHz;
            public float seed;
        }

        struct TriggerRequest
        {
            public object owner;
            public int priority;
            public TriggerEffect effect;
        }

        public readonly Gamepad pad;
        HapticBackend backend;

        readonly List<Voice> voices = new();
        readonly Dictionary<object, Layer> layers = new();
        readonly List<object> deadLayers = new();
        readonly List<TriggerRequest> leftTriggers = new();
        readonly List<TriggerRequest> rightTriggers = new();

        Color? baseLight;
        Color flashColor;
        float flashStart, flashDuration;
        byte playerLeds;

        HapticFrame lastSent;
        bool hasSent;
        bool forceSend;
        float lastSendTime = -1f;

        internal HapticDevice(Gamepad pad)
        {
            this.pad = pad;
            backend = HapticBackend.Create(pad);
        }

        public string BackendName => backend != null ? backend.Name : "-";
        public bool SupportsTriggers => backend != null && backend.SupportsTriggers;
        public bool SupportsLight => backend != null && backend.SupportsLight;

        /// <summary>Mezcla actual (0-1), para depurar o para efectos visuales sincronizados.</summary>
        public float CurrentLow { get; private set; }
        public float CurrentHigh { get; private set; }

        // ---------------- API ----------------

        public void Play(HapticCue cue, float strength = 1f, float pan = 0f)
        {
            if (cue == null || cue.layers == null || strength <= 0f) return;
            // Tope de voces: si hay demasiadas, fuera la más vieja.
            if (voices.Count >= 24) voices.RemoveAt(0);
            voices.Add(new Voice
            {
                cue = cue,
                start = Time.unscaledTime,
                strength = strength,
                pan = Mathf.Clamp(pan, -1f, 1f),
                seed = Random.value * 10f,
            });
        }

        public void SetContinuous(object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f)
        {
            if (key == null) return;
            if (!layers.TryGetValue(key, out Layer layer))
            {
                if (low <= 0f && high <= 0f) return;
                layer = new Layer { seed = Random.value * 10f };
                layers.Add(key, layer);
            }
            layer.targetLow = Mathf.Clamp01(low);
            layer.targetHigh = Mathf.Clamp01(high);
            layer.fade = fade;
            layer.pulseHz = pulseHz;
            layer.pulseDuty = pulseDuty;
            layer.jitter = jitter;
            layer.lowHz = lowHz;
            layer.highHz = highHz;
        }

        public void ClearContinuous(object key, bool immediate = false)
        {
            if (key == null || !layers.TryGetValue(key, out Layer layer)) return;
            if (immediate) layers.Remove(key);
            else layer.targetLow = layer.targetHigh = 0f;
        }

        public bool HasContinuous(object key) => key != null && layers.ContainsKey(key);

        /// <summary>Pide un efecto de gatillo. Gana el de mayor prioridad (empate: el que lo pidió antes).</summary>
        public void SetTrigger(TriggerSide side, object owner, TriggerEffect effect, int priority = 0)
        {
            if (owner == null) return;
            List<TriggerRequest> list = side == TriggerSide.Left ? leftTriggers : rightTriggers;
            int index = -1;
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i].owner, owner)) { index = i; break; }
            if (effect.IsOff)
            {
                if (index >= 0) list.RemoveAt(index);
                return;
            }
            var request = new TriggerRequest { owner = owner, priority = priority, effect = effect };
            // Se actualiza en su sitio: con la misma prioridad gana el que se pidió primero... hasta que se suelte.
            if (index >= 0) list[index] = request;
            else list.Add(request);
        }

        public void ClearTrigger(object owner)
        {
            leftTriggers.RemoveAll(r => ReferenceEquals(r.owner, owner));
            rightTriggers.RemoveAll(r => ReferenceEquals(r.owner, owner));
        }

        /// <summary>Color base de la barra de luz (null = la deja como esté).</summary>
        public void SetLight(Color? color) => baseLight = color;

        /// <summary>Destello de la barra de luz que se desvanece hacia el color base.</summary>
        public void FlashLight(Color color, float duration)
        {
            flashColor = color;
            flashStart = Time.unscaledTime;
            flashDuration = Mathf.Max(0.01f, duration);
        }

        /// <summary>DualSense: LEDs de jugador bajo el touchpad (1-4; 0 = no tocar).</summary>
        public void SetPlayerNumber(int number)
        {
            playerLeds = number switch
            {
                1 => 0x04,
                2 => 0x0A,
                3 => 0x15,
                4 => 0x1B,
                >= 5 => 0x1F,
                _ => 0,
            };
        }

        public void StopAll()
        {
            voices.Clear();
            layers.Clear();
            leftTriggers.Clear();
            rightTriggers.Clear();
            forceSend = true;
        }

        // ---------------- Bucle ----------------

        internal void Tick(float dt, float intensity, bool muted, bool triggersEnabled, bool lightEnabled)
        {
            if (backend == null || !pad.added) return;

            float now = Time.unscaledTime;
            float keepLow = 1f, keepHigh = 1f;   // Π(1 - v)
            float lowHzSum = 0f, lowHzWeight = 0f, highHzSum = 0f, highHzWeight = 0f;

            // Efectos puntuales.
            for (int i = voices.Count - 1; i >= 0; i--)
            {
                Voice v = voices[i];
                float t = now - v.start;
                bool alive = false;
                foreach (HapticEnvelope e in v.cue.layers)
                {
                    float g = e.Gain(t, v.seed);
                    if (g < 0f) continue;
                    alive = true;
                    if (g <= 0f) continue;
                    float l = e.low * g * v.strength;
                    float h = e.high * g * v.strength;
                    Pan(ref l, ref h, v.pan);
                    Accumulate(ref keepLow, ref keepHigh, l, h);
                    if (e.lowHz > 0f) { lowHzSum += e.lowHz * l; lowHzWeight += l; }
                    if (e.highHz > 0f) { highHzSum += e.highHz * h; highHzWeight += h; }
                }
                if (!alive) voices.RemoveAt(i);
            }

            // Capas continuas.
            foreach (KeyValuePair<object, Layer> pair in layers)
            {
                Layer layer = pair.Value;
                float k = layer.fade <= 0f ? 1f : 1f - Mathf.Exp(-layer.fade * dt);
                layer.low = Mathf.Lerp(layer.low, layer.targetLow, k);
                layer.high = Mathf.Lerp(layer.high, layer.targetHigh, k);
                if (layer.targetLow <= 0f && layer.targetHigh <= 0f && layer.low < 0.003f && layer.high < 0.003f)
                {
                    deadLayers.Add(pair.Key);
                    continue;
                }

                float gain = 1f;
                if (layer.pulseHz > 0f && Mathf.Repeat(now * layer.pulseHz + layer.seed, 1f) > layer.pulseDuty) gain = 0f;
                if (layer.jitter > 0f) gain *= 1f - layer.jitter * Mathf.PerlinNoise(layer.seed * 13.1f, now * 37f);
                float l = layer.low * gain, h = layer.high * gain;
                Accumulate(ref keepLow, ref keepHigh, l, h);
                if (layer.lowHz > 0f) { lowHzSum += layer.lowHz * l; lowHzWeight += l; }
                if (layer.highHz > 0f) { highHzSum += layer.highHz * h; highHzWeight += h; }
            }
            foreach (object key in deadLayers) layers.Remove(key);
            deadLayers.Clear();

            CurrentLow = 1f - keepLow;
            CurrentHigh = 1f - keepHigh;

            HapticFrame frame = default;
            if (!muted)
            {
                frame.low = Mathf.Clamp01(CurrentLow * intensity);
                frame.high = Mathf.Clamp01(CurrentHigh * intensity);
            }
            frame.lowHz = lowHzWeight > 0.001f ? lowHzSum / lowHzWeight : 0f;
            frame.highHz = highHzWeight > 0.001f ? highHzSum / highHzWeight : 0f;
            frame.left = !muted && triggersEnabled ? Top(leftTriggers) : TriggerEffect.Off;
            frame.right = !muted && triggersEnabled ? Top(rightTriggers) : TriggerEffect.Off;

            if (lightEnabled && baseLight.HasValue)
            {
                Color c = baseLight.Value;
                float flashT = flashDuration > 0f ? (now - flashStart) / flashDuration : 1f;
                if (flashT < 1f) c = Color.Lerp(flashColor, c, flashT * flashT);
                frame.hasLight = true;
                frame.light = c;
            }
            frame.playerLeds = playerLeds;

            Push(frame, now);
        }

        void Push(in HapticFrame frame, float now)
        {
            bool changed = !hasSent || forceSend || Differs(frame, lastSent);
            bool keepAlive = backend.KeepAlive > 0f && (frame.low > 0f || frame.high > 0f) && now - lastSendTime >= backend.KeepAlive;
            if (!changed && !keepAlive) return;
            if (now - lastSendTime < backend.MinInterval && !forceSend) return;

            if (backend.Send(frame))
            {
                lastSent = frame;
                hasSent = true;
                forceSend = false;
                lastSendTime = now;
            }
            else if (IsBroken(backend))
            {
                // El mando no acepta informes propios en esta plataforma: rumble básico de Unity.
                Debug.LogWarning($"Haptics: {backend.Name} no acepta informes HID; uso la vibración básica de Unity.");
                backend = new GenericBackend(pad);
                forceSend = true;
            }
        }

        static bool IsBroken(HapticBackend b) => b switch
        {
            DualSenseBackend ds => ds.IsBroken,
            DualShock4Backend ds4 => ds4.IsBroken,
            SwitchProBackend sw => sw.IsBroken,
            _ => false,
        };

        static bool Differs(in HapticFrame a, in HapticFrame b)
        {
            const float eps = 1f / 255f;
            return Mathf.Abs(a.low - b.low) > eps || Mathf.Abs(a.high - b.high) > eps ||
                   Mathf.Abs(a.lowHz - b.lowHz) > 4f || Mathf.Abs(a.highHz - b.highHz) > 4f ||
                   !a.left.Equals(b.left) || !a.right.Equals(b.right) ||
                   a.hasLight != b.hasLight || !a.light.Equals(b.light) || a.playerLeds != b.playerLeds;
        }

        static TriggerEffect Top(List<TriggerRequest> list)
        {
            if (list.Count == 0) return TriggerEffect.Off;
            TriggerRequest best = list[0];
            for (int i = 1; i < list.Count; i++)
                if (list[i].priority > best.priority) best = list[i];
            return best.effect;
        }

        // Panorama: la parte grave vive en la empuñadura izquierda y la aguda en la derecha, así que "mover" un
        // efecto a un lado es pasar energía de un motor al otro.
        static void Pan(ref float low, ref float high, float pan)
        {
            if (pan == 0f) return;
            float k = Mathf.Abs(pan) * 0.7f;
            if (pan > 0f)
            {
                high += low * k;
                low *= 1f - k;
            }
            else
            {
                low += high * k;
                high *= 1f - k;
            }
        }

        static void Accumulate(ref float keepLow, ref float keepHigh, float low, float high)
        {
            keepLow *= 1f - Mathf.Clamp01(low);
            keepHigh *= 1f - Mathf.Clamp01(high);
        }

        internal void Shutdown()
        {
            StopAll();
            if (backend != null && pad.added) backend.Shutdown();
        }
    }
}
