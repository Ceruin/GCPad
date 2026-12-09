namespace GCPad.Models;

/// <summary>Root of the persisted configuration (%APPDATA%\GCPad\config.json).</summary>
public sealed class AppConfig
{
    /// <summary>Known controllers keyed by Bluetooth address ("AA:BB:CC:DD:EE:FF").</summary>
    public Dictionary<string, ControllerProfile> Controllers { get; set; } = new();

    /// <summary>
    /// BLE addresses hidden from the pairing wizard — the neighborhood's earbuds,
    /// TVs, and beacons, captured by the wizard's baseline scan so the controller
    /// is easy to spot when it actually matters.
    /// </summary>
    public HashSet<string> IgnoredBleAddresses { get; set; } = new();

    public bool MinimizeToTray { get; set; } = true;

    public bool RunAtStartup { get; set; }

    /// <summary>Start feeding the virtual Xbox 360 pad as soon as a controller connects.</summary>
    public bool AutoStartEmulation { get; set; } = true;

    /// <summary>Small feedback animations (connect pop, pairing check mark, page fades).</summary>
    public bool UiAnimations { get; set; } = true;
}
