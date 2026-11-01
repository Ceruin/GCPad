using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;
using GCPad.Protocol;

namespace GCPad.Services;

/// <summary>A device seen during BLE scanning.</summary>
public sealed class DiscoveredDevice
{
    public ulong Address { get; init; }
    public BluetoothAddressType AddressType { get; set; }
    public string Name { get; set; } = "";
    public short Rssi { get; set; }
    public bool IsNintendo { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// Continuous BLE advertisement listener. Drives both the pairing wizard
/// (surfacing new controllers in sync mode) and auto-reconnect (spotting a
/// known controller the moment it wakes up and starts advertising).
/// </summary>
public sealed class BleScanner : IDisposable
{
    private const int StallSeconds = 20;

    private readonly BluetoothLEAdvertisementWatcher _watcher;
    private readonly Dictionary<ulong, DiscoveredDevice> _seen = new();
    private readonly object _lock = new();
    private DateTime _startedUtc;
    private DateTime _lastAdvertisementUtc;
    private bool _stopRequested;

    /// <summary>Raised on a background thread for every advertisement received.</summary>
    public event Action<DiscoveredDevice>? AdvertisementReceived;

    public bool IsRunning => _watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started;

    /// <summary>
    /// True when Windows has delivered no advertisements for a while. On a normal desk
    /// that means the adapter's LE scan is stuck, not that the air is empty.
    /// </summary>
    public bool IsStalled
    {
        get
        {
            if (!IsRunning)
                return true;
            DateTime lastActivity = _lastAdvertisementUtc > _startedUtc ? _lastAdvertisementUtc : _startedUtc;
            return (DateTime.UtcNow - lastActivity).TotalSeconds > StallSeconds;
        }
    }

    public BleScanner()
    {
        // Active scanning solicits scan responses, which is where controllers
        // put their local name.
        _watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active,
        };
        _watcher.Received += OnReceived;
        _watcher.Stopped += OnStopped;
    }

    public void Start()
    {
        _stopRequested = false;
        if (_watcher.Status is BluetoothLEAdvertisementWatcherStatus.Created
            or BluetoothLEAdvertisementWatcherStatus.Stopped
            or BluetoothLEAdvertisementWatcherStatus.Aborted)
        {
            _startedUtc = DateTime.UtcNow;
            _watcher.Start();
        }
    }

    public void Stop()
    {
        _stopRequested = true;
        if (IsRunning)
            _watcher.Stop();
    }

    /// <summary>Power-cycles the Bluetooth radio, which clears a stuck LE scan.</summary>
    public async Task<bool> ResetRadioAsync()
    {
        if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
            return false;

        Radio? bluetooth = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
        if (bluetooth == null)
            return false;

        Stop();
        await bluetooth.SetStateAsync(RadioState.Off);
        await Task.Delay(2500);
        await bluetooth.SetStateAsync(RadioState.On);
        await Task.Delay(3000);
        Start();
        return true;
    }

    /// <summary>Snapshot of every device seen since scanning started.</summary>
    public List<DiscoveredDevice> Snapshot()
    {
        lock (_lock)
            return _seen.Values.ToList();
    }

    private void OnStopped(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        // The adapter aborts scans on radio toggles and sleep/resume; keep listening.
        if (_stopRequested)
            return;
        Task.Delay(2000).ContinueWith(_ =>
        {
            if (!_stopRequested)
                Start();
        });
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender,
        BluetoothLEAdvertisementReceivedEventArgs args)
    {
        DiscoveredDevice device;
        lock (_lock)
        {
            if (!_seen.TryGetValue(args.BluetoothAddress, out device!))
            {
                device = new DiscoveredDevice { Address = args.BluetoothAddress };
                _seen[args.BluetoothAddress] = device;
            }

            device.AddressType = args.BluetoothAddressType;
            device.Rssi = args.RawSignalStrengthInDBm;
            device.LastSeen = DateTime.UtcNow;
            _lastAdvertisementUtc = device.LastSeen;

            string name = args.Advertisement.LocalName;
            if (!string.IsNullOrEmpty(name))
                device.Name = name;

            foreach (var section in args.Advertisement.ManufacturerData)
            {
                if (section.CompanyId == GcProtocol.NintendoCompanyId)
                    device.IsNintendo = true;
            }
            if (!device.IsNintendo && GcProtocol.NintendoNamePatterns.Any(
                    p => device.Name.Contains(p, StringComparison.OrdinalIgnoreCase)))
                device.IsNintendo = true;
        }

        AdvertisementReceived?.Invoke(device);
    }

    public void Dispose()
    {
        Stop();
        _watcher.Received -= OnReceived;
        _watcher.Stopped -= OnStopped;
    }
}
