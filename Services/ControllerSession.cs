using Windows.Devices.Bluetooth;
using GCPad.Models;
using GCPad.Protocol;

namespace GCPad.Services;

/// <summary>Connection lifecycle states surfaced to the UI.</summary>
public enum SessionStatus
{
    Disconnected,
    Connecting,
    Connected,
}

/// <summary>
/// Everything for one known controller: its saved profile, the BLE link, the
/// virtual X360 pad, and any in-progress calibration capture. Sessions outlive
/// connections — a disconnected session keeps its profile and waits for the
/// controller to advertise again.
/// </summary>
public sealed class ControllerSession : IDisposable
{
    private readonly ConfigStore _store;
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    // Stick calibration capture (min/max per axis while the user rotates the sticks)
    private bool _capturingSticks;
    private double _minLx, _maxLx, _minLy, _maxLy, _minRx, _maxRx, _minRy, _maxRy;

    // Trigger wizard peak tracking
    private int _peakLeft, _peakRight;

    public ControllerProfile Profile { get; }
    public GcBleController Ble { get; } = new();
    public X360Feeder Feeder { get; } = new();

    public SessionStatus Status { get; private set; }
    public string StatusText { get; private set; } = "Disconnected";
    public int SlotIndex { get; set; }

    /// <summary>Last decoded report, polled by the UI preview timer.</summary>
    public GcInputState LastState { get; private set; }

    /// <summary>0 = idle; 1–5 = trigger wizard step in progress.</summary>
    public int TriggerWizardStep { get; private set; }

    public bool IsCalibratingSticks => _capturingSticks;
    public int TriggerPeakLeft => _peakLeft;
    public int TriggerPeakRight => _peakRight;

    /// <summary>Raised (on arbitrary threads) whenever status or configuration changes.</summary>
    public event Action? Changed;

    public ControllerSession(ControllerProfile profile, ConfigStore store)
    {
        Profile = profile;
        _store = store;
        Ble.InputReceived += OnInput;
        Ble.Disconnected += OnDisconnected;
        Feeder.RumbleChanged += on => _ = Ble.SetRumbleAsync(on);
    }

    /// <summary>Connects BLE and starts emulation. Safe to call repeatedly; only one attempt runs.</summary>
    public async Task<bool> ConnectAsync(BluetoothAddressType addressType)
    {
        if (Status != SessionStatus.Disconnected || !await _connectGate.WaitAsync(0))
            return false;
        try
        {
            SetStatus(SessionStatus.Connecting, "Connecting…");
            bool ok = await Ble.ConnectAsync(Profile.AddressValue(), addressType, SlotIndex,
                text => SetStatus(SessionStatus.Connecting, text));
            if (!ok)
            {
                SetStatus(SessionStatus.Disconnected, "Disconnected");
                return false;
            }

            Feeder.Connect();
            Profile.LastConnectedUtc = DateTime.UtcNow;
            _store.Save();
            SetStatus(SessionStatus.Connected, "Connected — active as Xbox 360 pad");
            return true;
        }
        catch (Exception e)
        {
            // Never let a connect attempt take the app down — auto-reconnect
            // fires these from background threads too.
            Ble.Disconnect();
            Feeder.Disconnect();
            SetStatus(SessionStatus.Disconnected, $"Connection failed — {e.Message}");
            return false;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public void Disconnect()
    {
        Ble.Disconnect();
    }

    private void OnDisconnected()
    {
        Feeder.Disconnect();
        CancelCalibration();
        SetStatus(SessionStatus.Disconnected, "Disconnected — press a button on the controller to reconnect");
    }

    private void OnInput(GcInputState state)
    {
        LastState = state;

        if (_capturingSticks)
        {
            _minLx = Math.Min(_minLx, state.LeftX); _maxLx = Math.Max(_maxLx, state.LeftX);
            _minLy = Math.Min(_minLy, state.LeftY); _maxLy = Math.Max(_maxLy, state.LeftY);
            _minRx = Math.Min(_minRx, state.RightX); _maxRx = Math.Max(_maxRx, state.RightX);
            _minRy = Math.Min(_minRy, state.RightY); _maxRy = Math.Max(_maxRy, state.RightY);
        }

        if (TriggerWizardStep > 0)
        {
            _peakLeft = Math.Max(_peakLeft, state.LeftTrigger);
            _peakRight = Math.Max(_peakRight, state.RightTrigger);
        }

        Feeder.Submit(state, Profile.Calibration, skipDeadzone: _capturingSticks);
    }

    // ── Stick calibration ────────────────────────────────────────────

    public void StartStickCalibration()
    {
        _minLx = _minLy = _minRx = _minRy = double.MaxValue;
        _maxLx = _maxLy = _maxRx = _maxRy = double.MinValue;
        _capturingSticks = true;
        Changed?.Invoke();
    }

    /// <summary>Computes center/range from the captured sweep and persists it.</summary>
    public void FinishStickCalibration()
    {
        _capturingSticks = false;
        var cal = Profile.Calibration;
        if (_maxLx > _minLx)
        {
            cal.StickLeftCenterX = (_minLx + _maxLx) / 2.0;
            cal.StickLeftRangeX = (_maxLx - _minLx) / 2.0;
        }
        if (_maxLy > _minLy)
        {
            cal.StickLeftCenterY = (_minLy + _maxLy) / 2.0;
            cal.StickLeftRangeY = (_maxLy - _minLy) / 2.0;
        }
        if (_maxRx > _minRx)
        {
            cal.StickRightCenterX = (_minRx + _maxRx) / 2.0;
            cal.StickRightRangeX = (_maxRx - _minRx) / 2.0;
        }
        if (_maxRy > _minRy)
        {
            cal.StickRightCenterY = (_minRy + _maxRy) / 2.0;
            cal.StickRightRangeY = (_maxRy - _minRy) / 2.0;
        }
        _store.Save();
        Changed?.Invoke();
    }

    // ── Trigger calibration wizard ───────────────────────────────────
    // Five steps, capturing peaks so the user can press-and-release before
    // confirming: 1 release both → base, 2 L to bump, 3 L full, 4 R bump, 5 R full.

    private const int MinTriggerDelta = 15;
    private CalibrationData? _triggerSnapshot;

    public void StartTriggerWizard()
    {
        _triggerSnapshot = new CalibrationData
        {
            TriggerLeftBase = Profile.Calibration.TriggerLeftBase,
            TriggerLeftBump = Profile.Calibration.TriggerLeftBump,
            TriggerLeftMax = Profile.Calibration.TriggerLeftMax,
            TriggerRightBase = Profile.Calibration.TriggerRightBase,
            TriggerRightBump = Profile.Calibration.TriggerRightBump,
            TriggerRightMax = Profile.Calibration.TriggerRightMax,
        };
        ResetTriggerPeaks();
        TriggerWizardStep = 1;
        Changed?.Invoke();
    }

    /// <summary>
    /// Captures the current step's value and advances. Returns an error message
    /// if the captured value is implausibly close to the base (step not advanced).
    /// </summary>
    public string? AdvanceTriggerWizard()
    {
        var cal = Profile.Calibration;
        switch (TriggerWizardStep)
        {
            case 1:
                cal.TriggerLeftBase = LastState.LeftTrigger;
                cal.TriggerRightBase = LastState.RightTrigger;
                break;
            case 2:
                if (Math.Abs(_peakLeft - cal.TriggerLeftBase) < MinTriggerDelta)
                    return $"Left trigger barely moved (peak {_peakLeft}). Press it to the bump, then continue.";
                cal.TriggerLeftBump = _peakLeft;
                break;
            case 3:
                if (Math.Abs(_peakLeft - cal.TriggerLeftBase) < MinTriggerDelta)
                    return $"Left trigger barely moved (peak {_peakLeft}). Press it fully, then continue.";
                cal.TriggerLeftMax = _peakLeft;
                break;
            case 4:
                if (Math.Abs(_peakRight - cal.TriggerRightBase) < MinTriggerDelta)
                    return $"Right trigger barely moved (peak {_peakRight}). Press it to the bump, then continue.";
                cal.TriggerRightBump = _peakRight;
                break;
            case 5:
                if (Math.Abs(_peakRight - cal.TriggerRightBase) < MinTriggerDelta)
                    return $"Right trigger barely moved (peak {_peakRight}). Press it fully, then continue.";
                cal.TriggerRightMax = _peakRight;
                TriggerWizardStep = 0;
                _triggerSnapshot = null;
                _store.Save();
                Changed?.Invoke();
                return null;
        }

        ResetTriggerPeaks();
        TriggerWizardStep++;
        Changed?.Invoke();
        return null;
    }

    public void CancelCalibration()
    {
        _capturingSticks = false;
        if (TriggerWizardStep > 0 && _triggerSnapshot != null)
        {
            var cal = Profile.Calibration;
            cal.TriggerLeftBase = _triggerSnapshot.TriggerLeftBase;
            cal.TriggerLeftBump = _triggerSnapshot.TriggerLeftBump;
            cal.TriggerLeftMax = _triggerSnapshot.TriggerLeftMax;
            cal.TriggerRightBase = _triggerSnapshot.TriggerRightBase;
            cal.TriggerRightBump = _triggerSnapshot.TriggerRightBump;
            cal.TriggerRightMax = _triggerSnapshot.TriggerRightMax;
        }
        TriggerWizardStep = 0;
        _triggerSnapshot = null;
        Changed?.Invoke();
    }

    private void ResetTriggerPeaks()
    {
        _peakLeft = LastState.LeftTrigger;
        _peakRight = LastState.RightTrigger;
    }

    private void SetStatus(SessionStatus status, string text)
    {
        Status = status;
        StatusText = text;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Ble.Dispose();
        Feeder.Dispose();
    }
}
