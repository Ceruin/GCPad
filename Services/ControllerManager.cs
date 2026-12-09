using Windows.Devices.Bluetooth;
using GCPad.Models;

namespace GCPad.Services;

/// <summary>
/// Top-level orchestrator: owns the config, the scanner, and one session per
/// known controller. The scanner runs whenever any known controller is
/// disconnected, so waking a paired controller (press any button / SYNC)
/// reconnects it automatically — no re-pairing dance.
/// </summary>
public sealed class ControllerManager : IDisposable
{
    private readonly ConfigStore _store;
    private readonly BleScanner _scanner = new();
    private readonly List<ControllerSession> _sessions = new();
    private readonly object _lock = new();

    public IReadOnlyList<ControllerSession> Sessions
    {
        get { lock (_lock) return _sessions.ToList(); }
    }

    public BleScanner Scanner => _scanner;
    public AppConfig Config => _store.Config;

    /// <summary>Raised when sessions are added/removed or change state.</summary>
    public event Action? Changed;

    public ControllerManager(ConfigStore store)
    {
        _store = store;
    }

    public void Start()
    {
        foreach (var profile in _store.Config.Controllers.Values)
            AddSession(profile);

        _scanner.AdvertisementReceived += OnAdvertisement;
        _scanner.Start();
        _healthTimer = new System.Threading.Timer(_ => Changed?.Invoke(), null, 5000, 5000);
    }

    private System.Threading.Timer? _healthTimer;

    // A waking controller advertises many times a second; a failed attempt must
    // not be retried on every single advertisement.
    private static readonly TimeSpan ReconnectCooldown = TimeSpan.FromSeconds(4);

    /// <summary>True when Windows is delivering no Bluetooth advertisements at all.</summary>
    public bool BluetoothStalled => _scanner.IsStalled;

    /// <summary>Power-cycles the Bluetooth radio to recover a scan that returns nothing.</summary>
    public Task<bool> ResetBluetoothAsync() => _scanner.ResetRadioAsync();

    /// <summary>Connects using the address type most recently reported by BLE scanning.</summary>
    public Task<bool> ConnectAsync(ControllerSession session)
    {
        DiscoveredDevice? discovered = _scanner.Snapshot()
            .FirstOrDefault(device => device.Address == session.Profile.AddressValue());
        BluetoothAddressType addressType = discovered?.AddressType ?? BluetoothAddressType.Public;
        ulong address = discovered?.Address ?? session.Profile.AddressValue();
        return session.ConnectAsync(address, addressType);
    }

    private ControllerSession AddSession(ControllerProfile profile)
    {
        var session = new ControllerSession(profile, _store);
        lock (_lock)
        {
            _sessions.Add(session);
            session.SlotIndex = _sessions.Count - 1;
        }
        session.Changed += () => Changed?.Invoke();
        Changed?.Invoke();
        return session;
    }

    private void OnAdvertisement(DiscoveredDevice device)
    {
        // Auto-reconnect: a known controller started advertising.
        ControllerSession? match;
        lock (_lock)
        {
            match = _sessions.FirstOrDefault(s =>
                s.Profile.AddressValue() == device.Address &&
                s.Profile.AutoReconnect &&
                s.Status == SessionStatus.Disconnected &&
                DateTime.UtcNow - s.LastConnectAttemptUtc > ReconnectCooldown);
        }
        if (match != null)
            _ = match.ConnectAsync(device.AddressType);
    }

    // ── Pairing-wizard ignore list ───────────────────────────────────

    public bool UiAnimations => _store.Config.UiAnimations;

    /// <summary>Re-renders listeners after a setting that changes how the UI draws.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    public int IgnoredDeviceCount => _store.Config.IgnoredBleAddresses.Count;

    public bool IsIgnored(ulong address)
        => _store.Config.IgnoredBleAddresses.Contains(ControllerProfile.FormatAddress(address));

    /// <summary>Adds devices to the wizard's ignore list (baseline scan result).</summary>
    public void IgnoreDevices(IEnumerable<ulong> addresses)
    {
        foreach (ulong address in addresses)
            _store.Config.IgnoredBleAddresses.Add(ControllerProfile.FormatAddress(address));
        _store.Save();
        Changed?.Invoke();
    }

    public void UnignoreDevice(ulong address)
    {
        _store.Config.IgnoredBleAddresses.Remove(ControllerProfile.FormatAddress(address));
        _store.Save();
        Changed?.Invoke();
    }

    public void ClearIgnoredDevices()
    {
        _store.Config.IgnoredBleAddresses.Clear();
        _store.Save();
        Changed?.Invoke();
    }

    /// <summary>Pairs a controller selected in the wizard and remembers it permanently.</summary>
    public async Task<ControllerSession?> PairNewAsync(DiscoveredDevice device,
        ControllerSession? existingSession = null)
    {
        // A controller must never stay on the ignore list.
        _store.Config.IgnoredBleAddresses.Remove(ControllerProfile.FormatAddress(device.Address));

        if (existingSession != null)
            return await ReassignControllerAsync(existingSession, device);

        var profile = _store.GetOrCreateProfile(device.Address, device.Name);

        ControllerSession? session;
        lock (_lock)
            session = _sessions.FirstOrDefault(s => s.Profile == profile);
        session ??= AddSession(profile);

        bool ok = await session.ConnectAsync(device.Address, device.AddressType);
        return ok ? session : null;
    }

    private async Task<ControllerSession?> ReassignControllerAsync(ControllerSession session,
        DiscoveredDevice device)
    {
        string newAddress = ControllerProfile.FormatAddress(device.Address);
        if (_store.Config.Controllers.TryGetValue(newAddress, out ControllerProfile? assignedProfile) &&
            assignedProfile != session.Profile)
            throw new InvalidOperationException("This Bluetooth device is already assigned to another profile.");

        bool connected = await session.ConnectAsync(device.Address, device.AddressType);
        if (!connected)
            return null;

        _store.Config.Controllers.Remove(session.Profile.Address);
        session.Profile.Address = newAddress;
        _store.Config.Controllers[newAddress] = session.Profile;
        _store.Save();
        Changed?.Invoke();
        return session;
    }

    public void Rename(ControllerSession session, string nickname)
    {
        session.Profile.Nickname = nickname.Trim();
        _store.Save();
        Changed?.Invoke();
    }

    public void SetAutoReconnect(ControllerSession session, bool enabled)
    {
        session.Profile.AutoReconnect = enabled;
        _store.Save();
        Changed?.Invoke();
    }

    public void SetDeadzone(ControllerSession session, double deadzone)
    {
        session.Profile.Calibration.StickDeadzone = Math.Clamp(deadzone, 0, 0.5);
        _store.Save();
    }

    /// <summary>Forgets a controller: disconnects it and deletes its saved profile.</summary>
    public void Forget(ControllerSession session)
    {
        session.Disconnect();
        session.Dispose();
        lock (_lock)
        {
            _sessions.Remove(session);
            for (int i = 0; i < _sessions.Count; i++)
                _sessions[i].SlotIndex = i;
        }
        _store.Config.Controllers.Remove(session.Profile.Address);
        _store.Save();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _healthTimer?.Dispose();
        _scanner.AdvertisementReceived -= OnAdvertisement;
        _scanner.Dispose();
        foreach (var session in Sessions)
            session.Dispose();
    }
}
