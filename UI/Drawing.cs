using System.Drawing.Drawing2D;

namespace GCPad.UI;

/// <summary>Shared GDI+ helpers for the custom-drawn UI.</summary>
public static class Drawing
{
    /// <summary>Rounded-rectangle path; caller disposes.</summary>
    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Regular polygon (octagons for stick gates); caller disposes.</summary>
    public static GraphicsPath Polygon(PointF center, float radius, int sides, float rotationDeg = 0)
    {
        var points = new PointF[sides];
        for (int i = 0; i < sides; i++)
        {
            double angle = Math.PI * 2 * i / sides + rotationDeg * Math.PI / 180.0;
            points[i] = new PointF(
                center.X + (float)(Math.Cos(angle) * radius),
                center.Y + (float)(Math.Sin(angle) * radius));
        }
        var path = new GraphicsPath();
        path.AddPolygon(points);
        return path;
    }

    public static Color Lerp(Color from, Color to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)(from.A + (to.A - from.A) * t),
            (int)(from.R + (to.R - from.R) * t),
            (int)(from.G + (to.G - from.G) * t),
            (int)(from.B + (to.B - from.B) * t));
    }

    public static float Lerp(float from, float to, float t) => from + (to - from) * t;
}
