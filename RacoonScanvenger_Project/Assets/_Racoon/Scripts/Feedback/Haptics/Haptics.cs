using System.Collections.Generic;
using Racoon.Player;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Racoon.Feedback.Vibration
{
    /// <summary>
    /// Punto de entrada de la vibración. Todo pasa por aquí para que los efectos se MEZCLEN en vez de pisarse
    /// (antes cada script hacía SetMotorSpeeds y el último ganaba).
    ///
    /// Por jugador (lo normal): <c>Haptics.Play(player, HapticPresets.Dash)</c>. Solo hace algo en la máquina de ese
    /// jugador (IsOwner) y si juega con mando: el mando es el que tiene emparejado su PlayerInputHandler.
    /// Para todos los jugadores de esta máquina a la vez (cuenta atrás, anuncios...): <see cref="PlayLocalHumans"/>.
    /// Para algo que pasa en el mundo (explosión, nube...): <see cref="PlayNear"/>, que lo atenúa con la distancia.
    /// Interfaz (sin jugador): <see cref="PlayMenu"/>.
    ///
    /// Soporta Xbox/XInput y genéricos (motores), DualShock 4 (USB/BT + luz), DualSense (USB/BT + gatillos adaptativos
    /// + luz + LEDs de jugador) y Switch Pro Controller (HD Rumble con frecuencia). Ver <see cref="HapticBackend"/>.
    ///
    /// Ajustes del jugador (PlayerPrefs): <see cref="Intensity"/>, <see cref="TriggersEnabled"/>, <see cref="LightEnabled"/>,
    /// <see cref="MenusEnabled"/>.
    /// </summary>
    public static class Haptics
    {
        const string IntensityKey = "Racoon.Haptics.Intensity";
        const string TriggersKey = "Racoon.Haptics.Triggers";
        const string LightKey = "Racoon.Haptics.Light";
        const string MenusKey = "Racoon.Haptics.Menus";

        static readonly Dictionary<Gamepad, HapticDevice> devices = new();
        static readonly Dictionary<object, HapticDevice> continuousOwners = new();
        static readonly Dictionary<object, HapticDevice> triggerOwners = new();
        static readonly HashSet<object> muters = new();
        static readonly List<Gamepad> removed = new();
        static Runner runner;
        static bool paused;

        static float intensity = -1f;
        static int triggers = -1, light = -1, menus = -1;
        static float audioLatency = -1f;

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

        /// <summary>Toques suaves al moverse por los menús. Se guarda (activado por defecto).</summary>
        public static bool MenusEnabled
        {
            get
            {
                if (menus < 0) menus = PlayerPrefs.GetInt(MenusKey, 1);
                return menus != 0;
            }
            set
            {
                menus = value ? 1 : 0;
                PlayerPrefs.SetInt(MenusKey, menus);
            }
        }

        /// <summary>Escala de las llamadas simples Rumble(low, high, duración) que hacen los objetos.</summary>
        public static float LegacyGain = 0.6f;

        /// <summary>Sin foco, el mando no vibra (y los gatillos se liberan).</summary>
        public static bool MuteWhenUnfocused = true;

        /// <summary>
        /// Ajuste fino de la sincronía con el audio (segundos, + = la vibración llega más tarde). Por defecto 0: ya se
        /// compensa la latencia del audio y la del mando.
        /// </summary>
        public static float SyncOffset = 0f;

        /// <summary>
        /// Lo que tarda el audio de Unity en sonar desde que se pide (búfer DSP). La vibración espera esto (menos lo que
        /// tarda el mando) para llegar a la vez que el sonido.
        /// </summary>
        public static float AudioLatency
        {
            get
            {
                if (audioLatency < 0f)
                {
                    AudioSettings.GetDSPBufferSize(out int bufferLength, out _);
                    int rate = AudioSettings.outputSampleRate > 0 ? AudioSettings.outputSampleRate : 48000;
                    // En la práctica suena con ~2 búferes de retraso.
                    audioLatency = Mathf.Clamp(bufferLength * 2f / rate, 0f, 0.1f);
                }
                return audioLatency;
            }
        }

        /// <summary>
        /// Menú de pausa: se corta todo lo del juego (efectos, capas y gatillos de los jugadores) pero los menús
        /// siguen vibrando al navegar. Al quitar la pausa, las capas continuas vuelven solas (se piden cada frame).
        /// </summary>
        public static bool Paused
        {
            get => paused;
            set
            {
                if (paused == value) return;
                paused = value;
                if (value) StopAll();
            }
        }

        /// <summary>Calla todos los mandos mientras alguna clave lo pida (pausa, cargas, transiciones...).</summary>
        public static void SetMuted(object key, bool muted)
        {
            if (key == null) return;
            if (muted) muters.Add(key);
            else muters.Remove(key);
        }

        public static bool IsMuted => muters.Count > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            devices.Clear();
            continuousOwners.Clear();
            triggerOwners.Clear();
            muters.Clear();
            runner = null;
            paused = false;
            intensity = -1f;
            triggers = light = menus = -1;
            audioLatency = -1f;
            lastExplicitMenuFrame = -1;
        }

        // ---------------- Dispositivos ----------------

        /// <summary>Mezclador del mando de este jugador, o null si no es el local, no juega con mando o está en pausa.</summary>
        public static HapticDevice For(PlayerController player)
        {
            if (paused || player == null || !player.IsSpawned || !player.IsOwner) return null;
            PlayerInputHandler input = player.InputHandler;
            if (input == null || input.IsAI) return null;
            if (input.PairedDevice is Gamepad paired) return For(paired);
            // Modo "todos los dispositivos" (un solo jugador en esta máquina): no hay mando emparejado, así que vibra
            // el último mando usado. Con teclado o con varios jugadores locales, nada (no sabríamos de quién es).
            if (input.PairedDevice == null && !PlayerController.HasSeveralLocalHumans)
                return For(InputDeviceTracker.LastUsedDevice as Gamepad ?? Gamepad.current);
            return null;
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
        /// <param name="sync">false = no esperar al audio (efecto sin sonido propio).</param>
        public static void Play(PlayerController player, HapticCue cue, float strength = 1f, float pan = 0f, bool sync = true) =>
            For(player)?.Play(cue, strength, pan, sync);

        public static void Play(Gamepad pad, HapticCue cue, float strength = 1f, float pan = 0f, bool sync = true) =>
            For(pad)?.Play(cue, strength, pan, sync);

        /// <summary>A todas las personas que juegan en esta máquina (cada una en su mando).</summary>
        public static void PlayLocalHumans(HapticCue cue, float strength = 1f, float pan = 0f)
        {
            foreach (PlayerController player in PlayerController.LocalPlayers)
                if (player != null && player.IsLocalHuman) Play(player, cue, strength, pan);
        }

        /// <summary>
        /// Algo que pasa en el mundo en <paramref name="position"/>: lo notan las personas de esta máquina que estén
        /// a menos de <paramref name="radius"/> metros, más flojo cuanto más lejos y hacia el lado en que queda.
        /// </summary>
        public static void PlayNear(Vector3 position, HapticCue cue, float radius, float strength = 1f,
            PlayerController except = null)
        {
            if (radius <= 0f) return;
            foreach (PlayerController player in PlayerController.LocalPlayers)
            {
                if (player == null || player == except || !player.IsLocalHuman) continue;
                Vector3 d = position - player.transform.position;
                d.y = 0f;
                float distance = d.magnitude;
                if (distance > radius) continue;
                float k = 1f - distance / radius;
                Play(player, cue, strength * k * k, PanFrom(player.transform, position));
            }
        }

        /// <summary>-1 = a la izquierda en pantalla, 1 = a la derecha (respecto a la cámara).</summary>
        public static float PanFrom(Transform from, Vector3 worldPoint)
        {
            if (from == null) return 0f;
            Camera cam = Camera.main;
            Vector3 right = cam != null ? cam.transform.right : from.right;
            right.y = 0f;
            Vector3 dir = worldPoint - from.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f || right.sqrMagnitude < 0.0001f) return 0f;
            return Mathf.Clamp(Vector3.Dot(dir.normalized, right.normalized), -1f, 1f);
        }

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

        // ---------------- Interfaz ----------------

        static int lastExplicitMenuFrame = -1;

        /// <summary>
        /// Efecto de interfaz en un mando concreto (o en el último usado). Respeta <see cref="MenusEnabled"/> y evita que
        /// el aviso automático de los menús suene otra vez en el mismo frame.
        /// </summary>
        public static void PlayMenu(Gamepad pad, HapticCue cue, float strength = 1f)
        {
            lastExplicitMenuFrame = Time.frameCount;
            if (!MenusEnabled) return;
            Play(pad ?? Gamepad.current, cue, strength, 0f, false);
        }

        // Toques automáticos de los menús (cualquier menú de Unity UI): solo confirmar y volver (moverse por los botones no vibra).
        // Solo con mando y solo cuando hay un elemento de interfaz seleccionado.
        static void UpdateMenus()
        {
            EventSystem system = EventSystem.current;
            GameObject selected = system != null ? system.currentSelectedGameObject : null;
            if (selected != null && !selected.activeInHierarchy) selected = null;
            Gamepad pad = Gamepad.current;

            // Jugando (alguien de esta máquina con el control activo) no hay menú: Sur es Interactuar, no «aceptar».
            if (SomeoneIsPlaying()) return;

            bool explicitThisFrame = lastExplicitMenuFrame == Time.frameCount;
            if (selected == null || pad == null || !pad.added || explicitThisFrame || !MenusEnabled) return;
            if (pad.buttonSouth.wasPressedThisFrame && selected.TryGetComponent(out Selectable selectable) && selectable.IsInteractable())
                Play(pad, HapticPresets.MenuConfirm, 1f, 0f, false);
            else if (pad.buttonEast.wasPressedThisFrame)
                Play(pad, HapticPresets.MenuBack, 1f, 0f, false);
        }

        static bool SomeoneIsPlaying()
        {
            if (paused) return false;
            foreach (PlayerController player in PlayerController.LocalPlayers)
                if (player != null && player.IsLocalHuman && player.InputHandler != null && player.InputHandler.IsInputEnabled)
                    return true;
            return false;
        }

        // ---------------- Capas continuas ----------------

        /// <summary>
        /// Capa continua (correr, cansancio, objeto que vibra...). Llamar cada frame o al cambiar; con 0/0 se apaga
        /// suave. La clave identifica la capa: si el jugador cambia de mando, se mueve sola al nuevo.
        /// <paramref name="intense"/>: agobia a propósito (no la baja el confort del mezclador).
        /// </summary>
        public static void SetContinuous(PlayerController player, object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f,
            bool intense = false)
        {
            HapticDevice device = For(player);
            MoveOwner(continuousOwners, key, device, false);
            device?.SetContinuous(key, low, high, fade, pulseHz, pulseDuty, jitter, lowHz, highHz, intense);
        }

        public static void SetContinuous(Gamepad pad, object key, float low, float high, float fade = 10f,
            float pulseHz = 0f, float pulseDuty = 0.5f, float jitter = 0f, float lowHz = 0f, float highHz = 0f,
            bool intense = false)
        {
            HapticDevice device = For(pad);
            MoveOwner(continuousOwners, key, device, false);
            device?.SetContinuous(key, low, high, fade, pulseHz, pulseDuty, jitter, lowHz, highHz, intense);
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

        /// <summary>Pulso de gatillo suelto (DualSense; en los demás, un toque de motor equivalente).</summary>
        public static void PulseTrigger(PlayerController player, TriggerTarget target, TriggerEffect effect, float duration, float strength = 1f) =>
            For(player)?.PulseTrigger(target, effect, duration, strength);

        /// <summary>DualSense: el LED del micro parpadea un rato (aviso).</summary>
        public static void FlashMicLed(PlayerController player, float duration) => For(player)?.FlashMicLed(duration);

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

        // Se crea al arrancar (no al primer efecto) para que los menús vibren desde el principio.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (!Application.isPlaying) return;
            EnsureRunner();
            // Una escena nueva nunca empieza en pausa (por si se salió del menú de pausa sin quitarla).
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            if (mode == UnityEngine.SceneManagement.LoadSceneMode.Single) paused = false;
        }

        static void Tick()
        {
            float dt = Time.unscaledDeltaTime;
            bool muted = muters.Count > 0 || (MuteWhenUnfocused && !Application.isFocused);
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

        // Al final del frame (después de todos los LateUpdate): lo que se pida en este frame sale en este mismo frame,
        // a la vez que la imagen y el sonido, y no uno después.
        [DefaultExecutionOrder(32000)]
        sealed class Runner : MonoBehaviour
        {
            void LateUpdate()
            {
                UpdateMenus();
                Tick();
            }

            // Muy importante en el DualSense: si no se liberan, los gatillos se quedan duros al cerrar el juego.
            void OnApplicationQuit() => ShutdownAll();
            void OnDisable() => ShutdownAll();
        }
    }
}
