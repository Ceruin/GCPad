using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using GCPad.Protocol;

namespace GCPad.Services;

/// <summary>
/// One BLE link to a physical NSO GameCube controller: connect, GATT discovery,
/// handshake identification, input-report subscription, LED and rumble commands.
///
/// Connection sequence ported from the upstream bleak backend: probe each writable
/// characteristic with the SPI-read handshake (only the controller accepts it),
/// then locate the command channel — the vendor service exposes three
/// write-without-response characteristics and the command channel is the second
/// by attribute handle. Writing commands elsewhere is silently ignored.
/// </summary>
public sealed class GcBleController : IDisposable
{
    private const int DiscoveryAttempts = 4;
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LinkOpenTimeout = TimeSpan.FromSeconds(15);
    private const int LinkPollMs = 100;

    private BluetoothLEDevice? _device;
    private GattSession? _gattSession;
    private GattCharacteristic? _handshakeChar;
    private GattCharacteristic? _cmdChar;
    private readonly List<GattCharacteristic> _subscribed = new();
    private BluetoothLEPreferredConnectionParametersRequest? _connectionParamsRequest;
    private bool _disconnectRaised;

    public ulong Address { get; private set; }

    public bool IsConnected => _device?.ConnectionStatus == BluetoothConnectionStatus.Connected
                               && _handshakeChar != null;

    /// <summary>Raised on a WinRT thread-pool thread for every decoded input report.</summary>
    public event Action<GcInputState>? InputReceived;

    /// <summary>Raised once when the link drops, however it drops.</summary>
    public event Action? Disconnected;

    /// <summary>
    /// Connects and initializes the controller. Returns false if the device is not
    /// reachable or does not respond like an NSO GC controller.
    /// </summary>
    public async Task<bool> ConnectAsync(ulong address, BluetoothAddressType addressType,
        int slotIndex, Action<string> onStatus)
    {
        // The controller can vanish at any await (e.g. the user releases SYNC
        // mid-pairing) — WinRT then faults the pending operation with
        // TaskCanceledException or a COMException. Treat all of it as a
        // failed connection attempt, never let it escape.
        try
        {
            return await ConnectCoreAsync(address, addressType, slotIndex, onStatus);
        }
        catch (Exception e)
        {
            onStatus($"Connection lost — {(e is OperationCanceledException ? "the controller stopped responding (did it leave pairing mode?)" : e.Message)}");
            Cleanup();
            return false;
        }
    }

    private async Task<bool> ConnectCoreAsync(ulong address, BluetoothAddressType addressType,
        int slotIndex, Action<string> onStatus)
    {
        Address = address;
        _disconnectRaised = false;

        onStatus("Connecting…");
        _device = await BluetoothLEDevice.FromBluetoothAddressAsync(address, addressType)
            .AsTask().WaitAsync(DiscoveryTimeout);
        if (_device is null && addressType == BluetoothAddressType.Public)
            _device = await BluetoothLEDevice.FromBluetoothAddressAsync(
                address, BluetoothAddressType.Random).AsTask().WaitAsync(DiscoveryTimeout);
        if (_device is null)
        {
            onStatus("Controller not reachable");
            return false;
        }

        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
        RequestLowLatencyConnection();

        await KeepLinkOpenAsync(onStatus);

        GattDeviceServicesResult? servicesResult = await DiscoverServicesAsync(onStatus);
        if (servicesResult is null)
        {
            Cleanup();
            return false;
        }

        var writeChars = new List<GattCharacteristic>();
        var notifyChars = new List<GattCharacteristic>();
        var servicesChars = new Dictionary<GattDeviceService, List<GattCharacteristic>>();

        foreach (var service in servicesResult.Services)
        {
            var charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Cached);
            if (charsResult.Status != GattCommunicationStatus.Success || charsResult.Characteristics.Count == 0)
                charsResult = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
            if (charsResult.Status != GattCommunicationStatus.Success)
                continue;
            var chars = charsResult.Characteristics.ToList();
            servicesChars[service] = chars;
            foreach (var ch in chars)
            {
                var props = ch.CharacteristicProperties;
                if (props.HasFlag(GattCharacteristicProperties.Notify) ||
                    props.HasFlag(GattCharacteristicProperties.Indicate))
                    notifyChars.Add(ch);
                if (props.HasFlag(GattCharacteristicProperties.Write) ||
                    props.HasFlag(GattCharacteristicProperties.WriteWithoutResponse))
                    writeChars.Add(ch);
            }
        }

        if (writeChars.Count == 0)
        {
            onStatus("No writable characteristics — not a controller");
            Cleanup();
            return false;
        }

        onStatus("Identifying controller…");
        foreach (var ch in writeChars)
        {
            if (await TryWriteAsync(ch, GcProtocol.HandshakeCommand) ||
                await TryWriteAsync(ch, GcProtocol.FallbackHandshake))
            {
                _handshakeChar = ch;
                break;
            }
        }

        if (_handshakeChar is null)
        {
            onStatus("Handshake rejected — not an NSO controller");
            Cleanup();
            return false;
        }

        // Command channel: 2nd write-without-response characteristic (by handle)
        // of the service that has at least three of them.
        foreach (var (_, chars) in servicesChars)
        {
            var wnr = chars
                .Where(c => c.CharacteristicProperties
                    .HasFlag(GattCharacteristicProperties.WriteWithoutResponse))
                .OrderBy(c => c.AttributeHandle)
                .ToList();
            if (wnr.Count >= 3)
            {
                _cmdChar = wnr[1];
                break;
            }
        }

        onStatus("Subscribing to input…");
        foreach (var ch in notifyChars)
        {
            var cccd = ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
                ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                : GattClientCharacteristicConfigurationDescriptorValue.Indicate;
            try
            {
                var status = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(cccd);
                if (status == GattCommunicationStatus.Success)
                {
                    ch.ValueChanged += OnValueChanged;
                    _subscribed.Add(ch);
                }
            }
            catch (Exception)
            {
                // Non-input characteristics may refuse subscription; that's fine.
            }
        }

        if (_subscribed.Count == 0)
        {
            onStatus("Could not subscribe to input reports");
            Cleanup();
            return false;
        }

        // Init: default report stream + player LED on the command channel,
        // then full-report mode on the handshake characteristic.
        var cmdTarget = _cmdChar ?? _handshakeChar;
        await TryWriteAsync(cmdTarget, GcProtocol.DefaultReportCommand, forceNoResponse: true);
        await TryWriteAsync(cmdTarget, GcProtocol.BuildLedCommand(slotIndex), forceNoResponse: true);
        await TryWriteAsync(_handshakeChar, GcProtocol.SetInputModeCommand);

        onStatus("Connected");
        return true;
    }

    /// <summary>
    /// Holds the link open while Windows finishes its own first-contact device setup.
    /// Without it Windows can drop an unbonded link mid-discovery, which happens most
    /// when the PC is offline and its online device-info lookup stalls.
    /// </summary>
    private async Task KeepLinkOpenAsync(Action<string> onStatus)
    {
        try
        {
            _gattSession = await GattSession.FromDeviceIdAsync(_device!.BluetoothDeviceId);
            _gattSession.MaintainConnection = true;
        }
        catch (Exception)
        {
            _gattSession = null;
            return;
        }

        // Asking for services before the link is up is what made discovery fail
        // intermittently; Bleak (the upstream app's BLE library) waits for Active too.
        onStatus("Opening link…");
        DateTime deadline = DateTime.UtcNow + LinkOpenTimeout;
        while (_gattSession.SessionStatus != GattSessionStatus.Active && DateTime.UtcNow < deadline)
            await Task.Delay(LinkPollMs);
    }

    /// <summary>
    /// Alternates Windows' saved service list (instant once the controller has
    /// connected before) with a live over-the-air lookup (needed the first time).
    /// </summary>
    private async Task<GattDeviceServicesResult?> DiscoverServicesAsync(Action<string> onStatus)
    {
        GattCommunicationStatus lastStatus = GattCommunicationStatus.Unreachable;
        for (int attempt = 1; attempt <= DiscoveryAttempts; attempt++)
        {
            onStatus(attempt == 1 ? "Discovering services…" : $"Discovering services… (try {attempt} of {DiscoveryAttempts})");
            BluetoothCacheMode mode = attempt % 2 == 1 ? BluetoothCacheMode.Cached : BluetoothCacheMode.Uncached;
            try
            {
                var result = await _device!.GetGattServicesAsync(mode).AsTask().WaitAsync(DiscoveryTimeout);
                if (result.Status == GattCommunicationStatus.Success && result.Services.Count > 0)
                    return result;
                lastStatus = result.Status;
            }
            catch (TimeoutException)
            {
                lastStatus = GattCommunicationStatus.Unreachable;
            }
            await Task.Delay(700);
        }
        onStatus($"Service discovery failed ({lastStatus}) - keep holding SYNC and try again");
        return null;
    }

    /// <summary>Sets the player-indicator LEDs (slot 0 = P1).</summary>
    public Task SetPlayerLedAsync(int slotIndex)
        => WriteCommandAsync(GcProtocol.BuildLedCommand(slotIndex));

    /// <summary>Turns rumble on or off (the BLE protocol is a simple on/off).</summary>
    public Task SetRumbleAsync(bool on)
        => WriteCommandAsync(GcProtocol.BuildRumbleCommand(on));

    private async Task WriteCommandAsync(byte[] command)
    {
        var target = _cmdChar ?? _handshakeChar;
        if (target is null || !IsConnected)
            return;
        await TryWriteAsync(target, command, forceNoResponse: true);
    }

    private static async Task<bool> TryWriteAsync(GattCharacteristic ch, byte[] data,
        bool forceNoResponse = false)
    {
        var option = !forceNoResponse &&
                     ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
            ? GattWriteOption.WriteWithResponse
            : GattWriteOption.WriteWithoutResponse;
        try
        {
            var writer = new DataWriter();
            writer.WriteBytes(data);
            var status = await ch.WriteValueAsync(writer.DetachBuffer(), option);
            return status == GattCommunicationStatus.Success;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var buffer = args.CharacteristicValue;
        if (buffer.Length < 30)
            return; // command response, not an input report

        var bytes = new byte[buffer.Length];
        DataReader.FromBuffer(buffer).ReadBytes(bytes);

        if (GcProtocol.TryParse(bytes, out var state))
            InputReceived?.Invoke(state);
    }

    private void RequestLowLatencyConnection()
    {
        // ThroughputOptimized negotiates ~7.5–15 ms connection intervals instead of
        // Windows' 30–60 ms default. Win11-only API; the request object must stay
        // alive for the parameters to remain in effect.
        if (Environment.OSVersion.Version.Build < 22000 || _device is null)
            return;
        try
        {
            _connectionParamsRequest = _device.RequestPreferredConnectionParameters(
                BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
        }
        catch (Exception)
        {
            // Best-effort optimization; stock latency still works.
        }
    }

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
            RaiseDisconnected();
    }

    private void RaiseDisconnected()
    {
        if (_disconnectRaised)
            return;
        _disconnectRaised = true;
        Cleanup();
        Disconnected?.Invoke();
    }

    private void Cleanup()
    {
        foreach (var ch in _subscribed)
        {
            try { ch.ValueChanged -= OnValueChanged; } catch { }
        }
        _subscribed.Clear();
        _handshakeChar = null;
        _cmdChar = null;
        _connectionParamsRequest = null;
        _gattSession?.Dispose();
        _gattSession = null;

        if (_device != null)
        {
            _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
            _device.Dispose();
            _device = null;
        }
    }

    public void Disconnect() => RaiseDisconnected();

    public void Dispose() => Cleanup();
}
