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

    // Farthest raw point reached per direction sector during capture — the
    // calibration dialog draws these so the user sees their sweep coverage.
    public const int CaptureSectors = 16;
    private readonly PointF[] _reachLeft = new PointF[CaptureSectors];
    private readonly float[] _reachLeftDist = new float[CaptureSectors];
    private readonly PointF[] _reachRight = new PointF[CaptureSectors];
    private readonly float[] _reachRightDist = new float[CaptureSectors];

    // Trigger wizard peak tracking
    private int _peakLeft, _peakRight;

    public ControllerProfile Profile { get; }
    public GcBleController Ble { get; } = new();
    public X360Feeder Feeder { get; } = new();

    public SessionStatus Status { get; private set; }
    public string StatusText { get; private set; } = "Press any button on the controller to wake it.";
    public int SlotIndex { get; set; }

    public DateTime LastConnectAttemptUtc { get; private set; }

    /// <summary>Last decoded report, polled by the UI preview timer.</summary>
    public GcInputState LastState { get; private set; }

    // Input-report rate, counted over rolling 1 s windows for the UI's Hz readout.
    private int _reportCount;
    private int _reportRate;
    private long _rateWindowStart;

    /// <summary>Input reports per second over the last completed window; 0 when not connected.</summary>
    public int ReportRate => Status == SessionStatus.Connected ? _reportRate : 0;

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

    /// <summary>Connects the saved Bluetooth address and starts emulation.</summary>
    public Task<bool> ConnectAsync(BluetoothAddressType addressType)
        => ConnectAsync(Profile.AddressValue(), addressType);

    /// <summary>Connects a discovered address and starts emulation without changing its saved profile.</summary>
    public async Task<bool> ConnectAsync(ulong address, BluetoothAddressType addressType)
    {
        if (Status != SessionStatus.Disconnected || !await _connectGate.WaitAsync(0))
            return false;
        try
        {
            LastConnectAttemptUtc = DateTime.UtcNow;
            SetStatus(SessionStatus.Connecting, "Connecting…");
            string connectionStatus = "Connection failed.";
            bool ok = await Ble.ConnectAsync(address, addressType, SlotIndex,
                text =>
                {
                    connectionStatus = text;
                    SetStatus(SessionStatus.Connecting, text);
                });
            if (!ok)
            {
                SetStatus(SessionStatus.Disconnected, connectionStatus);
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
        _reportRate = 0;
        _reportCount = 0;
        Feeder.Disconnect();
        CancelCalibration();
        SetStatus(SessionStatus.Disconnected, "Disconnected — press a button on the controller to reconnect");
    }

    private void OnInput(GcInputState state)
    {
        LastState = state;

        _reportCount++;
        long now = Environment.TickCount64;
        if (now - _rateWindowStart >= 1000)
        {
            _reportRate = _reportCount;
            _reportCount = 0;
            _rateWindowStart = now;
        }

        if (_capturingSticks)
        {
            _minLx = Math.Min(_minLx, state.LeftX); _maxLx = Math.Max(_maxLx, state.LeftX);
            _minLy = Math.Min(_minLy, state.LeftY); _maxLy = Math.Max(_maxLy, state.LeftY);
            _minRx = Math.Min(_minRx, state.RightX); _maxRx = Math.Max(_maxRx, state.RightX);
            _minRy = Math.Min(_minRy, state.RightY); _maxRy = Math.Max(_maxRy, state.RightY);

            var cal = Profile.Calibration;
            TrackReach(_reachLeft, _reachLeftDist, state.LeftX, state.LeftY,
                cal.StickLeftCenterX, cal.StickLeftCenterY);
            TrackReach(_reachRight, _reachRightDist, state.RightX, state.RightY,
                cal.StickRightCenterX, cal.StickRightCenterY);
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
        Array.Clear(_reachLeftDist);
        Array.Clear(_reachRightDist);
        _capturingSticks = true;
        Changed?.Invoke();
    }

    private static void TrackReach(PointF[] points, float[] distances,
        ushort rawX, ushort rawY, double centerX, double centerY)
    {
        double dx = rawX - centerX, dy = rawY - centerY;
        float dist = (float)Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1)
            return;
        int sector = (int)((Math.Atan2(dy, dx) + Math.PI) / (2 * Math.PI) * CaptureSectors) % CaptureSectors;
        if (dist > distances[sector])
        {
            distances[sector] = dist;
            points[sector] = new PointF(rawX, rawY);
        }
    }

    /// <summary>Reached extremes (raw stick coords) per direction sector; distance 0 = unvisited.</summary>
    public (PointF[] Points, float[] Distances) SnapshotReach(bool leftStick)
        => leftStick
            ? ((PointF[])_reachLeft.Clone(), (float[])_reachLeftDist.Clone())
            : ((PointF[])_reachRight.Clone(), (float[])_reachRightDist.Clone());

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
