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
    ///
    /// Mezcla, como en el audio:
    ///  - Sincronía: los efectos puntuales esperan lo que tarda en salir el sonido (menos lo que tarda el propio
    ///    mando), para que golpe, sonido e imagen lleguen juntos (<see cref="Haptics.AudioLatency"/>).
    ///  - Ducking: un impacto fuerte baja un instante las capas continuas (zumbidos, latido...) para que destaque.
    ///  - Confort: si las capas continuas llevan rato muy altas, se van bajando solas, salvo las marcadas como
    ///    "intensas" (el despertador o la mecha al final, que agobian a propósito).
    ///  - Limitador suave: por encima del 80 % se comprime en vez de recortar.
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
            public bool intense;
            public float seed;
        }

        struct TriggerRequest
        {
            public object owner;
            public int priority;
            public TriggerEffect effect;
        }

        // Pulso de gatillo de un efecto puntual: manda sobre los estados mientras dura.
        struct TimedTrigger
        {
            public TriggerSide side;
            public TriggerEffect effect;
            public float start, end;
        }

        // Los pulsos de gatillo ganan a todo lo que se pide por estado (pedal, bloqueo...).
        const int PulsePriority = 1000;

        // Ducking: a partir de este pico, un efecto puntual "tapa" las capas continuas.
        const float DuckThreshold = 0.42f;
        const float DuckDepth = 0.45f;       // las capas bajan a este nivel...
        const float DuckHold = 0.12f;        // ...lo que dura el golpe...
        const float DuckRecovery = 3.5f;     // ...y vuelven a esta velocidad (por segundo).
        // Confort: nivel sostenido de las capas continuas a partir del cual se empiezan a bajar.
        const float ComfortLevel = 0.5f;
        const float ComfortTime = 1.5f;
        // Limitador.
        const float Knee = 0.8f;

        public readonly Gamepad pad;
        HapticBackend backend;

        readonly List<Voice> voices = new();
        readonly Dictionary<object, Layer> layers = new();
        readonly List<object> deadLayers = new();
        readonly List<TriggerRequest> leftTriggers = new();
        readonly List<TriggerRequest> rightTriggers = new();
        readonly List<TimedTrigger> timedTriggers = new();

        Color? baseLight;
        Color flashColor;
        float flashStart, flashDuration;
        byte playerLeds;
        bool hasPlayerLeds;
        byte ledFlashMask;
        float ledFlashUntil;
        byte micLed;
        float micFlashUntil;

        float duck = 1f, duckHoldUntil;
        float sustained;
        float lastTickTime;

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

        /// <summary>Retraso que se aplica a los efectos puntuales para que lleguen a la vez que su sonido.</summary>
        public float SyncDelay => backend == null ? 0f : Mathf.Clamp(Haptics.AudioLatency - backend.Latency + Haptics.SyncOffset, 0f, 0.08f);

        /// <summary>Mezcla actual (0-1), para depurar o para efectos visuales sincronizados.</summary>
        public float CurrentLow { get; private set; }
        public float CurrentHigh { get; private set; }

        // ---------------- API ----------------

        /// <param name="sync">false = sin esperar al audio (efectos sin sonido, como el R2 o la interfaz muda).</param>
        public void Play(HapticCue cue, float strength = 1f, float pan = 0f, bool sync = true)
        {
            if (cue == null || cue.layers == null) return;
            strength *= cue.gain;
            if (strength <= 0f) return;
            // Tope de voces: si hay demasiadas, fuera la más vieja.
            if (voices.Count >= 32) voices.RemoveAt(0);
            float start = Time.unscaledTime + (sync ? SyncDelay : 0f);
            voices.Add(new Voice
            {
                cue = cue,
                start = start,
                strength = strength,
                pan = Mathf.Clamp(pan, -1f, 1f),
                seed = Random.value * 10f,
            });

            // Un impacto de verdad tapa un instante lo continuo (como el sidechain de una mezcla).
            float peak = 0f;
            float firstAttack = 0f;
            foreach (HapticEnvelope e in cue.layers)
            {
                float p = Mathf.Max(e.low, e.high) * strength;
                if (p > peak)
                {
                    peak = p;
                    firstAttack = e.delay + e.attack;
                }
            }
            if (peak >= DuckThreshold)
            {
                duck = Mathf.Min(duck, Mathf.Lerp(1f, DuckDepth, Mathf.InverseLerp(DuckThreshold, 0.9f, peak)));
                duckHoldUntil = Mathf.Max(duckHoldUntil, start + firstAttack + DuckHold);
            }

            if (cue.triggers != null) PlayTriggers(cue.triggers, start, strength, pan);
        }

        // Gatillos del efecto. DualSense: el efecto real en L2/R2. Resto: un toque de motor equivalente (en el lado
        // del gatillo) para que la acción se refuerce igual, aunque sin la sensación en el dedo.
        void PlayTriggers(TriggerPulse[] pulses, float start, float strength, float pan)
        {
            bool real = SupportsTriggers;
            foreach (TriggerPulse p in pulses)
            {
                if (p.duration <= 0f || p.effect.IsOff) continue;
                if (real)
                {
                    // Un efecto flojo (lejano, escalado a poco) no merece tocar los gatillos.
                    if (strength < 0.3f) continue;
                    float s = start + p.delay;
                    if (p.target != TriggerTarget.Right) timedTriggers.Add(new TimedTrigger { side = TriggerSide.Left, effect = p.effect, start = s, end = s + p.duration });
                    if (p.target != TriggerTarget.Left) timedTriggers.Add(new TimedTrigger { side = TriggerSide.Right, effect = p.effect, start = s, end = s + p.duration });
                    continue;
                }

                float amount = (p.fallback >= 0f ? p.fallback : p.effect.RumbleEquivalent * 0.45f) * strength;
                if (amount <= 0.01f) continue;
                // L2 = empuñadura izquierda (grave), R2 = derecha (agudo).
                float low = p.target == TriggerTarget.Right ? amount * 0.4f : amount;
                float high = p.target == TriggerTarget.Left ? amount * 0.4f : amount;
                var env = new HapticEnvelope(low, high, 0.002f, Mathf.Max(0.02f, p.duration * 0.7f), Mathf.Max(0.03f, p.duration * 0.3f), 2f, p.delay);
                if (voices.Count >= 32) voices.RemoveAt(0);
                voices.Add(new Voice { cue = new HapticCue("TriggerFallback", env), start = start, strength = 1f, pan = pan, seed = Random.value * 10f });
            }
            if (timedTriggers.Count > 24) timedTriggers.RemoveRange(0, timedTriggers.Count - 24);
        }

        /// <summary>Pulso de gatillo suelto (sin motores), con la misma réplica en mandos sin gatillos.</summary>
        public void PulseTrigger(TriggerTarget target, TriggerEffect effect, float duration, float strength = 1f, bool sync = false) =>
            PlayTriggers(new[] { new TriggerPulse(target, effect, duration) }, Time.unscaledTime + (sync ? SyncDelay : 0f), strength, 0f);

        /// <param name="intense">Agobia a propósito: no lo baja el confort (despertador, mecha al final).</param>
        public void SetContinuous(object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f,
            bool intense = false)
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
            layer.intense = intense;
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
            flashStart = Time.unscaledTime + SyncDelay;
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
            hasPlayerLeds = playerLeds != 0;
        }

        /// <summary>DualSense: los 5 LEDs bajo el touchpad como barra (0-1), llenándose del centro hacia fuera.</summary>
        public void SetPlayerLedLevel(float level)
        {
            int n = Mathf.Clamp(Mathf.CeilToInt(Mathf.Clamp01(level) * 5f - 0.001f), 0, 5);
            playerLeds = n switch { 0 => 0x00, 1 => 0x04, 2 => 0x0C, 3 => 0x0E, 4 => 0x1E, _ => 0x1F };
            hasPlayerLeds = true;
        }

        /// <summary>DualSense: destello de los LEDs de jugador (máscara de 5 bits) durante unos segundos.</summary>
        public void FlashPlayerLeds(byte mask, float duration)
        {
            ledFlashMask = (byte)(mask & 0x1F);
            ledFlashUntil = Time.unscaledTime + duration;
        }

        /// <summary>DualSense: LED naranja del botón de micro (0 apagado, 1 encendido, 2 parpadeo).</summary>
        public void SetMicLed(int mode) => micLed = (byte)Mathf.Clamp(mode, 0, 2);

        /// <summary>DualSense: el LED del micro parpadea un rato y vuelve a su estado.</summary>
        public void FlashMicLed(float duration) => micFlashUntil = Time.unscaledTime + duration;

        public void StopAll()
        {
            voices.Clear();
            layers.Clear();
            leftTriggers.Clear();
            rightTriggers.Clear();
            timedTriggers.Clear();
            micLed = 0;
            micFlashUntil = 0f;
            ledFlashUntil = 0f;
            duck = 1f;
            sustained = 0f;
            forceSend = true;
        }

        // ---------------- Bucle ----------------

        internal void Tick(float dt, float intensity, bool muted, bool triggersEnabled, bool lightEnabled)
        {
            if (backend == null || !pad.added) return;

            float now = Time.unscaledTime;
            // A muchos FPS el mando no admite un envío por frame: se espera y el siguiente cubre todo el intervalo
            // (si no, el pico de un golpe corto podía caer justo en un frame que no se enviaba).
            if (hasSent && !forceSend && now - lastSendTime < backend.MinInterval) return;
            // Desde el envío anterior (como mucho 50 ms, por si el juego se ha parado un momento).
            float previousTick = Mathf.Max(lastTickTime, now - 0.05f);
            dt = Mathf.Clamp(now - previousTick, 0f, 0.05f);
            lastTickTime = now;
            float keepLow = 1f, keepHigh = 1f;   // Π(1 - v)
            float lowHzSum = 0f, lowHzWeight = 0f, highHzSum = 0f, highHzWeight = 0f;

            // Efectos puntuales.
            for (int i = voices.Count - 1; i >= 0; i--)
            {
                Voice v = voices[i];
                float t = now - v.start;
                if (t < 0f) continue; // Aún esperando a su sonido.
                float t0 = Mathf.Max(0f, previousTick - v.start);
                bool alive = false;
                foreach (HapticEnvelope e in v.cue.layers)
                {
                    // El pico de lo ocurrido desde el último envío: los golpes cortos no se pierden entre frames.
                    float g = e.PeakGain(t0, t, v.seed);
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

            // Ducking: vuelve poco a poco cuando el golpe ya ha pasado.
            if (now >= duckHoldUntil) duck = Mathf.MoveTowards(duck, 1f, DuckRecovery * dt);

            // Confort: con lo que llevaban las capas el frame anterior (un frame de retraso no se nota).
            bool anyIntense = false;
            foreach (Layer layer in layers.Values)
                if (layer.intense && (layer.targetLow > 0f || layer.targetHigh > 0f)) { anyIntense = true; break; }
            float comfort = !anyIntense && sustained > ComfortLevel ? ComfortLevel / sustained : 1f;

            // Capas continuas.
            float layerKeepLow = 1f, layerKeepHigh = 1f;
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

                float gain = duck * (layer.intense ? 1f : comfort);
                if (layer.pulseHz > 0f && Mathf.Repeat(now * layer.pulseHz + layer.seed, 1f) > layer.pulseDuty) gain = 0f;
                if (layer.jitter > 0f) gain *= 1f - layer.jitter * Mathf.PerlinNoise(layer.seed * 13.1f, now * 37f);
                float l = layer.low * gain, h = layer.high * gain;
                Accumulate(ref keepLow, ref keepHigh, l, h);
                Accumulate(ref layerKeepLow, ref layerKeepHigh, layer.low, layer.high);
                if (layer.lowHz > 0f) { lowHzSum += layer.lowHz * l; lowHzWeight += l; }
                if (layer.highHz > 0f) { highHzSum += layer.highHz * h; highHzWeight += h; }
            }
            foreach (object key in deadLayers) layers.Remove(key);
            deadLayers.Clear();

            float layerEnergy = Mathf.Max(1f - layerKeepLow, 1f - layerKeepHigh);
            sustained = Mathf.Lerp(sustained, layerEnergy, 1f - Mathf.Exp(-dt / ComfortTime));

            CurrentLow = 1f - keepLow;
            CurrentHigh = 1f - keepHigh;

            HapticFrame frame = default;
            if (!muted)
            {
                frame.low = SoftLimit(CurrentLow * intensity);
                frame.high = SoftLimit(CurrentHigh * intensity);
            }
            frame.lowHz = lowHzWeight > 0.001f ? lowHzSum / lowHzWeight : 0f;
            frame.highHz = highHzWeight > 0.001f ? highHzSum / highHzWeight : 0f;
            // Pulsos de gatillo de los efectos (el más reciente activo manda); si no hay, el estado de mayor prioridad.
            TriggerEffect pulseLeft = TriggerEffect.Off, pulseRight = TriggerEffect.Off;
            for (int i = timedTriggers.Count - 1; i >= 0; i--)
            {
                TimedTrigger tt = timedTriggers[i];
                if (now >= tt.end) { timedTriggers.RemoveAt(i); continue; }
                if (now < tt.start) continue;
                if (tt.side == TriggerSide.Left) { if (pulseLeft.IsOff) pulseLeft = tt.effect; }
                else if (pulseRight.IsOff) pulseRight = tt.effect;
            }
            frame.left = !muted && triggersEnabled ? (pulseLeft.IsOff ? Top(leftTriggers) : pulseLeft) : TriggerEffect.Off;
            frame.right = !muted && triggersEnabled ? (pulseRight.IsOff ? Top(rightTriggers) : pulseRight) : TriggerEffect.Off;

            if (lightEnabled && baseLight.HasValue)
            {
                Color c = baseLight.Value;
                float flashT = flashDuration > 0f ? (now - flashStart) / flashDuration : 1f;
                if (flashT >= 0f && flashT < 1f) c = Color.Lerp(flashColor, c, flashT * flashT);
                frame.hasLight = true;
                frame.light = c;
            }
            if (lightEnabled)
            {
                bool ledFlash = now < ledFlashUntil;
                // Destello: alterna la máscara con apagado 6 veces por segundo.
                frame.playerLeds = ledFlash ? (Mathf.Repeat(now * 6f, 1f) < 0.5f ? ledFlashMask : (byte)0) : playerLeds;
                frame.hasPlayerLeds = hasPlayerLeds || ledFlash;
                frame.micLed = now < micFlashUntil ? (byte)2 : micLed;
            }

            Push(frame, now);
        }

        // Por encima de la rodilla se comprime (nunca recorta en seco): 2 golpes fuertes no se "aplastan" en uno.
        static float SoftLimit(float v)
        {
            if (v <= Knee) return Mathf.Max(0f, v);
            float range = 1f - Knee;
            return Knee + range * (1f - Mathf.Exp(-(v - Knee) / range));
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
                   a.hasLight != b.hasLight || !a.light.Equals(b.light) || a.playerLeds != b.playerLeds ||
                   a.hasPlayerLeds != b.hasPlayerLeds || a.micLed != b.micLed;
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
