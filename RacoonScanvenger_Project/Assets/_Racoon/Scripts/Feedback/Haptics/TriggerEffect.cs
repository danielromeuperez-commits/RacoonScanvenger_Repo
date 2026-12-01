using System;
using UnityEngine;

namespace Racoon.Feedback.Vibration
{
    public enum TriggerSide { Left, Right }

    /// <summary>
    /// Efecto de gatillo adaptativo (DualSense: L2/R2). 11 bytes tal cual los espera el mando.
    /// En los demás mandos no hace nada (no tienen motor en los gatillos).
    ///
    /// Recorrido del gatillo dividido en 10 zonas (0 = suelto, 9 = a fondo). Fuerzas 1-8.
    /// Codificación de los modos "oficiales" de Sony (Feedback 0x21, Weapon 0x25, Vibration 0x26), documentados por
    /// la comunidad (Nielk1, DualSenseX, hid-playstation de Linux).
    /// </summary>
    [Serializable]
    public struct TriggerEffect : IEquatable<TriggerEffect>
    {
        public const int Size = 11;

        // Fijo de 11 bytes sin unsafe.
        public byte b0, b1, b2, b3, b4, b5, b6, b7, b8, b9, b10;

        public static readonly TriggerEffect Off = new() { b0 = 0x05 };

        public bool IsOff => b0 == 0x05 || b0 == 0x00;

        /// <summary>Resistencia continua desde <paramref name="startZone"/> hasta el fondo (pedal / muelle).</summary>
        public static TriggerEffect Feedback(int startZone, int strength)
        {
            strength = Mathf.Clamp(strength, 0, 8);
            if (strength == 0) return Off;
            startZone = Mathf.Clamp(startZone, 0, 9);
            uint force = (uint)((strength - 1) & 0x07);
            uint forceZones = 0;
            ushort activeZones = 0;
            for (int i = startZone; i < 10; i++)
            {
                forceZones |= force << (3 * i);
                activeZones |= (ushort)(1 << i);
            }
            return new TriggerEffect
            {
                b0 = 0x21,
                b1 = (byte)(activeZones & 0xff), b2 = (byte)(activeZones >> 8),
                b3 = (byte)(forceZones & 0xff), b4 = (byte)((forceZones >> 8) & 0xff),
                b5 = (byte)((forceZones >> 16) & 0xff), b6 = (byte)((forceZones >> 24) & 0xff),
            };
        }

        /// <summary>
        /// Resistencia que va creciendo por el recorrido (de <paramref name="fromStrength"/> a <paramref name="toStrength"/>):
        /// cuesta cada vez más apretar, como tirar de algo pesado.
        /// </summary>
        public static TriggerEffect Slope(int startZone, int fromStrength, int toStrength)
        {
            startZone = Mathf.Clamp(startZone, 0, 9);
            fromStrength = Mathf.Clamp(fromStrength, 1, 8);
            toStrength = Mathf.Clamp(toStrength, 1, 8);
            uint forceZones = 0;
            ushort activeZones = 0;
            for (int i = startZone; i < 10; i++)
            {
                float t = startZone >= 9 ? 1f : (i - startZone) / (float)(9 - startZone);
                uint force = (uint)((Mathf.RoundToInt(Mathf.Lerp(fromStrength, toStrength, t)) - 1) & 0x07);
                forceZones |= force << (3 * i);
                activeZones |= (ushort)(1 << i);
            }
            return new TriggerEffect
            {
                b0 = 0x21,
                b1 = (byte)(activeZones & 0xff), b2 = (byte)(activeZones >> 8),
                b3 = (byte)(forceZones & 0xff), b4 = (byte)((forceZones >> 8) & 0xff),
                b5 = (byte)((forceZones >> 16) & 0xff), b6 = (byte)((forceZones >> 24) & 0xff),
            };
        }

        /// <summary>"Gatillo de arma": resistencia entre dos zonas que cede de golpe con un clic (start 2-7, end start+1..8).</summary>
        public static TriggerEffect Weapon(int startZone, int endZone, int strength)
        {
            strength = Mathf.Clamp(strength, 0, 8);
            if (strength == 0) return Off;
            startZone = Mathf.Clamp(startZone, 2, 7);
            endZone = Mathf.Clamp(endZone, startZone + 1, 8);
            ushort zones = (ushort)((1 << startZone) | (1 << endZone));
            return new TriggerEffect
            {
                b0 = 0x25,
                b1 = (byte)(zones & 0xff), b2 = (byte)(zones >> 8),
                b3 = (byte)((strength - 1) & 0x07),
            };
        }

        /// <summary>El gatillo vibra (zumbido) a partir de <paramref name="startZone"/>. Amplitud 1-8, frecuencia 1-255 Hz.</summary>
        public static TriggerEffect Vibration(int startZone, int amplitude, int frequency)
        {
            amplitude = Mathf.Clamp(amplitude, 0, 8);
            frequency = Mathf.Clamp(frequency, 0, 255);
            if (amplitude == 0 || frequency == 0) return Off;
            startZone = Mathf.Clamp(startZone, 0, 9);
            uint amp = (uint)((amplitude - 1) & 0x07);
            uint ampZones = 0;
            ushort activeZones = 0;
            for (int i = startZone; i < 10; i++)
            {
                ampZones |= amp << (3 * i);
                activeZones |= (ushort)(1 << i);
            }
            return new TriggerEffect
            {
                b0 = 0x26,
                b1 = (byte)(activeZones & 0xff), b2 = (byte)(activeZones >> 8),
                b3 = (byte)(ampZones & 0xff), b4 = (byte)((ampZones >> 8) & 0xff),
                b5 = (byte)((ampZones >> 16) & 0xff), b6 = (byte)((ampZones >> 24) & 0xff),
                b9 = (byte)frequency,
            };
        }

        public void CopyTo(Span<byte> dest)
        {
            dest[0] = b0; dest[1] = b1; dest[2] = b2; dest[3] = b3; dest[4] = b4; dest[5] = b5;
            dest[6] = b6; dest[7] = b7; dest[8] = b8; dest[9] = b9; dest[10] = b10;
        }

        public bool Equals(TriggerEffect o) =>
            b0 == o.b0 && b1 == o.b1 && b2 == o.b2 && b3 == o.b3 && b4 == o.b4 && b5 == o.b5 &&
            b6 == o.b6 && b7 == o.b7 && b8 == o.b8 && b9 == o.b9 && b10 == o.b10;

        public override bool Equals(object obj) => obj is TriggerEffect o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(b0, b1, b2, b3, b4, b5, b6, HashCode.Combine(b7, b8, b9, b10));
    }
}
