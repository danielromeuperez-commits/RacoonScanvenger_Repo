using Racoon.Feedback.Vibration;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Vibración del "último mando usado" (menús, cosas sin jugador). Para gameplay usa PlayerRumble / Haptics con el
/// jugador, que vibra el mando correcto. Ahora pasa por <see cref="Haptics"/> (mezcla, DualSense por Bluetooth...).
/// </summary>
public class VibrationManager : MonoBehaviour
{
    public static VibrationManager Instance;

    private void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
        }
        else
        {
            Destroy(gameObject);
        }
    }

    static Gamepad Target => Gamepad.current ?? (Gamepad.all.Count > 0 ? Gamepad.all[0] : null);

    public void Rumble(float lowFrequency, float highFrequency, float duration)
    {
        Gamepad gamepad = Target;
        if (gamepad != null) Haptics.Rumble(gamepad, lowFrequency, highFrequency, duration);
    }

    public void StopRumble()
    {
        foreach (Gamepad pad in Gamepad.all)
            Haptics.For(pad)?.StopAll();
    }
}
