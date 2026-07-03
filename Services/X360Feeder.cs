using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using GCPad.Models;
using GCPad.Protocol;

namespace GCPad.Services;

/// <summary>
/// Feeds one virtual Xbox 360 pad (ViGEmBus) from decoded controller input.
/// Steam and games see a plain X360 controller, so no per-game setup is needed.
///
/// Mapping mirrors the upstream app: Z→RB, ZL→LB, Start→Start, Home→L3,
/// Capture→Back, Chat→R3; L/R analog triggers pass through calibration, with
/// the digital L/R click forcing full pull. GR/GL are intentionally unmapped
/// (the X360 profile has no buttons left).
/// </summary>
public sealed class X360Feeder : IDisposable
{
    private static readonly Lazy<ViGEmClient> SharedClient = new(() => new ViGEmClient());

    private static readonly (GcButtons Gc, Xbox360Button Xbox)[] ButtonMap =
    {
        (GcButtons.A, Xbox360Button.A),
        (GcButtons.B, Xbox360Button.B),
        (GcButtons.X, Xbox360Button.X),
        (GcButtons.Y, Xbox360Button.Y),
        (GcButtons.Z, Xbox360Button.RightShoulder),
        (GcButtons.ZL, Xbox360Button.LeftShoulder),
        (GcButtons.Start, Xbox360Button.Start),
        (GcButtons.Home, Xbox360Button.LeftThumb),
        (GcButtons.Capture, Xbox360Button.Back),
        (GcButtons.Chat, Xbox360Button.RightThumb),
        (GcButtons.DpadUp, Xbox360Button.Up),
        (GcButtons.DpadDown, Xbox360Button.Down),
        (GcButtons.DpadLeft, Xbox360Button.Left),
        (GcButtons.DpadRight, Xbox360Button.Right),
    };

    private IXbox360Controller? _pad;
    private bool _lastRumble;

    public bool IsActive => _pad != null;

    /// <summary>Raised when the game's rumble state flips on or off.</summary>
    public event Action<bool>? RumbleChanged;

    /// <summary>Creates and plugs in the virtual pad. Throws if ViGEmBus is missing.</summary>
    public void Connect()
    {
        if (_pad != null)
            return;
        _pad = SharedClient.Value.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.FeedbackReceived += OnFeedback;
        _pad.Connect();
    }

    /// <summary>Maps one input report through calibration onto the virtual pad (hot path).</summary>
    public void Submit(in GcInputState state, CalibrationData cal, bool skipDeadzone)
    {
        if (_pad is null)
            return;

        double lx = CalibrationData.Normalize(state.LeftX, cal.StickLeftCenterX, cal.StickLeftRangeX);
        double ly = CalibrationData.Normalize(state.LeftY, cal.StickLeftCenterY, cal.StickLeftRangeY);
        double rx = CalibrationData.Normalize(state.RightX, cal.StickRightCenterX, cal.StickRightRangeX);
        double ry = CalibrationData.Normalize(state.RightY, cal.StickRightCenterY, cal.StickRightRangeY);

        if (!skipDeadzone)
        {
            lx = cal.ApplyDeadzone(lx);
            ly = cal.ApplyDeadzone(ly);
            rx = cal.ApplyDeadzone(rx);
            ry = cal.ApplyDeadzone(ry);
        }

        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, ToAxis(lx));
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, ToAxis(ly));
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, ToAxis(rx));
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, ToAxis(ry));

        foreach (var (gc, xbox) in ButtonMap)
            _pad.SetButtonState(xbox, state.IsPressed(gc));

        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, state.IsPressed(GcButtons.L)
            ? (byte)255
            : (byte)cal.CalibrateTrigger(state.LeftTrigger, isLeft: true));
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, state.IsPressed(GcButtons.R)
            ? (byte)255
            : (byte)cal.CalibrateTrigger(state.RightTrigger, isLeft: false));

        _pad.SubmitReport();
    }

    private static short ToAxis(double normalized)
        => (short)Math.Clamp(normalized * 32767, -32767, 32767);

    private void OnFeedback(object sender, Xbox360FeedbackReceivedEventArgs e)
    {
        bool on = e.LargeMotor > 0 || e.SmallMotor > 0;
        if (on == _lastRumble)
            return;
        _lastRumble = on;
        RumbleChanged?.Invoke(on);
    }

    public void Disconnect()
    {
        if (_pad is null)
            return;
        try
        {
            _pad.FeedbackReceived -= OnFeedback;
            _pad.Disconnect();
        }
        catch (Exception)
        {
            // Already unplugged (e.g. ViGEmBus service restart) — nothing to release.
        }
        _pad = null;
        _lastRumble = false;
    }

    public void Dispose() => Disconnect();
}
