using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;
using HIDDescriptor = UnityEngine.InputSystem.HID.HID.HIDDeviceDescriptor;

namespace Racoon.Feedback.Vibration
{
    /// <summary>Lo que se manda al mando en un instante: motores, gatillos, luz.</summary>
    public struct HapticFrame
    {
        public float low, high;     // 0-1, ya mezclado y con la intensidad global
        public float lowHz, highHz; // solo HD Rumble (Switch)
        public TriggerEffect left, right;
        public bool hasLight;
        public Color32 light;
        public byte playerLeds;     // DualSense: LEDs de jugador (bits 0-4)
        public bool hasPlayerLeds;  // false = no tocar los LEDs de jugador
        public byte micLed;         // DualSense: LED del micro (0 apagado, 1 encendido, 2 parpadeo)
    }

    /// <summary>
    /// Cómo se habla con cada familia de mando. Los de Sony y Nintendo van por informes HID propios (en vez de
    /// Gamepad.SetMotorSpeeds) porque el Input System de Unity:
    ///  - DualSense: solo vibra por USB (por Bluetooth no calcula el CRC) y no tiene gatillos adaptativos.
    ///  - DualShock 4: por Bluetooth tampoco vibra (manda el informe USB 0x05).
    ///  - Switch Pro Controller: no implementa la vibración.
    /// Xbox (XInput) y el resto: SetMotorSpeeds de siempre.
    /// </summary>
    public abstract class HapticBackend
    {
        public readonly Gamepad pad;
        protected HapticBackend(Gamepad pad) => this.pad = pad;

        public virtual string Name => GetType().Name;
        public virtual bool SupportsTriggers => false;
        public virtual bool SupportsLight => false;
        /// <summary>Hay que reenviar periódicamente aunque no cambie nada (si no, el mando para).</summary>
        public virtual float KeepAlive => 0f;
        /// <summary>Tiempo mínimo entre envíos (no saturar el HID).</summary>
        public virtual float MinInterval => 0.008f;
        /// <summary>
        /// Lo que tarda (aprox.) en notarse en la mano desde que se manda: transporte (USB/Bluetooth) + respuesta del
        /// motor. Se usa para cuadrar la vibración con el sonido (ver Haptics.AudioLatency).
        /// </summary>
        public virtual float Latency => 0.012f;

        /// <summary>Por debajo de esto el motor no se mueve: se remapea para que los toques suaves se noten.</summary>
        protected virtual float LowFloor => 0.04f;
        protected virtual float HighFloor => 0.03f;

        /// <summary>Devuelve false si el mando no ha aceptado el envío (se reintentará).</summary>
        public abstract bool Send(in HapticFrame frame);

        /// <summary>Al salir/desconectar: motores parados, gatillos libres.</summary>
        public virtual void Shutdown()
        {
            HapticFrame off = default;
            off.left = TriggerEffect.Off;
            off.right = TriggerEffect.Off;
            Send(off);
        }

        // Respuesta del motor: lo que está por encima del umbral se manda TAL CUAL (no se comprime: así un 0.1 y un
        // 0.5 se sienten muy distintos). Lo que queda justo por debajo sube al umbral para que el motor arranque, y lo
        // que es casi nada se descarta (mejor no vibrar que un zumbido sordo indistinguible).
        protected float Shape(float v, float floor)
        {
            if (v < floor * 0.5f) return 0f;
            return Mathf.Clamp01(Mathf.Max(floor, v));
        }
        protected byte ToByte(float v, float floor) => (byte)Mathf.RoundToInt(Shape(v, floor) * 255f);

        // ---------------- Fábrica ----------------

        public static HapticBackend Create(Gamepad pad)
        {
            if (pad == null) return null;
            string layout = pad.layout;
            bool hid = pad.description.interfaceName == "HID";
            HIDDescriptor desc = default;
            if (hid)
            {
                try { desc = HIDDescriptor.FromJson(pad.description.capabilities); }
                catch (Exception) { hid = false; }
            }

            if (hid && IsLayout(layout, "DualSenseGamepadHID")) return new DualSenseBackend(pad, desc);
            if (hid && IsLayout(layout, "DualShock4GamepadHID")) return new DualShock4Backend(pad, desc);
            // HD Rumble solo en el Pro Controller original de Nintendo; los de terceros (Hori, PDP...) no vibran así.
            if (hid && IsLayout(layout, "SwitchProControllerHID") && desc.vendorId == 0x057e) return new SwitchProBackend(pad, desc);
            return new GenericBackend(pad);
        }

        static bool IsLayout(string layout, string baseLayout)
        {
            try { return InputSystem.IsFirstLayoutBasedOnSecond(layout, baseLayout); }
            catch (ArgumentException) { return false; }
        }

        // ---------------- Utilidades HID ----------------

        /// <summary>Comando HIDO ('HID Output') de tamaño fijo grande; se usa solo la parte que toca.</summary>
        [StructLayout(LayoutKind.Explicit, Size = Size)]
        protected struct RawHidOutput : IInputDeviceCommandInfo
        {
            public const int MaxReport = 640;
            public const int Size = InputDeviceCommand.BaseCommandSize + MaxReport;
            public static FourCC Type => new('H', 'I', 'D', 'O');
            public FourCC typeStatic => Type;
            [FieldOffset(0)] public InputDeviceCommand baseCommand;
        }

        RawHidOutput command;

        /// <summary>Prepara un informe de <paramref name="size"/> bytes a cero y devuelve dónde escribirlo.</summary>
        protected Span<byte> BeginReport(int size)
        {
            size = Mathf.Clamp(size, 1, RawHidOutput.MaxReport);
            Span<byte> all = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref command, 1));
            all.Clear();
            command.baseCommand = new InputDeviceCommand(RawHidOutput.Type, InputDeviceCommand.BaseCommandSize + size);
            return MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref command, 1)).Slice(InputDeviceCommand.BaseCommandSize, size);
        }

        protected long SendReport() => pad.added ? pad.ExecuteCommand(ref command) : -1;

        protected void ResizeReport(int size) =>
            command.baseCommand = new InputDeviceCommand(RawHidOutput.Type, InputDeviceCommand.BaseCommandSize + Mathf.Clamp(size, 1, RawHidOutput.MaxReport));

        static uint[] crcTable;

        /// <summary>CRC-32 (el de zlib) de [<paramref name="seed"/>, data...]. Lo exigen los informes Bluetooth de Sony.</summary>
        protected static uint Crc32(byte seed, ReadOnlySpan<byte> data)
        {
            if (crcTable == null)
            {
                crcTable = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                    crcTable[i] = c;
                }
            }
            uint crc = 0xFFFFFFFFu;
            crc = crcTable[(crc ^ seed) & 0xFF] ^ (crc >> 8);
            foreach (byte b in data) crc = crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        protected static void WriteCrc(Span<byte> report, int crcOffset)
        {
            uint crc = Crc32(0xA2, report.Slice(0, crcOffset));
            report[crcOffset] = (byte)crc;
            report[crcOffset + 1] = (byte)(crc >> 8);
            report[crcOffset + 2] = (byte)(crc >> 16);
            report[crcOffset + 3] = (byte)(crc >> 24);
        }
    }

    // =====================================================================================================
    // Xbox / genéricos
    // =====================================================================================================

    sealed class GenericBackend : HapticBackend
    {
        public GenericBackend(Gamepad pad) : base(pad) { }
        public override string Name => "Rumble (" + pad.layout + ")";
        // Los motores de Xbox (masa excéntrica) no arrancan con muy poco: se sube el suelo.
        protected override float LowFloor => 0.07f;
        protected override float HighFloor => 0.05f;
        public override float MinInterval => 0.012f;
        // Masa excéntrica: tarda en coger vueltas.
        public override float Latency => 0.025f;

        public override bool Send(in HapticFrame f)
        {
            if (!pad.added) return false;
            pad.SetMotorSpeeds(Shape(f.low, LowFloor), Shape(f.high, HighFloor));
            return true;
        }

        public override void Shutdown()
        {
            if (pad.added) pad.ResetHaptics();
        }
    }

    // =====================================================================================================
    // DualSense (PS5): motores (emulación de rumble en los actuadores de voz), gatillos adaptativos, luz, LEDs
    // =====================================================================================================

    sealed class DualSenseBackend : HapticBackend
    {
        const int UsbReportSize = 48;
        const int BtReportSize = 78;

        readonly bool bluetooth;
        readonly int reportSize;
        byte sequence;
        bool lightSetupDone;
        int failures;
        bool everSucceeded;

        public DualSenseBackend(Gamepad pad, HIDDescriptor desc) : base(pad)
        {
            int size = desc.outputReportSize;
            bluetooth = size > UsbReportSize;
            reportSize = bluetooth ? Mathf.Max(BtReportSize, size) : UsbReportSize;
        }

        public override string Name => bluetooth ? "DualSense (Bluetooth)" : "DualSense (USB)";
        public override bool SupportsTriggers => true;
        public override bool SupportsLight => true;
        // Actuadores de voz: casi instantáneos. Lo que pesa es el transporte.
        public override float Latency => bluetooth ? 0.010f : 0.003f;
        // Los actuadores del DualSense responden incluso con valores muy bajos.
        protected override float LowFloor => 0.02f;
        protected override float HighFloor => 0.02f;

        public override bool Send(in HapticFrame f)
        {
            Span<byte> r = BeginReport(reportSize);
            int c;
            if (bluetooth)
            {
                r[0] = 0x31;
                r[1] = (byte)((sequence++ & 0x0F) << 4);
                r[2] = 0x10;
                c = 3;
            }
            else
            {
                r[0] = 0x02;
                c = 1;
            }

            // valid_flag0: 0x01 vibración compatible + 0x02 selección de hápticos (rumble emulado en los actuadores),
            // 0x04 gatillo derecho, 0x08 gatillo izquierdo.
            r[c + 0] = 0x01 | 0x02 | 0x04 | 0x08;
            // valid_flag1: 0x01 LED del micro, 0x04 barra de luz, 0x10 LEDs de jugador.
            byte flags1 = 0x01;
            if (f.hasLight) flags1 |= 0x04;
            if (f.hasPlayerLeds) flags1 |= 0x10;
            r[c + 1] = flags1;
            r[c + 2] = ToByte(f.high, HighFloor); // actuador derecho
            r[c + 3] = ToByte(f.low, LowFloor);   // actuador izquierdo
            r[c + 8] = f.micLed;                  // LED del botón de micro

            (f.right.IsOff ? TriggerEffect.Off : f.right).CopyTo(r.Slice(c + 10, TriggerEffect.Size));
            (f.left.IsOff ? TriggerEffect.Off : f.left).CopyTo(r.Slice(c + 21, TriggerEffect.Size));

            // valid_flag2: 0x04 vibración compatible v2 (firmware >= 2.24, rumble más fiel), 0x02 setup de la luz
            // (la primera vez apaga el azul por defecto para poder poner el color del jugador).
            byte flags2 = 0x04;
            if (f.hasLight && !lightSetupDone)
            {
                flags2 |= 0x02;
                r[c + 41] = 0x02; // light out
            }
            r[c + 38] = flags2;
            r[c + 42] = 0x00;           // brillo LEDs: alto
            r[c + 43] = f.playerLeds;
            r[c + 44] = f.light.r;
            r[c + 45] = f.light.g;
            r[c + 46] = f.light.b;

            if (bluetooth) WriteCrc(r, 74);

            long result = SendReport();
            if (result < 0 && reportSize != BtReportSize && bluetooth)
            {
                // Algunos backends exigen el tamaño exacto del informe 0x31.
                ResizeReport(BtReportSize);
                result = SendReport();
            }

            if (result >= 0)
            {
                everSucceeded = true;
                failures = 0;
                if (f.hasLight) lightSetupDone = true;
                return true;
            }
            failures++;
            return false;
        }

        /// <summary>Si nunca acepta nuestros informes (otro backend de HID), mejor volver a SetMotorSpeeds.</summary>
        public bool IsBroken => !everSucceeded && failures > 30;
    }

    // =====================================================================================================
    // DualShock 4 (PS4): motores + barra de luz, USB y Bluetooth
    // =====================================================================================================

    sealed class DualShock4Backend : HapticBackend
    {
        const int UsbReportSize = 32;
        const int BtReportSize = 78;

        readonly bool bluetooth;
        readonly int reportSize;
        int failures;
        bool everSucceeded;

        public DualShock4Backend(Gamepad pad, HIDDescriptor desc) : base(pad)
        {
            int size = desc.outputReportSize;
            bluetooth = size > UsbReportSize;
            reportSize = bluetooth ? Mathf.Max(BtReportSize, size) : UsbReportSize;
        }

        public override string Name => bluetooth ? "DualShock 4 (Bluetooth)" : "DualShock 4 (USB)";
        public override bool SupportsLight => true;
        public override float Latency => bluetooth ? 0.022f : 0.016f;
        protected override float LowFloor => 0.06f;
        protected override float HighFloor => 0.04f;

        public override bool Send(in HapticFrame f)
        {
            Span<byte> r = BeginReport(reportSize);
            int o;
            if (bluetooth)
            {
                r[0] = 0x11;
                r[1] = 0xC0; // HID + CRC
                r[3] = (byte)(0x01 | (f.hasLight ? 0x02 : 0));
                o = 6;
            }
            else
            {
                r[0] = 0x05;
                r[1] = (byte)(0x01 | (f.hasLight ? 0x02 : 0));
                o = 4;
            }
            r[o + 0] = ToByte(f.high, HighFloor); // motor ligero (derecha)
            r[o + 1] = ToByte(f.low, LowFloor);   // motor pesado (izquierda)
            r[o + 2] = f.light.r;
            r[o + 3] = f.light.g;
            r[o + 4] = f.light.b;
            if (bluetooth) WriteCrc(r, 74);

            long result = SendReport();
            if (result < 0 && bluetooth && reportSize != BtReportSize)
            {
                ResizeReport(BtReportSize);
                result = SendReport();
            }
            if (result >= 0)
            {
                everSucceeded = true;
                failures = 0;
                return true;
            }
            failures++;
            return false;
        }

        public bool IsBroken => !everSucceeded && failures > 30;
    }

    // =====================================================================================================
    // Switch Pro Controller: HD Rumble (dos actuadores lineales con frecuencia y amplitud por banda)
    // =====================================================================================================

    sealed class SwitchProBackend : HapticBackend
    {
        const float DefaultLowHz = 160f;
        const float DefaultHighHz = 320f;

        int reportSize;
        byte counter;
        bool vibrationEnabled;
        float nextEnableTry;
        int failures;
        bool everSucceeded;

        public SwitchProBackend(Gamepad pad, HIDDescriptor desc) : base(pad)
        {
            reportSize = desc.outputReportSize > 0 ? desc.outputReportSize : 0;
        }

        public override string Name => "Switch Pro (HD Rumble)";
        // El HD Rumble se apaga solo si no recibe datos: se refresca.
        public override float KeepAlive => 0.05f;
        public override float MinInterval => 0.015f;
        public override float Latency => 0.018f;

        public override bool Send(in HapticFrame f)
        {
            if (!vibrationEnabled && Time.unscaledTime >= nextEnableTry)
            {
                nextEnableTry = Time.unscaledTime + 1f;
                vibrationEnabled = EnableVibration();
            }

            Span<byte> r = BeginReport(SizeOrDefault);
            r[0] = 0x10;
            r[1] = (byte)(counter++ & 0x0F);
            float lowHz = f.lowHz > 0f ? f.lowHz : DefaultLowHz;
            float highHz = f.highHz > 0f ? f.highHz : DefaultHighHz;
            // Mismos datos a los dos actuadores (izquierdo y derecho).
            Encode(r.Slice(2, 4), f.low, lowHz, f.high, highHz);
            Encode(r.Slice(6, 4), f.low, lowHz, f.high, highHz);
            return Commit();
        }

        int SizeOrDefault => reportSize > 0 ? reportSize : 49;

        bool Commit()
        {
            long result = SendReport();
            if (result <= 0 && reportSize == 0)
            {
                // Igual que el handshake de Unity: el backend rechaza el tamaño que no toca (49 por BT, 64 por USB).
                ResizeReport(64);
                result = SendReport();
                if (result > 0) reportSize = 64;
            }
            else if (result > 0 && reportSize == 0)
            {
                reportSize = 49;
            }

            if (result >= 0)
            {
                everSucceeded = true;
                failures = 0;
                return true;
            }
            failures++;
            return false;
        }

        // Subcomando 0x48 = activar vibración.
        bool EnableVibration()
        {
            Span<byte> r = BeginReport(SizeOrDefault);
            r[0] = 0x01;
            r[1] = (byte)(counter++ & 0x0F);
            Neutral(r.Slice(2, 4));
            Neutral(r.Slice(6, 4));
            r[10] = 0x48;
            r[11] = 0x01;
            return Commit();
        }

        public bool IsBroken => !everSucceeded && failures > 30;

        static void Neutral(Span<byte> d)
        {
            d[0] = 0x00; d[1] = 0x01; d[2] = 0x40; d[3] = 0x40;
        }

        // Codificación de HD Rumble (ingeniería inversa de dekuNukem/Nintendo_Switch_Reverse_Engineering).
        static void Encode(Span<byte> d, float lowAmp, float lowHz, float highAmp, float highHz)
        {
            if (lowAmp <= 0.002f && highAmp <= 0.002f)
            {
                Neutral(d);
                return;
            }
            highHz = Mathf.Clamp(highHz, 81.75177f, 1252.572266f);
            lowHz = Mathf.Clamp(lowHz, 40.875885f, 626.286133f);
            int hf = (int)((Mathf.Round(32f * Mathf.Log(highHz * 0.1f, 2f)) - 0x60) * 4);
            int lf = (int)(Mathf.Round(32f * Mathf.Log(lowHz * 0.1f, 2f)) - 0x40);

            int hfAmp = AmpByte(highAmp);
            int lfAmpRaw = AmpByte(lowAmp) / 2;
            int parity = lfAmpRaw % 2;
            if (parity > 0) lfAmpRaw--;
            int lfAmp = (lfAmpRaw >> 1) + 0x40;
            if (parity > 0) lfAmp |= 0x8000;

            d[0] = (byte)(hf & 0xFF);
            d[1] = (byte)(((hf >> 8) & 0xFF) + hfAmp);
            d[2] = (byte)(lf + ((lfAmp >> 8) & 0xFF));
            d[3] = (byte)(lfAmp & 0xFF);
        }

        // Amplitud 0-1 → byte de amplitud alta (0..200, par).
        static int AmpByte(float amp)
        {
            amp = Mathf.Clamp01(amp);
            if (amp <= 0.002f) return 0;
            float a = Mathf.Log(amp * 1000f, 2f) * 32f - 0x60;
            float v;
            if (amp < 0.117f) v = a / (5f - amp * amp) - 1f;
            else if (amp < 0.23f) v = a - 0x5c;
            else v = a * 2f - 0xf6;
            int result = Mathf.Clamp(Mathf.RoundToInt(v), 0, 200);
            return result & ~1;
        }
    }
}
