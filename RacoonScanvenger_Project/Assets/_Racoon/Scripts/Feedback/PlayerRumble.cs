using Racoon.Feedback.Vibration;
using Racoon.Player;

namespace Racoon.Feedback
{
    /// <summary>
    /// Vibración del mando de UN jugador concreto (el dispositivo que tiene emparejado su PlayerInputHandler).
    /// Solo hace algo en la máquina de ese jugador (IsOwner) y si juega con mando.
    /// Ahora es un atajo de <see cref="Haptics"/>: los efectos se mezclan con el resto (pisadas, golpes...) en vez de
    /// pisarse. Para efectos con más forma usa <see cref="Haptics.Play(PlayerController, HapticCue, float, float)"/>.
    /// </summary>
    public static class PlayerRumble
    {
        /// <summary>low = motor grave, high = motor agudo (0-1).</summary>
        public static void Rumble(PlayerController player, float low, float high, float duration)
        {
            if (duration <= 0f) return;
            Haptics.Rumble(player, low, high, duration);
        }

        /// <summary>Efecto con forma (envolventes, texturas, panorama).</summary>
        public static void Play(PlayerController player, HapticCue cue, float strength = 1f, float pan = 0f) =>
            Haptics.Play(player, cue, strength, pan);
    }
}
