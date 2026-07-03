namespace GCPad.Models;

/// <summary>
/// Per-controller calibration. Persisted with the profile so a controller keeps
/// its calibration across sessions — recalibrating every launch defeats the point.
/// Defaults match the NSO GC controller's nominal ranges (12-bit sticks centered
/// at 2048; triggers rest ~32, hit the spring bump ~190, bottom out ~230).
/// </summary>
public sealed class CalibrationData
{
    public double StickLeftCenterX { get; set; } = 2048;
    public double StickLeftRangeX { get; set; } = 2048;
    public double StickLeftCenterY { get; set; } = 2048;
    public double StickLeftRangeY { get; set; } = 2048;
    public double StickRightCenterX { get; set; } = 2048;
    public double StickRightRangeX { get; set; } = 2048;
    public double StickRightCenterY { get; set; } = 2048;
    public double StickRightRangeY { get; set; } = 2048;

    public double StickDeadzone { get; set; } = 0.05;

    public double TriggerLeftBase { get; set; } = 32;
    public double TriggerLeftBump { get; set; } = 190;
    public double TriggerLeftMax { get; set; } = 230;
    public double TriggerRightBase { get; set; } = 32;
    public double TriggerRightBump { get; set; } = 190;
    public double TriggerRightMax { get; set; } = 230;

    /// <summary>When true, the analog trigger reads 100% at the spring bump instead of full bottom-out.</summary>
    public bool TriggerBumpIs100Percent { get; set; }

    /// <summary>Normalizes a raw stick axis to [-1, 1] around the calibrated center.</summary>
    public static double Normalize(double raw, double center, double range)
        => Math.Clamp((raw - center) / Math.Max(range, 1), -1.0, 1.0);

    /// <summary>
    /// Scaled radial deadzone: values inside map to 0, values outside are rescaled
    /// to the full range so there is no jump at the deadzone edge.
    /// </summary>
    public double ApplyDeadzone(double value)
    {
        if (StickDeadzone <= 0)
            return value;
        double magnitude = Math.Abs(value);
        if (magnitude < StickDeadzone)
            return 0;
        double scaled = (magnitude - StickDeadzone) / (1.0 - StickDeadzone);
        return Math.Clamp(value > 0 ? scaled : -scaled, -1.0, 1.0);
    }

    /// <summary>Maps a raw trigger value through the 3-point calibration to 0–255.</summary>
    public int CalibrateTrigger(int raw, bool isLeft)
    {
        double baseline = isLeft ? TriggerLeftBase : TriggerRightBase;
        double bump = isLeft ? TriggerLeftBump : TriggerRightBump;
        double max = isLeft ? TriggerLeftMax : TriggerRightMax;

        double travel = Math.Max(0, raw - baseline);
        double range = (TriggerBumpIs100Percent ? bump : max) - baseline;
        if (range <= 0)
            return 0;
        return Math.Clamp((int)(travel / range * 255), 0, 255);
    }
}
