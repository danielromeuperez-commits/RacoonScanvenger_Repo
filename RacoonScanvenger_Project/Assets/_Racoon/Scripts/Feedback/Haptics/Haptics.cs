using System.Collections.Generic;
using Racoon.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Punto de entrada de la vibración. Todo pasa por aquí para que los efectos se MEZCLEN en vez de pisarse
    /// (antes cada script hacía SetMotorSpeeds y el último ganaba).
    ///
    /// Por jugador (lo normal): <c>Haptics.Play(player, HapticPresets.Dash)</c>. Solo hace algo en la máquina de ese
    /// jugador (IsOwner) y si juega con mando: el mando es el que tiene emparejado su PlayerInputHandler.
    ///
    /// Soporta Xbox/XInput y genéricos (motores), DualShock 4 (USB/BT + luz), DualSense (USB/BT + gatillos adaptativos
    /// + luz + LEDs de jugador) y Switch Pro Controller (HD Rumble con frecuencia). Ver <see cref="HapticBackend"/>.
    ///
    /// Ajustes del jugador (PlayerPrefs): <see cref="Intensity"/>, <see cref="TriggersEnabled"/>, <see cref="LightEnabled"/>.
    /// </summary>
    public static class Haptics
    {
        const string IntensityKey = "Racoon.Haptics.Intensity";
        const string TriggersKey = "Racoon.Haptics.Triggers";
        const string LightKey = "Racoon.Haptics.Light";

        static readonly Dictionary<Gamepad, HapticDevice> devices = new();
        static readonly Dictionary<object, HapticDevice> continuousOwners = new();
        static readonly Dictionary<object, HapticDevice> triggerOwners = new();
        static readonly List<Gamepad> removed = new();
        static Runner runner;

        static float intensity = -1f;
        static int triggers = -1, light = -1;

        /// <summary>Multiplicador global 0-2 (0 = sin vibración). Se guarda.</summary>
        public static float Intensity
        {
            get
            {
                if (intensity < 0f) intensity = PlayerPrefs.GetFloat(IntensityKey, 1f);
                return intensity;
            }
            set
            {
                intensity = Mathf.Clamp(value, 0f, 2f);
                PlayerPrefs.SetFloat(IntensityKey, intensity);
            }
        }

        /// <summary>Gatillos adaptativos del DualSense. Se guarda.</summary>
        public static bool TriggersEnabled
        {
            get
            {
                if (triggers < 0) triggers = PlayerPrefs.GetInt(TriggersKey, 1);
                return triggers != 0;
            }
            set
            {
                triggers = value ? 1 : 0;
                PlayerPrefs.SetInt(TriggersKey, triggers);
            }
        }

        /// <summary>Barra de luz con el color del jugador (DualSense/DualShock 4). Se guarda.</summary>
        public static bool LightEnabled
        {
            get
            {
                if (light < 0) light = PlayerPrefs.GetInt(LightKey, 1);
                return light != 0;
            }
            set
            {
                light = value ? 1 : 0;
                PlayerPrefs.SetInt(LightKey, light);
            }
        }

        /// <summary>Escala de las llamadas simples Rumble(low, high, duración) que hacen los objetos.</summary>
        public static float LegacyGain = 0.6f;

        /// <summary>Sin foco, el mando no vibra (y los gatillos se liberan).</summary>
        public static bool MuteWhenUnfocused = true;

        /// <summary>Pausa global (p. ej. menú de pausa o pantalla de carga).</summary>
        public static bool Paused;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            devices.Clear();
            continuousOwners.Clear();
            triggerOwners.Clear();
            runner = null;
            intensity = -1f;
            triggers = light = -1;
            Paused = false;
        }

        // ---------------- Dispositivos ----------------

        /// <summary>Mezclador del mando de este jugador, o null si no es el local o no juega con mando.</summary>
        public static HapticDevice For(PlayerController player)
        {
            if (player == null || !player.IsSpawned || !player.IsOwner) return null;
            return player.InputHandler != null ? For(player.InputHandler.PairedDevice as Gamepad) : null;
        }

        public static HapticDevice For(Gamepad pad)
        {
            if (pad == null || !pad.added || !Application.isPlaying) return null;
            EnsureRunner();
            if (!devices.TryGetValue(pad, out HapticDevice device))
            {
                device = new HapticDevice(pad);
                devices.Add(pad, device);
            }
            return device;
        }

        // ---------------- Efectos puntuales ----------------

        /// <param name="pan">-1 = hacia la izquierda del mando, 1 = derecha.</param>
        public static void Play(PlayerController player, HapticCue cue, float strength = 1f, float pan = 0f) =>
            For(player)?.Play(cue, strength, pan);

        public static void Play(Gamepad pad, HapticCue cue, float strength = 1f, float pan = 0f) =>
            For(pad)?.Play(cue, strength, pan);

        /// <summary>Vibración simple (compatibilidad con el antiguo SetMotorSpeeds + duración).</summary>
        public static void Rumble(PlayerController player, float low, float high, float duration) =>
            Play(player, Simple(low, high, duration));

        public static void Rumble(Gamepad pad, float low, float high, float duration) =>
            Play(pad, Simple(low, high, duration));

        static HapticCue Simple(float low, float high, float duration)
        {
            duration = Mathf.Max(0.02f, duration);
            // Los valores antiguos (pensados para un SetMotorSpeeds plano) se bajan un poco y se les da forma:
            // ataque seco y caída rápida en vez de una meseta, que es lo que hacía que todo se sintiera igual.
            low *= LegacyGain;
            high *= LegacyGain;
            return new HapticCue("Rumble", new HapticEnvelope(low, high, 0.002f, duration * 0.35f, duration * 0.65f + 0.03f, 2.2f));
        }

        // ---------------- Capas continuas ----------------

        /// <summary>
        /// Capa continua (correr, cansancio, objeto que vibra...). Llamar cada frame o al cambiar; con 0/0 se apaga
        /// suave. La clave identifica la capa: si el jugador cambia de mando, se mueve sola al nuevo.
        /// </summary>
        public static void SetContinuous(PlayerController player, object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f)
        {
            HapticDevice device = For(player);
            MoveOwner(continuousOwners, key, device, false);
            device?.SetContinuous(key, low, high, fade, pulseHz, pulseDuty, jitter, lowHz, highHz);
        }

        public static void SetContinuous(Gamepad pad, object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f)
        {
            HapticDevice device = For(pad);
            MoveOwner(continuousOwners, key, device, false);
            device?.SetContinuous(key, low, high, fade, pulseHz, pulseDuty, jitter, lowHz, highHz);
        }

        public static void ClearContinuous(object key, bool immediate = false)
        {
            if (key == null || !continuousOwners.TryGetValue(key, out HapticDevice device)) return;
            device.ClearContinuous(key, immediate);
            if (immediate) continuousOwners.Remove(key);
        }

        // ---------------- Gatillos (DualSense) ----------------

        public static void SetTrigger(PlayerController player, TriggerSide side, object owner, TriggerEffect effect, int priority = 0)
        {
            HapticDevice device = For(player);
            MoveOwner(triggerOwners, owner, device, true);
            device?.SetTrigger(side, owner, effect, priority);
        }

        public static void ClearTrigger(object owner)
        {
            if (owner == null || !triggerOwners.TryGetValue(owner, out HapticDevice device)) return;
            device.ClearTrigger(owner);
            triggerOwners.Remove(owner);
        }

        // ---------------- Luz ----------------

        public static void SetLight(PlayerController player, Color? color) => For(player)?.SetLight(color);
        public static void FlashLight(PlayerController player, Color color, float duration) => For(player)?.FlashLight(color, duration);

        // ---------------- General ----------------

        /// <summary>Para todo en todos los mandos (motores a 0, gatillos libres).</summary>
        public static void StopAll()
        {
            foreach (HapticDevice device in devices.Values) device.StopAll();
            continuousOwners.Clear();
            triggerOwners.Clear();
        }

        // Si el jugador cambia de mando, la capa/gatillo se quita del mando anterior.
        static void MoveOwner(Dictionary<object, HapticDevice> owners, object key, HapticDevice device, bool trigger)
        {
            if (key == null) return;
            if (owners.TryGetValue(key, out HapticDevice previous) && previous != device)
            {
                if (trigger) previous.ClearTrigger(key);
                else previous.ClearContinuous(key, true);
            }
            if (device != null) owners[key] = device;
            else owners.Remove(key);
        }

        static void EnsureRunner()
        {
            if (runner != null) return;
            var go = new GameObject("Haptics") { hideFlags = HideFlags.HideAndDontSave };
            Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<Runner>();
        }

        static void Tick()
        {
            float dt = Time.unscaledDeltaTime;
            bool muted = Paused || (MuteWhenUnfocused && !Application.isFocused);
            float gain = Intensity;
            bool trig = TriggersEnabled;
            bool lightOn = LightEnabled;

            foreach (KeyValuePair<Gamepad, HapticDevice> pair in devices)
            {
                if (!pair.Key.added)
                {
                    removed.Add(pair.Key);
                    continue;
                }
                pair.Value.Tick(dt, gain, muted || gain <= 0f, trig, lightOn);
            }

            if (removed.Count == 0) return;
            foreach (Gamepad pad in removed)
            {
                HapticDevice device = devices[pad];
                devices.Remove(pad);
                RemoveValue(continuousOwners, device);
                RemoveValue(triggerOwners, device);
            }
            removed.Clear();
        }

        static readonly List<object> keysToRemove = new();

        static void RemoveValue(Dictionary<object, HapticDevice> owners, HapticDevice device)
        {
            foreach (KeyValuePair<object, HapticDevice> pair in owners)
                if (pair.Value == device) keysToRemove.Add(pair.Key);
            foreach (object key in keysToRemove) owners.Remove(key);
            keysToRemove.Clear();
        }

        static void ShutdownAll()
        {
            foreach (HapticDevice device in devices.Values) device.Shutdown();
        }

        sealed class Runner : MonoBehaviour
        {
            void Update() => Tick();

            // Muy importante en el DualSense: si no se liberan, los gatillos se quedan duros al cerrar el juego.
            void OnApplicationQuit() => ShutdownAll();
            void OnDisable() => ShutdownAll();
        }
    }
}
