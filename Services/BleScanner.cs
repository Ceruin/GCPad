using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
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
    private readonly BluetoothLEAdvertisementWatcher _watcher;
    private readonly Dictionary<ulong, DiscoveredDevice> _seen = new();
    private readonly object _lock = new();

    /// <summary>Raised on a background thread for every advertisement received.</summary>
    public event Action<DiscoveredDevice>? AdvertisementReceived;

    public bool IsRunning => _watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started;

    public BleScanner()
    {
        // Active scanning solicits scan responses, which is where controllers
        // put their local name.
        _watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active,
        };
        _watcher.Received += OnReceived;
    }

    public void Start()
    {
        if (!IsRunning)
            _watcher.Start();
    }

    public void Stop()
    {
        if (IsRunning)
            _watcher.Stop();
    }

    /// <summary>Snapshot of every device seen since scanning started.</summary>
    public List<DiscoveredDevice> Snapshot()
    {
        lock (_lock)
            return _seen.Values.ToList();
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
    }
}
