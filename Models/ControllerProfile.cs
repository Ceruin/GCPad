namespace GCPad.Models;

/// <summary>
/// Everything GCPad remembers about one physical controller, keyed by its
/// Bluetooth address. The nickname is the user-facing rename (the BLE name
/// itself is firmware and can't be changed).
/// </summary>
public sealed class ControllerProfile
{
    /// <summary>64-bit Bluetooth address, stored as "AA:BB:CC:DD:EE:FF".</summary>
    public string Address { get; set; } = "";

    public string Nickname { get; set; } = "GameCube Controller";

    /// <summary>Reconnect automatically whenever this controller starts advertising.</summary>
    public bool AutoReconnect { get; set; } = true;

    public CalibrationData Calibration { get; set; } = new();

    public DateTime? LastConnectedUtc { get; set; }

    /// <summary>Parses the stored address back to the WinRT 64-bit form.</summary>
    public ulong AddressValue()
        => Convert.ToUInt64(Address.Replace(":", ""), 16);

    public static string FormatAddress(ulong address)
        => string.Join(":", BitConverter.GetBytes(address).Reverse().Skip(2)
            .Select(b => b.ToString("X2")));
}
