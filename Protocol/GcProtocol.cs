namespace GCPad.Protocol;

/// <summary>
/// Buttons on the NSO GameCube controller, in the canonical GC-USB bit layout.
/// GR/GL are the extra grip buttons unique to the NSO revision.
/// </summary>
[Flags]
public enum GcButtons : uint
{
    None = 0,
    B = 1 << 0,
    A = 1 << 1,
    Y = 1 << 2,
    X = 1 << 3,
    R = 1 << 4,
    Z = 1 << 5,
    Start = 1 << 6,
    DpadDown = 1 << 7,
    DpadRight = 1 << 8,
    DpadLeft = 1 << 9,
    DpadUp = 1 << 10,
    L = 1 << 11,
    ZL = 1 << 12,
    Home = 1 << 13,
    Capture = 1 << 14,
    GR = 1 << 15,
    GL = 1 << 16,
    Chat = 1 << 17,
}

/// <summary>One decoded input report. Stick axes are raw 12-bit (0–4095, centered ~2048).</summary>
public readonly record struct GcInputState(
    GcButtons Buttons,
    ushort LeftX, ushort LeftY,
    ushort RightX, ushort RightY,
    byte LeftTrigger, byte RightTrigger)
{
    public bool IsPressed(GcButtons button) => (Buttons & button) != 0;
}

/// <summary>
/// Switch 2 BLE protocol for the NSO GameCube controller.
///
/// Commands and report layouts ported from RyanCopley/NSO-GameCube-Controller-Pairing-App
/// (GPLv3), itself derived from BlueRetro (darthcloud) and ndeadly's switch2 research.
/// This is why GCPad is GPLv3 — see LICENSE.
/// </summary>
public static class GcProtocol
{
    /// <summary>Nintendo's Bluetooth SIG company identifier, present in controller advertisements.</summary>
    public const ushort NintendoCompanyId = 0x037E;

    /// <summary>Advertised name substrings that indicate a Nintendo controller.</summary>
    public static readonly string[] NintendoNamePatterns =
        { "Pro Controller", "Nintendo", "Joy-Con", "HORI", "NSO", "DeviceName" };

    /// <summary>
    /// SPI-read of the device-info block, used as a handshake probe: only the real
    /// controller accepts this write, so it doubles as device identification.
    /// </summary>
    public static readonly byte[] HandshakeCommand =
    {
        0x02, 0x91, 0x01, 0x04,
        0x00, 0x08, 0x00, 0x00, 0x40, 0x7E, 0x00, 0x00, 0x00, 0x30, 0x01, 0x00,
    };

    /// <summary>Fallback probe for firmwares that reject the SPI read.</summary>
    public static readonly byte[] FallbackHandshake = { 0x01, 0x01 };

    /// <summary>Enables the default input report stream after the handshake.</summary>
    public static readonly byte[] DefaultReportCommand =
    {
        0x03, 0x91, 0x00, 0x0D, 0x00, 0x08,
        0x00, 0x00, 0x01, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
    };

    /// <summary>Switches the controller into full (0x30-style) input report mode.</summary>
    public static readonly byte[] SetInputModeCommand =
    {
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x30,
    };

    /// <summary>Player-indicator LED bit patterns for slots 1–8.</summary>
    public static readonly byte[] LedMap = { 0x01, 0x03, 0x05, 0x06, 0x07, 0x09, 0x0A, 0x0B };

    /// <summary>Builds the set-player-LED command for the command channel.</summary>
    public static byte[] BuildLedCommand(int slotIndex)
    {
        byte mask = LedMap[Math.Clamp(slotIndex, 0, LedMap.Length - 1)];
        return new byte[]
        {
            0x09, 0x91, 0x01, 0x07, 0x00, 0x08,
            0x00, 0x00, mask, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
    }

    /// <summary>Builds the on/off vibration command for the command channel.</summary>
    public static byte[] BuildRumbleCommand(bool on)
    {
        return new byte[]
        {
            0x0A, 0x91, 0x01, 0x02, 0x00, 0x04,
            0x00, 0x00, (byte)(on ? 0x01 : 0x00), 0x00, 0x00, 0x00,
        };
    }

    /// <summary>
    /// Decodes a BLE input notification into a <see cref="GcInputState"/>.
    /// Returns false for values too short to be input reports (command responses
    /// share the notification channel and must be ignored).
    ///
    /// The controller emits one of three layouts depending on stack/mode:
    ///  • 63-byte "discovered": buttons already in GC order at [2..4], sticks [5..10], triggers [12..13]
    ///  • 0x30-prefixed full report: NSO-encoded buttons at [3..5], sticks [6..11], triggers [14..15]
    ///  • stripped (no report id): NSO-encoded buttons at [2..4], sticks [5..10], triggers [13..14]
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out GcInputState state)
    {
        state = default;
        if (data.Length < 30)
            return false;

        GcButtons buttons;
        ReadOnlySpan<byte> sticks;
        byte lt = 0, rt = 0;

        if (data.Length == 63)
        {
            buttons = FromGcBytes(data[2], data[3], data[4]);
            sticks = data.Slice(5, 6);
            lt = data[12];
            rt = data[13];
        }
        else if (data[0] == 0x30)
        {
            buttons = FromNsoBytes(data[3], data[4], data[5]);
            sticks = data.Slice(6, 6);
            if (data.Length > 15) { lt = data[14]; rt = data[15]; }
        }
        else
        {
            buttons = FromNsoBytes(data[2], data[3], data[4]);
            sticks = data.Slice(5, 6);
            if (data.Length > 14) { lt = data[13]; rt = data[14]; }
        }

        // Some report modes omit analog triggers — synthesize from the digital clicks.
        if (lt == 0 && rt == 0)
        {
            if ((buttons & GcButtons.ZL) != 0) lt = 255;
            if ((buttons & GcButtons.Z) != 0) rt = 255;
        }

        state = new GcInputState(
            buttons,
            LeftX: (ushort)(sticks[0] | ((sticks[1] & 0x0F) << 8)),
            LeftY: (ushort)((sticks[1] >> 4) | (sticks[2] << 4)),
            RightX: (ushort)(sticks[3] | ((sticks[4] & 0x0F) << 8)),
            RightY: (ushort)((sticks[4] >> 4) | (sticks[5] << 4)),
            LeftTrigger: lt, RightTrigger: rt);
        return true;
    }

    /// <summary>Buttons already in GC order (63-byte report): three raw bytes map 1:1.</summary>
    private static GcButtons FromGcBytes(byte b0, byte b1, byte b2)
    {
        var buttons = GcButtons.None;
        if ((b0 & 0x01) != 0) buttons |= GcButtons.B;
        if ((b0 & 0x02) != 0) buttons |= GcButtons.A;
        if ((b0 & 0x04) != 0) buttons |= GcButtons.Y;
        if ((b0 & 0x08) != 0) buttons |= GcButtons.X;
        if ((b0 & 0x10) != 0) buttons |= GcButtons.R;
        if ((b0 & 0x20) != 0) buttons |= GcButtons.Z;
        if ((b0 & 0x40) != 0) buttons |= GcButtons.Start;
        if ((b1 & 0x01) != 0) buttons |= GcButtons.DpadDown;
        if ((b1 & 0x02) != 0) buttons |= GcButtons.DpadRight;
        if ((b1 & 0x04) != 0) buttons |= GcButtons.DpadLeft;
        if ((b1 & 0x08) != 0) buttons |= GcButtons.DpadUp;
        if ((b1 & 0x10) != 0) buttons |= GcButtons.L;
        if ((b1 & 0x20) != 0) buttons |= GcButtons.ZL;
        if ((b2 & 0x01) != 0) buttons |= GcButtons.Home;
        if ((b2 & 0x02) != 0) buttons |= GcButtons.Capture;
        if ((b2 & 0x04) != 0) buttons |= GcButtons.GR;
        if ((b2 & 0x08) != 0) buttons |= GcButtons.GL;
        if ((b2 & 0x10) != 0) buttons |= GcButtons.Chat;
        return buttons;
    }

    /// <summary>Nintendo-standard button encoding (0x30 and stripped reports), remapped to GC order.</summary>
    private static GcButtons FromNsoBytes(byte b0, byte b1, byte b2)
    {
        var buttons = GcButtons.None;
        if ((b0 & 0x04) != 0) buttons |= GcButtons.B;
        if ((b0 & 0x08) != 0) buttons |= GcButtons.A;
        if ((b0 & 0x01) != 0) buttons |= GcButtons.Y;
        if ((b0 & 0x02) != 0) buttons |= GcButtons.X;
        if ((b0 & 0x10) != 0) buttons |= GcButtons.R;
        if ((b0 & 0x20) != 0) buttons |= GcButtons.Z;
        if ((b1 & 0x02) != 0) buttons |= GcButtons.Start;
        if ((b1 & 0x10) != 0) buttons |= GcButtons.Home;
        if ((b1 & 0x20) != 0) buttons |= GcButtons.Capture;
        if ((b2 & 0x01) != 0) buttons |= GcButtons.DpadDown;
        if ((b2 & 0x04) != 0) buttons |= GcButtons.DpadRight;
        if ((b2 & 0x08) != 0) buttons |= GcButtons.DpadLeft;
        if ((b2 & 0x02) != 0) buttons |= GcButtons.DpadUp;
        if ((b2 & 0x40) != 0) buttons |= GcButtons.L;
        if ((b2 & 0x80) != 0) buttons |= GcButtons.ZL;
        return buttons;
    }
}
