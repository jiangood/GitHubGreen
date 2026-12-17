using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GitHubGreen.App;

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(6, 16, 12);
    public static readonly Color SidebarTop = Color.FromArgb(10, 25, 19);
    public static readonly Color SidebarBottom = Color.FromArgb(6, 16, 12);
    public static readonly Color SurfaceTop = Color.FromArgb(18, 38, 29);
    public static readonly Color SurfaceBottom = Color.FromArgb(11, 26, 20);
    public static readonly Color SurfaceAlt = Color.FromArgb(11, 25, 19);
    public static readonly Color InputBg = Color.FromArgb(7, 20, 15);
    public static readonly Color Border = Color.FromArgb(31, 58, 45);
    public static readonly Color BorderStrong = Color.FromArgb(48, 88, 70);
    public static readonly Color Divider = Color.FromArgb(23, 45, 35);
    public static readonly Color Text = Color.FromArgb(239, 253, 245);
    public static readonly Color Text2 = Color.FromArgb(184, 212, 196);
    public static readonly Color Muted = Color.FromArgb(142, 171, 156);
    public static readonly Color Faint = Color.FromArgb(120, 152, 138);
    public static readonly Color Accent = Color.FromArgb(52, 211, 153);
    public static readonly Color Accent2 = Color.FromArgb(34, 197, 94);
    public static readonly Color Accent3 = Color.FromArgb(134, 239, 172);
    public static readonly Color AccentInk = Color.FromArgb(4, 34, 15);
    public static readonly Color AccentTint = Color.FromArgb(17, 46, 34);
    public static readonly Color AccentTintHover = Color.FromArgb(22, 60, 44);
    public static readonly Color AccentBorder = Color.FromArgb(45, 98, 75);
    public static readonly Color Warn = Color.FromArgb(251, 191, 36);
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);
    public static readonly Color Info = Color.FromArgb(125, 211, 252);
    public static readonly Color PrimaryTop = Color.FromArgb(94, 234, 150);
    public static readonly Color PrimaryBottom = Color.FromArgb(38, 200, 101);
    public static readonly Color PrimaryHoverTop = Color.FromArgb(112, 240, 163);
    public static readonly Color PrimaryHoverBottom = Color.FromArgb(50, 210, 112);
    public static readonly Color PrimaryPressedTop = Color.FromArgb(76, 214, 134);
    public static readonly Color PrimaryPressedBottom = Color.FromArgb(30, 174, 88);
    public static readonly Color SelectedBg = Color.FromArgb(16, 48, 35);
    public static readonly Color HoverBg = Color.FromArgb(13, 32, 24);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    public static float Scale(Control c)
    {
        try
        {
            // .NET Framework WinForms keeps Control.DeviceDpi at 96 even on
            // 125%/150% displays, so derive the scale from the system DPI that
            // WinForms actually uses for fonts and AutoScaleMode.Dpi.
            var dpi = GetDpiForSystem();
            return dpi > 0 ? dpi / 96f : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    public static int S(Control c, int px) => (int)Math.Round(px * Scale(c));
    public static float Sf(Control c, float px) => px * Scale(c);

    public static Color Mix(Color a, Color b, float t)
    {
        if (t < 0) t = 0;
        if (t > 1) t = 1;
        return Color.FromArgb(
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static Color BackdropFor(Control control)
    {
        float top = 0f;
        Control cur = control;
        while (cur.Parent != null)
        {
            var parent = cur.Parent;
            top += cur.Top;
            if (parent is CardPanel card)
            {
                float t = Math.Max(0f, Math.Min(1f, (top + control.Height / 2f) / Math.Max(1, card.ClientSize.Height)));
                return Mix(SurfaceTop, SurfaceBottom, t);
            }
            if (parent is SidebarPanel sidebar)
            {
                float t = Math.Max(0f, Math.Min(1f, (top + control.Height / 2f) / Math.Max(1, sidebar.ClientSize.Height)));
                return Mix(SidebarTop, SidebarBottom, t);
            }
            cur = parent;
        }
        return Bg;
    }

    public static void PaintBackdrop(Control control, Graphics g)
    {
        using var brush = new SolidBrush(BackdropFor(control));
        g.FillRectangle(brush, 0, 0, control.Width, control.Height);
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (r.Width <= 0 || r.Height <= 0)
        {
            path.AddRectangle(new RectangleF(0, 0, 0, 0));
            return path;
        }
        float max = Math.Min(r.Width, r.Height) / 2f;
        if (radius > max) radius = max;
        if (radius <= 0.1f)
        {
            path.AddRectangle(r);
            return path;
        }
        float d = radius * 2f;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRoundRect(Graphics g, RectangleF r, float radius, Color fill, Color? border = null, float borderWidth = 1f)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundRect(r, radius))
        {
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (border.HasValue)
            {
                using var pen = new Pen(border.Value, borderWidth);
                g.DrawPath(pen, path);
            }
        }
        g.SmoothingMode = old;
    }
}

internal static class AppFonts
{
    public static readonly string SansFamily = PickFamily("Microsoft YaHei UI", "Segoe UI", "Tahoma");
    public static readonly string MonoFamily = PickFamily("Cascadia Mono", "Consolas", "Courier New");

    public static readonly Font Base = new Font(SansFamily, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font BaseBold = new Font(SansFamily, 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Small = new Font(SansFamily, 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font SmallBold = new Font(SansFamily, 8.25f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font CardTitle = new Font(SansFamily, 11f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font PageTitle = new Font(SansFamily, 16f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Headline = new Font(SansFamily, 19f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font MetricValue = new Font(SansFamily, 14.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Brand = new Font(SansFamily, 11.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Button = new Font(SansFamily, 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Nav = new Font(SansFamily, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font NavBold = new Font(SansFamily, 9.5f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Mono = new Font(MonoFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font MonoBold = new Font(MonoFamily, 9f, FontStyle.Bold, GraphicsUnit.Point);

    private static string PickFamily(params string[] names)
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var f in FontFamily.Families) installed.Add(f.Name);
        }
        catch { }
        foreach (var name in names)
        {
            if (installed.Contains(name)) return name;
        }
        try { return SystemFonts.MessageBoxFont.FontFamily.Name; }
        catch { return FontFamily.GenericSansSerif.Name; }
    }
}

internal enum IconKind
{
    None,
    Bolt,
    Refresh,
    Stop,
    Copy,
    Folder,
    Download,
    Check,
    Shield,
    Info,
    External,
    Settings,
}

internal static class IconPainter
{
    public static void Draw(Graphics g, IconKind kind, RectangleF rect, Color color, float stroke = 1.8f)
    {
        if (kind == IconKind.None) return;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float sx = rect.Width / 24f;
        float sy = rect.Height / 24f;
        PointF P(float x, float y) => new PointF(rect.X + x * sx, rect.Y + y * sy);
        RectangleF R(float x, float y, float w, float h) => new RectangleF(rect.X + x * sx, rect.Y + y * sy, w * sx, h * sy);
        using var pen = new Pen(color, stroke)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        switch (kind)
        {
            case IconKind.Bolt:
                using (var path = new GraphicsPath())
                {
                    path.AddPolygon(new[]
                    {
                        P(13f, 2.5f), P(4.8f, 13.3f), P(11f, 13.3f), P(10f, 21.5f),
                        P(19.2f, 10.7f), P(12.8f, 10.7f), P(13f, 2.5f),
                    });
                    g.DrawPath(pen, path);
                }
                break;
            case IconKind.Refresh:
                g.DrawArc(pen, R(4f, 4f, 16f, 16f), -55f, 285f);
                g.DrawLine(pen, P(19.2f, 3.8f), P(19.4f, 9.2f));
                g.DrawLine(pen, P(19.4f, 9.2f), P(14.2f, 8.4f));
                break;
            case IconKind.Stop:
                Theme.FillRoundRect(g, R(5.5f, 5.5f, 13f, 13f), 2.4f * sx, color);
                break;
            case IconKind.Copy:
                using (var path = Theme.RoundRect(R(8.5f, 8.5f, 11.5f, 11.5f), 2.2f * sx)) g.DrawPath(pen, path);
                using (var path = new GraphicsPath())
                {
                    path.AddLine(P(5.5f, 15.5f), P(5f, 15.5f));
                    path.AddArc(R(4.5f, 4.5f, 4.2f, 4.2f), 180, 90);
                    path.AddLine(P(5f, 4.5f), P(13.5f, 4.5f));
                    path.AddArc(R(12.5f, 4.5f, 4.2f, 4.2f), 270, 90);
                    path.AddLine(P(16.7f, 5.5f), P(16.7f, 6.2f));
                    g.DrawPath(pen, path);
                }
                break;
            case IconKind.Folder:
                using (var path = new GraphicsPath())
                {
                    path.AddLines(new[]
                    {
                        P(3f, 19f), P(3f, 6.5f), P(9.2f, 6.5f), P(11.2f, 8.8f),
                        P(21f, 8.8f), P(21f, 19f),
                    });
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                break;
            case IconKind.Download:
                g.DrawLine(pen, P(12f, 3.5f), P(12f, 15.5f));
                g.DrawLine(pen, P(7.6f, 11.2f), P(12f, 15.6f));
                g.DrawLine(pen, P(16.4f, 11.2f), P(12f, 15.6f));
                g.DrawLine(pen, P(4.5f, 20f), P(19.5f, 20f));
                break;
            case IconKind.Check:
                g.DrawLine(pen, P(4.5f, 12.5f), P(9.5f, 17.5f));
                g.DrawLine(pen, P(9.5f, 17.5f), P(19.5f, 6.5f));
                break;
            case IconKind.Shield:
                using (var path = new GraphicsPath())
                {
                    path.AddLines(new[]
                    {
                        P(12f, 3f), P(4f, 6.2f), P(4f, 12f),
                    });
                    path.AddBezier(P(4f, 12f), P(4f, 16.5f), P(7.5f, 19.5f), P(12f, 21f));
                    path.AddBezier(P(12f, 21f), P(16.5f, 19.5f), P(20f, 16.5f), P(20f, 12f));
                    path.AddLine(P(20f, 12f), P(20f, 6.2f));
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                g.DrawLine(pen, P(8.8f, 12.2f), P(11.2f, 14.6f));
                g.DrawLine(pen, P(11.2f, 14.6f), P(15.4f, 9.6f));
                break;
            case IconKind.Info:
                g.DrawEllipse(pen, R(3.5f, 3.5f, 17f, 17f));
                g.DrawLine(pen, P(12f, 11f), P(12f, 16.5f));
                g.DrawLine(pen, P(12f, 7.6f), P(12f, 7.9f));
                break;
            case IconKind.External:
                g.DrawLine(pen, P(13f, 5f), P(19f, 5f));
                g.DrawLine(pen, P(19f, 5f), P(19f, 11f));
                g.DrawLine(pen, P(19f, 5f), P(10.5f, 13.5f));
                using (var path = new GraphicsPath())
                {
                    path.AddLines(new[] { P(9.5f, 6f), P(5.5f, 6f), P(5.5f, 18.5f), P(18f, 18.5f), P(18f, 14.5f) });
                    g.DrawPath(pen, path);
                }
                break;
            case IconKind.Settings:
                DrawSlider(g, pen, P, sx, 6.5f, 9f);
                DrawSlider(g, pen, P, sx, 12f, 15.5f);
                DrawSlider(g, pen, P, sx, 17.5f, 7f);
                break;
        }
        g.SmoothingMode = old;
    }

    private static void DrawSlider(Graphics g, Pen pen, Func<float, float, PointF> p, float sx, float y, float knobX)
    {
        g.DrawLine(pen, p(4.5f, y), p(19.5f, y));
        using var brush = new SolidBrush(pen.Color);
        float r = 2.4f * sx;
        var c = p(knobX, y);
        g.FillEllipse(brush, c.X - r, c.Y - r, r * 2f, r * 2f);
    }

    public static void DrawLogo(Graphics g, RectangleF rect)
    {
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.RoundRect(rect, rect.Width * 0.28f))
        {
            using var brush = new LinearGradientBrush(rect, Theme.Accent3, Theme.Accent2, 45f);
            g.FillPath(brush, path);
        }
        float sx = rect.Width / 44f;
        float sy = rect.Height / 44f;
        using var pen = new Pen(Color.FromArgb(4, 34, 15), 3.6f * sx)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        g.DrawArc(pen, new RectangleF(rect.X + 12f * sx, rect.Y + 11.5f * sy, 20f * sx, 20f * sy), 20f, 290f);
        g.DrawLine(pen,
            new PointF(rect.X + 31.8f * sx, rect.Y + 21.5f * sy),
            new PointF(rect.X + 23.2f * sx, rect.Y + 21.5f * sy));
        g.SmoothingMode = old;
    }
}
