using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using GitHubGreen.Core;

namespace GitHubGreen.App;

internal enum ButtonKind
{
    Primary,
    Secondary,
    Ghost,
    Danger,
}

internal enum BadgeTone
{
    Neutral,
    Success,
    Warn,
    Danger,
    Info,
}

internal static class ToneColors
{
    public static Color Foreground(BadgeTone tone) => tone switch
    {
        BadgeTone.Success => Color.FromArgb(185, 246, 210),
        BadgeTone.Warn => Color.FromArgb(253, 230, 138),
        BadgeTone.Danger => Color.FromArgb(254, 202, 202),
        BadgeTone.Info => Color.FromArgb(186, 230, 253),
        _ => Theme.Text2,
    };

    public static Color Dot(BadgeTone tone) => tone switch
    {
        BadgeTone.Success => Theme.Accent,
        BadgeTone.Warn => Theme.Warn,
        BadgeTone.Danger => Theme.Danger,
        BadgeTone.Info => Theme.Info,
        _ => Theme.Muted,
    };

    public static Color Background(BadgeTone tone) => tone switch
    {
        BadgeTone.Success => Color.FromArgb(15, 51, 36),
        BadgeTone.Warn => Color.FromArgb(51, 41, 15),
        BadgeTone.Danger => Color.FromArgb(52, 26, 28),
        BadgeTone.Info => Color.FromArgb(17, 43, 51),
        _ => Color.FromArgb(17, 36, 28),
    };

    public static Color Border(BadgeTone tone) => tone switch
    {
        BadgeTone.Success => Color.FromArgb(31, 107, 74),
        BadgeTone.Warn => Color.FromArgb(107, 87, 31),
        BadgeTone.Danger => Color.FromArgb(110, 44, 49),
        BadgeTone.Info => Color.FromArgb(35, 90, 106),
        _ => Theme.Border,
    };
}

internal sealed class CardPanel : TableLayoutPanel
{
    public CardPanel()
    {
        ColumnCount = 1;
        RowCount = 0;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(20, 18, 20, 18);
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
    }

    public void AddRow(Control control, int bottomMargin = 10)
    {
        control.Margin = new Padding(0, 0, 0, bottomMargin);
        RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(control, 0, RowCount - 1);
    }

    public void AddLastRow(Control control)
    {
        control.Margin = new Padding(0);
        RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(control, 0, RowCount - 1);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        using (var back = new SolidBrush(Theme.Bg)) g.FillRectangle(back, ClientRectangle);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.25f, 0.25f, Width - 0.5f, Height - 0.5f);
        using var path = Theme.RoundRect(rect, Theme.Sf(this, 14f));
        using var brush = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.SurfaceTop, Theme.SurfaceBottom, LinearGradientMode.Vertical);
        g.FillPath(brush, path);
        using var pen = new Pen(Theme.Border, 1f);
        g.DrawPath(pen, path);
        using var highlight = new Pen(Color.FromArgb(24, 255, 255, 255), 1f);
        using var inner = Theme.RoundRect(new RectangleF(1.5f, 1.5f, Width - 4f, Height - 4f), Theme.Sf(this, 13f));
        g.DrawPath(highlight, inner);
    }
}

internal sealed class ScrollHost : Panel
{
    private Control? _content;
    private int _scroll;
    private int _maxScroll;
    private bool _layingOut;
    private bool _dragging;
    private int _dragStartY;
    private int _dragStartScroll;
    private int _contentX;

    public ScrollHost()
    {
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Padding = new Padding(20, 16, 14, 20);
    }

    public void SetContent(Control content)
    {
        _content = content;
        _contentX = Padding.Left;
        content.Location = new Point(Padding.Left, Padding.Top);
        Controls.Add(content);
        HookWheel(content);
        content.ControlAdded += (_, e) => { if (e.Control != null) HookWheel(e.Control); };
        content.SizeChanged += (_, _) => LayoutContent();
        LayoutContent();
    }

    private void HookWheel(Control control)
    {
        control.MouseWheel += (_, e) => ScrollBy(-e.Delta);
        foreach (Control child in control.Controls) HookWheel(child);
    }

    private int ScrollStep => SystemInformation.MouseWheelScrollLines > 0
        ? Math.Max(48, (int)(SystemInformation.MouseWheelScrollLines * 24f))
        : 72;

    private void ScrollBy(int delta)
    {
        if (_maxScroll <= 0) return;
        var next = Math.Max(0, Math.Min(_maxScroll, _scroll + delta));
        if (next == _scroll) return;
        _scroll = next;
        ApplyScroll();
    }

    private void ApplyScroll()
    {
        if (_content != null)
            _content.Location = new Point(_contentX, Padding.Top - _scroll);
        Invalidate();
    }

    public void RelayoutContent() => LayoutContent();

    public void ScrollTo(int y)
    {
        int next = Math.Max(0, Math.Min(_maxScroll, y));
        if (next == _scroll) return;
        _scroll = next;
        ApplyScroll();
    }

    public void ScrollToControlTop(Control? control)
    {
        if (control == null || _content == null) return;
        int y = 0;
        Control? cur = control;
        while (cur != null && cur != _content)
        {
            y += cur.Top;
            cur = cur.Parent;
        }
        if (cur != _content) return;
        ScrollTo(y - Theme.S(this, 12));
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        LayoutContent();
    }

    private void LayoutContent()
    {
        if (_content == null || _layingOut) return;
        _layingOut = true;
        try
        {
            int scrollbarReserve = 10;
            int available = Math.Max(160, ClientSize.Width - Padding.Horizontal - scrollbarReserve);
            int width = Math.Min(available, Theme.S(this, 780));
            _contentX = Padding.Left + Math.Max(0, (available - width) / 2);
            var limit = new Size(width, 0);
            if (_content.MinimumSize != limit) _content.MinimumSize = limit;
            if (_content.MaximumSize != limit) _content.MaximumSize = limit;
            if (_content.Width != width)
            {
                _content.Width = width;
                _content.PerformLayout();
            }
            int contentHeight = _content.Height;
            int viewport = ClientSize.Height - Padding.Vertical;
            _maxScroll = Math.Max(0, contentHeight - viewport);
            if (_scroll > _maxScroll) _scroll = _maxScroll;
            if (_scroll < 0) _scroll = 0;
            ApplyScroll();
        }
        finally
        {
            _layingOut = false;
        }
    }

    private RectangleF ThumbRect()
    {
        if (_maxScroll <= 0) return RectangleF.Empty;
        float trackTop = Padding.Top;
        float trackHeight = Math.Max(1, Height - Padding.Vertical);
        float contentHeight = trackHeight + _maxScroll;
        float thumbHeight = Math.Max(Theme.Sf(this, 40f), trackHeight * trackHeight / contentHeight);
        float travel = Math.Max(0, trackHeight - thumbHeight);
        float thumbTop = trackTop + travel * (_scroll / (float)_maxScroll);
        float width = Theme.Sf(this, 5f);
        return new RectangleF(Width - Padding.Right + 2f, thumbTop, width, thumbHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        var thumb = ThumbRect();
        if (thumb.IsEmpty) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(thumb.X, Padding.Top, thumb.Width, Math.Max(1, Height - Padding.Vertical));
        Theme.FillRoundRect(g, track, thumb.Width / 2f, Color.FromArgb(14, 31, 24));
        Theme.FillRoundRect(g, thumb, thumb.Width / 2f, _dragging ? Theme.Accent : Theme.BorderStrong);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maxScroll <= 0) return;
        var thumb = ThumbRect();
        if (thumb.IsEmpty) return;
        if (e.X >= Width - Padding.Right)
        {
            if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
            {
                _dragging = true;
                _dragStartY = e.Y;
                _dragStartScroll = _scroll;
                Capture = true;
            }
            else
            {
                float trackTop = Padding.Top;
                float trackHeight = Math.Max(1, Height - Padding.Vertical - thumb.Height);
                float ratio = trackHeight > 0 ? (e.Y - trackTop - thumb.Height / 2f) / trackHeight : 0;
                ratio = Math.Max(0, Math.Min(1, ratio));
                _scroll = (int)Math.Round(ratio * _maxScroll);
                ApplyScroll();
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        var thumb = ThumbRect();
        float travel = Math.Max(1, Height - Padding.Vertical - thumb.Height);
        int delta = (int)Math.Round((e.Y - _dragStartY) / travel * _maxScroll);
        _scroll = Math.Max(0, Math.Min(_maxScroll, _dragStartScroll + delta));
        ApplyScroll();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-e.Delta);
    }
}

internal sealed class PillButton : Button
{
    private bool _hover;
    private bool _pressed;
    private IconKind _iconKind = IconKind.None;
    private ButtonKind _kind = ButtonKind.Secondary;

    public IconKind IconKind
    {
        get => _iconKind;
        set { if (_iconKind != value) { _iconKind = value; Invalidate(); } }
    }

    public ButtonKind Kind
    {
        get => _kind;
        set { if (_kind != value) { _kind = value; Invalidate(); } }
    }

    public PillButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        ForeColor = Theme.Text;
        Font = AppFonts.Button;
        Height = 38;
        Padding = new Padding(12, 0, 12, 0);
        Margin = new Padding(0, 0, 8, 0);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent) { base.OnMouseDown(mevent); if (mevent.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs mevent) { base.OnMouseUp(mevent); _pressed = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) { _hover = false; _pressed = false; } Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        float radius = 10f * scale;
        Color textColor;
        Color iconColor;
        Color borderColor;

        using (var path = Theme.RoundRect(rect, radius))
        {
            if (!Enabled)
            {
                using var fill = new SolidBrush(Color.FromArgb(17, 31, 25));
                g.FillPath(fill, path);
                borderColor = Color.FromArgb(27, 48, 38);
                textColor = Theme.Faint;
                iconColor = Theme.Faint;
            }
            else if (Kind == ButtonKind.Primary)
            {
                var top = _pressed ? Theme.PrimaryPressedTop : _hover ? Theme.PrimaryHoverTop : Theme.PrimaryTop;
                var bottom = _pressed ? Theme.PrimaryPressedBottom : _hover ? Theme.PrimaryHoverBottom : Theme.PrimaryBottom;
                using (var fill = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), top, bottom, LinearGradientMode.Vertical))
                    g.FillPath(fill, path);
                borderColor = Color.FromArgb(134, 239, 172);
                textColor = Theme.AccentInk;
                iconColor = Theme.AccentInk;
            }
            else if (Kind == ButtonKind.Secondary)
            {
                var fillColor = _pressed ? Color.FromArgb(14, 40, 29) : _hover ? Theme.AccentTintHover : Theme.AccentTint;
                using (var fill = new SolidBrush(fillColor)) g.FillPath(fill, path);
                borderColor = _hover ? Color.FromArgb(58, 118, 92) : Theme.AccentBorder;
                textColor = Color.FromArgb(195, 247, 216);
                iconColor = Theme.Accent3;
            }
            else if (Kind == ButtonKind.Danger)
            {
                var fillColor = _pressed ? Color.FromArgb(48, 23, 25) : _hover ? Color.FromArgb(60, 28, 31) : Color.FromArgb(39, 21, 23);
                using (var fill = new SolidBrush(fillColor)) g.FillPath(fill, path);
                borderColor = _hover ? Color.FromArgb(140, 62, 68) : Color.FromArgb(94, 43, 48);
                textColor = Color.FromArgb(254, 202, 202);
                iconColor = Color.FromArgb(252, 165, 165);
            }
            else
            {
                var fillColor = _pressed ? Color.FromArgb(11, 26, 20) : _hover ? Color.FromArgb(17, 36, 28) : Color.FromArgb(13, 29, 22);
                using (var fill = new SolidBrush(fillColor)) g.FillPath(fill, path);
                borderColor = _hover ? Theme.BorderStrong : Theme.Border;
                textColor = Theme.Text2;
                iconColor = Theme.Text2;
            }
            using (var pen = new Pen(borderColor, 1f)) g.DrawPath(pen, path);
        }

        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundRect(new RectangleF(2.5f, 2.5f, Width - 6f, Height - 6f), Math.Max(2f, radius - 2f));
            using var pen = new Pen(Color.FromArgb(190, Theme.Accent3), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }

        float iconSize = 16f * scale;
        float gap = IconKind != IconKind.None && !string.IsNullOrEmpty(Text) ? 7f * scale : 0f;
        var textSize = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text, Font, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        float totalWidth = (IconKind != IconKind.None ? iconSize : 0f) + gap + textSize.Width;
        float startX = Math.Max(6f * scale, (Width - totalWidth) / 2f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (IconKind != IconKind.None)
        {
            IconPainter.Draw(g, IconKind, new RectangleF(startX, (Height - iconSize) / 2f, iconSize, iconSize), iconColor, 1.8f * scale);
        }
        if (!string.IsNullOrEmpty(Text))
        {
            var textRect = new Rectangle((int)Math.Round(startX + (IconKind != IconKind.None ? iconSize + gap : 0f)), 0, Math.Max(1, Width - (int)startX), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

internal sealed class NavButton : Button
{
    private bool _hover;
    private bool _pressed;
    private bool _selected;

    public IconKind IconKind { get; set; } = IconKind.None;

    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Invalidate(); } }
    }

    public NavButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = AppFonts.Nav;
        Height = 42;
        Cursor = Cursors.Hand;
        TextAlign = ContentAlignment.MiddleLeft;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs mevent) { base.OnMouseDown(mevent); _pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs mevent) { base.OnMouseUp(mevent); _pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        float radius = 10f * scale;
        using (var path = Theme.RoundRect(rect, radius))
        {
            if (_selected)
            {
                using var fill = new SolidBrush(_pressed ? Color.FromArgb(13, 42, 31) : Theme.SelectedBg);
                g.FillPath(fill, path);
                using var pen = new Pen(Theme.AccentBorder, 1f);
                g.DrawPath(pen, path);
            }
            else if (_hover)
            {
                using var fill = new SolidBrush(_pressed ? Color.FromArgb(10, 24, 18) : Theme.HoverBg);
                g.FillPath(fill, path);
            }
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_selected)
        {
            var bar = new RectangleF(3f * scale, (Height - 18f * scale) / 2f, 3f * scale, 18f * scale);
            using var path = Theme.RoundRect(bar, 1.5f * scale);
            using var fill = new SolidBrush(Theme.Accent);
            g.FillPath(fill, path);
        }
        var iconColor = _selected ? Theme.Accent3 : (_hover ? Theme.Text2 : Theme.Muted);
        var textColor = _selected ? Theme.Text : Theme.Text2;
        float iconSize = 17f * scale;
        float iconX = 16f * scale;
        IconPainter.Draw(g, IconKind, new RectangleF(iconX, (Height - iconSize) / 2f, iconSize, iconSize), iconColor, 1.7f * scale);
        var font = _selected ? AppFonts.NavBold : AppFonts.Nav;
        var textRect = new Rectangle((int)(iconX + iconSize + 10f * scale), 0, Math.Max(1, Width - (int)(iconX + iconSize + 16f * scale)), Height);
        TextRenderer.DrawText(g, Text, font, textRect, textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundRect(new RectangleF(2.5f, 2.5f, Width - 6f, Height - 6f), Math.Max(2f, radius - 2f));
            using var pen = new Pen(Color.FromArgb(190, Theme.Accent3), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class PillBadge : Control
{
    private bool _dot = true;

    public BadgeTone Tone { get; private set; } = BadgeTone.Neutral;

    public PillBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = AppFonts.SmallBold;
        Height = 24;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }

    public bool SetBadge(string text, BadgeTone tone, bool dot = true)
    {
        bool changed = Tone != tone || _dot != dot || !string.Equals(Text, text, StringComparison.Ordinal);
        Tone = tone;
        _dot = dot;
        if (!string.Equals(Text, text, StringComparison.Ordinal)) Text = text;
        if (changed)
        {
            UpdateSize();
            Invalidate();
        }
        return changed;
    }

    private void UpdateSize()
    {
        var scale = Theme.Scale(this);
        var textSize = TextRenderer.MeasureText(Text ?? "", Font, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int padX = (int)Math.Round(9 * scale);
        int dotPart = _dot ? (int)Math.Round(6 * scale) + (int)Math.Round(6 * scale) : 0;
        int w = padX * 2 + dotPart + textSize.Width + 2;
        int h = Math.Max(22, textSize.Height + (int)Math.Round(8 * scale));
        var next = new Size(w, h);
        if (Size != next) Size = next;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateSize(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateSize(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Theme.FillRoundRect(g, rect, Height / 2f, ToneColors.Background(Tone), ToneColors.Border(Tone));
        float x = 9f * scale;
        if (_dot)
        {
            float dot = 6f * scale;
            using var brush = new SolidBrush(ToneColors.Dot(Tone));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(brush, x, (Height - dot) / 2f, dot, dot);
            x += dot + 6f * scale;
        }
        var textRect = new Rectangle((int)x, 0, Math.Max(1, Width - (int)x - (int)(6 * scale)), Height);
        TextRenderer.DrawText(g, Text ?? "", Font, textRect, ToneColors.Foreground(Tone),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class ToggleSwitch : Control
{
    private bool _checked;
    private bool _hover;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            AccessibleDescription = _checked ? "已开启" : "已关闭";
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(52, 28);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        AccessibleDescription = "已关闭";
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Checked = !Checked;
        if (CanFocus) Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
        {
            Checked = !Checked;
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        float trackHeight = Math.Min(Height - 2f, 24f * scale);
        var track = new RectangleF(0.5f, (Height - trackHeight) / 2f, Width - 1f, trackHeight);
        Color fill = _checked
            ? (_hover ? Theme.Accent : Theme.Accent2)
            : (_hover ? Color.FromArgb(35, 58, 48) : Color.FromArgb(27, 46, 38));
        Color border = _checked ? Theme.Accent : Theme.BorderStrong;
        Theme.FillRoundRect(g, track, trackHeight / 2f, fill, border);

        float pad = 3f * scale;
        float knob = Math.Max(1f, trackHeight - pad * 2f);
        float knobX = _checked ? track.Right - pad - knob : track.Left + pad;
        using (var knobBrush = new SolidBrush(_checked ? Theme.AccentInk : Theme.Text2))
            g.FillEllipse(knobBrush, knobX, track.Top + pad, knob, knob);

        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundRect(new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f), Math.Min(Height / 2f, 8f * scale));
            using var pen = new Pen(Color.FromArgb(190, Theme.Accent3), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class MetricTile : Control
{
    private string _title = "";
    private string _value = "";
    private string _meta = "";

    public Color ValueColor { get; set; } = Theme.Text;

    public MetricTile()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 78;
        Margin = new Padding(0, 0, 8, 0);
    }

    public void SetContent(string title, string value, string meta, Color? valueColor = null)
    {
        var color = valueColor ?? Theme.Text;
        if (_title == title && _value == value && _meta == meta && ValueColor == color) return;
        _title = title;
        _value = value;
        _meta = meta;
        ValueColor = color;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Theme.FillRoundRect(g, rect, 10f * scale, Theme.InputBg, Theme.Divider);
        int padX = (int)Math.Round(12 * scale);
        int y = (int)Math.Round(10 * scale);
        var titleRect = new Rectangle(padX, y, Math.Max(1, Width - padX * 2), (int)Math.Round(18 * scale));
        TextRenderer.DrawText(g, _title, AppFonts.Small, titleRect, Theme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        y = (int)Math.Round(28 * scale);
        var valueRect = new Rectangle(padX, y, Math.Max(1, Width - padX * 2), (int)Math.Round(28 * scale));
        TextRenderer.DrawText(g, _value, AppFonts.MetricValue, valueRect, ValueColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        y = (int)Math.Round(56 * scale);
        var metaRect = new Rectangle(padX, y, Math.Max(1, Width - padX * 2), (int)Math.Round(16 * scale));
        TextRenderer.DrawText(g, _meta, AppFonts.Small, metaRect, Theme.Faint,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class WrappedLabel : Label
{
    public WrappedLabel()
    {
        AutoSize = false;
        TextAlign = ContentAlignment.TopLeft;
        UseMnemonic = false;
        Margin = new Padding(0);
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
    }

    private int MeasureHeight(int width)
    {
        if (width <= 0) return 0;
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
        var size = TextRenderer.MeasureText(Text ?? "", Font, new Size(width, 0), flags);
        return Math.Max(1, size.Height + 2);
    }

    private void UpdateHeight()
    {
        if (Width <= 0) return;
        int h = MeasureHeight(Width);
        if (Height != h)
        {
            Height = h;
            Parent?.PerformLayout();
        }
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateHeight(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); UpdateHeight(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateHeight(); }
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); UpdateHeight(); }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = proposedSize.Width > 0 && proposedSize.Width < int.MaxValue ? proposedSize.Width - Margin.Horizontal : 600;
        return new Size(Math.Max(1, width), MeasureHeight(width));
    }
}

internal sealed class RoundedTextField : Panel
{
    public TextBox Box { get; }

    public RoundedTextField()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Theme.Bg;
        Padding = new Padding(0);
        Box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            BackColor = Theme.InputBg,
            ForeColor = Theme.Text2,
            Font = AppFonts.Mono,
            TabStop = true,
        };
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
        Controls.Add(Box);
        Height = 34;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Box == null) return;
        float factor = Theme.Scale(this);
        int padX = (int)Math.Round(11 * factor);
        int h = Box.PreferredHeight;
        Box.SetBounds(padX, Math.Max(0, (Height - h) / 2), Math.Max(10, Width - padX * 2), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        var border = Box.Focused ? Theme.AccentBorder : Theme.Border;
        Theme.FillRoundRect(g, rect, 9f * scale, Theme.InputBg, border);
    }
}

internal sealed class DropdownItem
{
    public object? Value { get; set; }
    public string Text { get; set; } = "";
}

internal sealed class ThemedDropDown : Control
{
    private readonly List<DropdownItem> _items = new();
    private readonly ContextMenuStrip _menu = new();
    private int _selectedIndex = -1;
    private bool _hover;
    private bool _pressed;
    private bool _open;

    public event EventHandler? SelectedValueChanged;

    public object? SelectedValue
    {
        get => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex].Value : null;
        set
        {
            int index = -1;
            for (int i = 0; i < _items.Count; i++)
            {
                if (Equals(_items[i].Value, value)) { index = i; break; }
            }
            if (_selectedIndex == index) return;
            _selectedIndex = index;
            Invalidate();
        }
    }

    public int SelectedIndex => _selectedIndex;

    public ThemedDropDown()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Font = AppFonts.Small;
        Height = 34;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.ComboBox;
        _menu.Renderer = new DarkMenuRenderer();
        _menu.BackColor = Theme.InputBg;
        _menu.ForeColor = Theme.Text;
        _menu.ShowImageMargin = false;
        _menu.ShowCheckMargin = false;
        _menu.Font = AppFonts.Small;
        _menu.Closed += (_, _) => { _open = false; Invalidate(); };
    }

    public void SetItems(IEnumerable<DropdownItem> items, object? selectedValue)
    {
        _items.Clear();
        _items.AddRange(items);
        _selectedIndex = -1;
        if (selectedValue != null)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (Equals(_items[i].Value, selectedValue)) { _selectedIndex = i; break; }
            }
        }
        if (_selectedIndex < 0 && _items.Count > 0) _selectedIndex = 0;
        Invalidate();
    }

    private void OpenMenu()
    {
        if (!Enabled || _items.Count == 0) return;
        _menu.Items.Clear();
        for (int i = 0; i < _items.Count; i++)
        {
            int index = i;
            var item = new ToolStripMenuItem(_items[i].Text)
            {
                Font = i == _selectedIndex ? AppFonts.SmallBold : AppFonts.Small,
                ForeColor = i == _selectedIndex ? Theme.Accent3 : Theme.Text2,
                AutoSize = false,
                Width = Math.Max(120, Width - 4),
                Height = 30,
            };
            item.Click += (_, _) =>
            {
                if (_selectedIndex == index) return;
                _selectedIndex = index;
                Invalidate();
                SelectedValueChanged?.Invoke(this, EventArgs.Empty);
            };
            _menu.Items.Add(item);
        }
        _open = true;
        Invalidate();
        _menu.MinimumSize = new Size(Width, 0);
        _menu.Show(this, new Point(0, Height + 2));
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _pressed = true;
        Invalidate();
        OpenMenu();
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled) return;
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || (e.Alt && e.KeyCode == Keys.Down))
        {
            OpenMenu();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
        {
            if (_items.Count == 0) return;
            int next = _selectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
            if (next < 0) next = _items.Count - 1;
            if (next >= _items.Count) next = 0;
            if (next != _selectedIndex)
            {
                _selectedIndex = next;
                Invalidate();
                SelectedValueChanged?.Invoke(this, EventArgs.Empty);
            }
            e.Handled = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        var fill = !Enabled ? Color.FromArgb(11, 23, 18) : (_pressed ? Color.FromArgb(6, 18, 13) : _hover ? Color.FromArgb(10, 27, 20) : Theme.InputBg);
        var border = !Enabled ? Theme.Border : (Focused || _open ? Theme.AccentBorder : _hover ? Theme.BorderStrong : Theme.Border);
        Theme.FillRoundRect(g, rect, 9f * scale, fill, border);
        string text = _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex].Text : "—";
        var textRect = new Rectangle((int)Math.Round(11 * scale), 0, Math.Max(1, Width - (int)Math.Round(34 * scale)), Height);
        TextRenderer.DrawText(g, text, Font, textRect, Enabled ? Theme.Text2 : Theme.Faint,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cx = Width - 16f * scale;
        float cy = Height / 2f;
        using var chevron = new Pen(Enabled ? Theme.Muted : Theme.Faint, 1.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(chevron, new[]
        {
            new PointF(cx - 4f * scale, cy - 2f * scale),
            new PointF(cx, cy + 2.5f * scale),
            new PointF(cx + 4f * scale, cy - 2f * scale),
        });
        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundRect(new RectangleF(2.5f, 2.5f, Width - 6f, Height - 6f), Math.Max(2f, 9f * scale - 2f));
            using var pen = new Pen(Color.FromArgb(190, Theme.Accent3), 1f) { DashStyle = DashStyle.Dot };
            g.DrawPath(pen, path);
        }
    }
}

internal sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Theme.AccentBorder;
    public override Color MenuItemSelected => Theme.AccentTintHover;
    public override Color MenuItemSelectedGradientBegin => Theme.AccentTintHover;
    public override Color MenuItemSelectedGradientEnd => Theme.AccentTintHover;
    public override Color MenuItemPressedGradientBegin => Theme.AccentTint;
    public override Color MenuItemPressedGradientEnd => Theme.AccentTint;
    public override Color ToolStripDropDownBackground => Theme.InputBg;
    public override Color ImageMarginGradientBegin => Theme.InputBg;
    public override Color ImageMarginGradientMiddle => Theme.InputBg;
    public override Color ImageMarginGradientEnd => Theme.InputBg;
    public override Color SeparatorDark => Theme.Divider;
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Theme.InputBg);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border, 1f);
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var rect = new Rectangle(2, 0, Math.Max(1, e.Item.Width - 4), e.Item.Height);
        var fill = e.Item.Selected ? Theme.AccentTintHover : Theme.InputBg;
        Theme.FillRoundRect(e.Graphics, rect, 6f, fill);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? (e.Item.Selected ? Theme.Text : Theme.Text2) : Theme.Faint;
        base.OnRenderItemText(e);
    }
}

internal sealed class RouteListView : Control
{
    private readonly List<DomainResult> _rows = new();
    private bool _hasScan;
    private int _scroll;
    private int _maxScroll;
    private int _hoverRow = -1;
    private bool _dragging;
    private int _dragStartY;
    private int _dragStartScroll;

    public RouteListView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Height = 304;
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "优选线路";
    }

    public void SetResults(ScanResult? scan)
    {
        _rows.Clear();
        _hasScan = scan != null;
        if (scan != null) _rows.AddRange(scan.Domains);
        _scroll = 0;
        _hoverRow = -1;
        ComputeLayout();
        Invalidate();
    }

    private int TopPad => Theme.S(this, 8);
    private int BottomPad => Theme.S(this, 8);
    private int RowHeight => Theme.S(this, 62);
    private int ScrollbarWidth => Theme.S(this, 6);

    private Rectangle BodyRect => new Rectangle(0, TopPad, Math.Max(1, Width - ScrollbarWidth - Theme.S(this, 4)), Math.Max(1, Height - TopPad - BottomPad));
    private int ContentHeight => _rows.Count * RowHeight;

    private void ComputeLayout()
    {
        int viewport = BodyRect.Height;
        _maxScroll = Math.Max(0, ContentHeight - viewport);
        _scroll = Math.Max(0, Math.Min(_maxScroll, _scroll));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ComputeLayout();
    }

    private void ScrollBy(int delta)
    {
        if (_maxScroll <= 0) return;
        int next = Math.Max(0, Math.Min(_maxScroll, _scroll + delta));
        if (next == _scroll) return;
        _scroll = next;
        Invalidate();
    }

    private RectangleF ThumbRect()
    {
        if (_maxScroll <= 0) return RectangleF.Empty;
        float scale = Theme.Scale(this);
        float trackTop = TopPad;
        float trackHeight = Math.Max(1, Height - TopPad - BottomPad);
        float totalHeight = ContentHeight;
        float thumbHeight = Math.Max(32f * scale, trackHeight * (BodyRect.Height / (float)Math.Max(1, totalHeight)));
        thumbHeight = Math.Min(thumbHeight, trackHeight);
        float travel = Math.Max(0, trackHeight - thumbHeight);
        float top = trackTop + travel * (_scroll / (float)_maxScroll);
        return new RectangleF(Width - ScrollbarWidth - 2f * scale, top, ScrollbarWidth, thumbHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var outer = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Theme.FillRoundRect(g, outer, 10f * scale, Theme.InputBg, Theme.Divider);
        if (!_hasScan || _rows.Count == 0)
        {
            DrawEmptyState(g, scale);
            DrawFocusRing(g, scale);
            return;
        }
        var body = BodyRect;
        var state = g.Save();
        g.SetClip(body);
        int rowX = Theme.S(this, 8);
        int rowWidth = Math.Max(40, Width - ScrollbarWidth - Theme.S(this, 18));
        for (int i = 0; i < _rows.Count; i++)
        {
            int top = TopPad + i * RowHeight - _scroll;
            if (top + RowHeight < body.Top || top > body.Bottom) continue;
            var rowRect = new Rectangle(rowX, top, rowWidth, RowHeight);
            if (i == _hoverRow)
            {
                Theme.FillRoundRect(g, rowRect, 8f * scale, Color.FromArgb(19, 39, 30));
            }
            DrawRow(g, _rows[i], rowRect, scale, i == _rows.Count - 1);
        }
        g.Restore(state);
        DrawScrollbar(g, scale);
        DrawFocusRing(g, scale);
    }

    private void DrawFocusRing(Graphics g, float scale)
    {
        if (!Focused || !ShowFocusCues) return;
        using var path = Theme.RoundRect(new RectangleF(2.5f, 2.5f, Width - 6f, Height - 6f), Math.Max(2f, 10f * scale - 2f));
        using var pen = new Pen(Color.FromArgb(190, Theme.Accent3), 1f) { DashStyle = DashStyle.Dot };
        g.DrawPath(pen, path);
    }

    private void DrawEmptyState(Graphics g, float scale)
    {
        float cx = Width / 2f;
        float cy = Height / 2f;
        float icon = 28f * scale;
        IconPainter.Draw(g, IconKind.Shield, new RectangleF(cx - icon / 2f, cy - 42f * scale, icon, icon), Theme.Muted, 1.6f * scale);
        var titleRect = new Rectangle((int)(cx - 150 * scale), (int)(cy - 4f * scale), (int)(300 * scale), (int)(24 * scale));
        TextRenderer.DrawText(g, "还没有测速结果", AppFonts.BaseBold, titleRect, Theme.Text2,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var subRect = new Rectangle((int)(cx - 190 * scale), (int)(cy + 20f * scale), (int)(380 * scale), (int)(22 * scale));
        TextRenderer.DrawText(g, "点击「一键加速」或「仅测速」开始测速", AppFonts.Small, subRect, Theme.Faint,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    private void DrawRow(Graphics g, DomainResult d, Rectangle rowRect, float scale, bool last)
    {
        int padX = Theme.S(this, 4);
        int lineH = Theme.S(this, 22);
        int firstTop = rowRect.Top + Theme.S(this, 9);
        int secondTop = rowRect.Top + Theme.S(this, 34);

        string badgeText = !d.Ok ? "不可用" : (d.TlsOnly ? "仅 TLS" : "可用");
        BadgeTone tone = !d.Ok ? BadgeTone.Danger : (d.TlsOnly ? BadgeTone.Warn : BadgeTone.Success);
        var badgeFont = AppFonts.SmallBold;
        var badgeSize = TextRenderer.MeasureText(badgeText, badgeFont, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int padBadgeX = Theme.S(this, 8);
        int badgeW = Math.Min(rowRect.Width / 2, badgeSize.Width + padBadgeX * 2);
        int badgeH = Math.Min(lineH, badgeSize.Height + Theme.S(this, 5));
        var badgeRect = new RectangleF(rowRect.Right - badgeW - padX, firstTop + (lineH - badgeH) / 2f, badgeW, badgeH);
        Theme.FillRoundRect(g, badgeRect, badgeH / 2f, ToneColors.Background(tone), ToneColors.Border(tone));
        TextRenderer.DrawText(g, badgeText, badgeFont, Rectangle.Round(badgeRect), ToneColors.Foreground(tone),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        int domainW = Math.Max(1, rowRect.Width - badgeW - padX * 2 - Theme.S(this, 8));
        var domainRect = new Rectangle(rowRect.Left + padX, firstTop, domainW, lineH);
        TextRenderer.DrawText(g, d.Domain, AppFonts.BaseBold, domainRect, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        if (d.Ok && !string.IsNullOrEmpty(d.Ip))
        {
            int latencyW = Math.Min(Theme.S(this, 132), Math.Max(Theme.S(this, 84), rowRect.Width / 3));
            int ipMaxW = Math.Max(Theme.S(this, 80), rowRect.Width - latencyW - padX * 3);
            var ipSize = TextRenderer.MeasureText(d.Ip, AppFonts.Mono, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            int ipW = Math.Min(ipMaxW, Math.Max(Theme.S(this, 44), ipSize.Width + Theme.S(this, 14)));
            var chip = new RectangleF(rowRect.Left + padX, secondTop + Theme.S(this, 1), ipW, lineH - Theme.S(this, 2));
            Theme.FillRoundRect(g, chip, 6f * scale, Theme.SurfaceAlt, Theme.Divider);
            var ipRect = new Rectangle((int)chip.X + Theme.S(this, 7), (int)chip.Y, Math.Max(1, (int)chip.Width - Theme.S(this, 11)), (int)chip.Height);
            TextRenderer.DrawText(g, d.Ip, AppFonts.Mono, ipRect, Color.FromArgb(189, 247, 213),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

            var latencyCell = new Rectangle(rowRect.Right - latencyW - padX, secondTop, latencyW, lineH);
            DrawLatency(g, d, latencyCell, scale);
        }
        else
        {
            string err = string.IsNullOrWhiteSpace(d.Error) ? "未通过验证" : d.Error;
            var errRect = new Rectangle(rowRect.Left + padX, secondTop, Math.Max(1, rowRect.Width - padX * 2), lineH);
            TextRenderer.DrawText(g, err, AppFonts.Small, errRect, Theme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        if (!last)
        {
            using var pen = new Pen(Theme.Divider, 1f);
            g.DrawLine(pen, rowRect.Left + Theme.S(this, 4), rowRect.Bottom - 1, rowRect.Right - Theme.S(this, 4), rowRect.Bottom - 1);
        }
    }

    private void DrawLatency(Graphics g, DomainResult d, Rectangle cell, float scale)
    {
        int cy = cell.Top + cell.Height / 2;
        string label = $"{d.LatencyMs} ms";
        var labelSize = TextRenderer.MeasureText(label, AppFonts.Mono, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        int labelW = Math.Min(Math.Max(Theme.S(this, 46), labelSize.Width + 2), cell.Width);
        int barW = Math.Max(0, cell.Width - labelW - Theme.S(this, 6));
        if (barW >= Theme.S(this, 12))
        {
            int barH = Theme.S(this, 5);
            var track = new RectangleF(cell.X, cy - barH / 2f, barW, barH);
            Theme.FillRoundRect(g, track, barH / 2f, Theme.AccentTint);
            Color barColor = d.LatencyMs <= 300 ? Theme.Accent : d.LatencyMs <= 800 ? Theme.Warn : Theme.Danger;
            float ratio = Math.Max(0.16f, Math.Min(1f, 1.12f - d.LatencyMs / 1800f));
            var fill = new RectangleF(track.X, track.Y, Math.Max(barH, track.Width * ratio), track.Height);
            Theme.FillRoundRect(g, fill, barH / 2f, barColor);
        }
        var labelRect = new Rectangle(cell.Right - labelW, cell.Top, labelW, cell.Height);
        TextRenderer.DrawText(g, label, AppFonts.Mono, labelRect, Color.FromArgb(209, 250, 229),
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }

    private void DrawScrollbar(Graphics g, float scale)
    {
        var thumb = ThumbRect();
        if (thumb.IsEmpty) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float trackX = thumb.X;
        float trackTop = TopPad;
        float trackHeight = Math.Max(1, Height - TopPad - BottomPad);
        var track = new RectangleF(trackX, trackTop, thumb.Width, trackHeight);
        Theme.FillRoundRect(g, track, thumb.Width / 2f, Color.FromArgb(14, 31, 24));
        Theme.FillRoundRect(g, thumb, thumb.Width / 2f, _dragging ? Theme.Accent : Theme.BorderStrong);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(-e.Delta);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Down) { ScrollBy(RowHeight); e.Handled = true; }
        else if (e.KeyCode == Keys.Up) { ScrollBy(-RowHeight); e.Handled = true; }
        else if (e.KeyCode == Keys.PageDown) { ScrollBy(BodyRect.Height); e.Handled = true; }
        else if (e.KeyCode == Keys.PageUp) { ScrollBy(-BodyRect.Height); e.Handled = true; }
        else if (e.KeyCode == Keys.Home) { _scroll = 0; Invalidate(); e.Handled = true; }
        else if (e.KeyCode == Keys.End) { _scroll = _maxScroll; Invalidate(); e.Handled = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            var thumb = ThumbRect();
            if (thumb.IsEmpty) return;
            float trackHeight = Math.Max(1, Height - TopPad - BottomPad);
            float travel = Math.Max(1, trackHeight - thumb.Height);
            int delta = (int)Math.Round((e.Y - _dragStartY) / travel * _maxScroll);
            int next = Math.Max(0, Math.Min(_maxScroll, _dragStartScroll + delta));
            if (next != _scroll) { _scroll = next; Invalidate(); }
            return;
        }
        int row = -1;
        var body = BodyRect;
        if (_hasScan && e.Y >= body.Top && e.Y < body.Bottom && e.X < Width - ScrollbarWidth - Theme.S(this, 6))
        {
            int index = (e.Y - body.Top + _scroll) / Math.Max(1, RowHeight);
            if (index >= 0 && index < _rows.Count) row = index;
        }
        if (row != _hoverRow)
        {
            _hoverRow = row;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverRow != -1) { _hoverRow = -1; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || _maxScroll <= 0) return;
        var thumb = ThumbRect();
        if (thumb.IsEmpty) return;
        if (e.X >= Width - ScrollbarWidth - Theme.S(this, 8))
        {
            if (e.Y >= thumb.Top && e.Y <= thumb.Bottom)
            {
                _dragging = true;
                _dragStartY = e.Y;
                _dragStartScroll = _scroll;
                Capture = true;
            }
            else
            {
                float trackTop = TopPad;
                float trackHeight = Math.Max(1, Height - TopPad - BottomPad - thumb.Height);
                float ratio = trackHeight > 0 ? (e.Y - trackTop - thumb.Height / 2f) / trackHeight : 0;
                ratio = Math.Max(0, Math.Min(1, ratio));
                _scroll = (int)Math.Round(ratio * _maxScroll);
                Invalidate();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Invalidate();
        }
    }
}

internal sealed class SlimProgress : Control
{
    private int _value;
    private bool _indeterminate;

    public int Value
    {
        get => _value;
        set { int v = Math.Max(0, Math.Min(100, value)); if (_value != v) { _value = v; Invalidate(); } }
    }

    public bool Indeterminate
    {
        get => _indeterminate;
        set { if (_indeterminate != value) { _indeterminate = value; Invalidate(); } }
    }

    public SlimProgress()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 8;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(0, 0, Width, Height);
        using (var path = Theme.RoundRect(track, Height / 2f))
        {
            using var brush = new SolidBrush(Theme.AccentTint);
            g.FillPath(brush, path);
            float ratio = _indeterminate ? 0.32f : Math.Max(0f, Math.Min(1f, _value / 100f));
            if (ratio <= 0.001f) return;
            var fill = new RectangleF(0, 0, Math.Max(Height, Width * ratio), Height);
            var state = g.Save();
            g.SetClip(path);
            using var fillBrush = new LinearGradientBrush(fill, Theme.Accent2, Theme.Accent3, LinearGradientMode.Horizontal);
            g.FillRectangle(fillBrush, fill);
            g.Restore(state);
        }
    }
}

internal sealed class StatusBar : Control
{
    private string _message = "就绪";
    private string _footer = "";
    private BadgeTone _tone = BadgeTone.Neutral;

    public StatusBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.SidebarBottom;
        Height = 34;
        AccessibleRole = AccessibleRole.StatusBar;
    }

    public void SetMessage(string message, BadgeTone tone)
    {
        _message = string.IsNullOrWhiteSpace(message) ? "就绪" : message;
        _tone = tone;
        AccessibleName = _message;
        Invalidate();
    }

    public void SetFooter(string footer)
    {
        _footer = footer ?? "";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.SidebarBottom);
        using (var pen = new Pen(Theme.Divider, 1f)) g.DrawLine(pen, 0, 0, Width, 0);
        float scale = Theme.Scale(this);
        float dot = 6f * scale;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(ToneColors.Dot(_tone)))
            g.FillEllipse(brush, 16f * scale, (Height - dot) / 2f, dot, dot);
        int footerWidth = 0;
        if (!string.IsNullOrEmpty(_footer))
        {
            var fs = TextRenderer.MeasureText(_footer, AppFonts.Small, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            footerWidth = fs.Width;
            var footerRect = new Rectangle(Width - footerWidth - (int)(18 * scale), 0, footerWidth + 2, Height);
            TextRenderer.DrawText(g, _footer, AppFonts.Small, footerRect, Theme.Faint,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        int textX = (int)(16 * scale + dot + 8 * scale);
        int maxTextWidth = Math.Max(20, Width - textX - footerWidth - (int)(32 * scale));
        var messageRect = new Rectangle(textX, 0, maxTextWidth, Height);
        TextRenderer.DrawText(g, _message, AppFonts.Small, messageRect, _tone == BadgeTone.Neutral ? Theme.Text2 : ToneColors.Foreground(_tone),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class PageHeader : Panel
{
    private readonly Label _title = new();
    private readonly Label _subtitle = new();
    private readonly PillBadge _status = new();

    public PillBadge StatusBadge => _status;

    public PageHeader()
    {
        BackColor = Theme.Bg;
        Height = 76;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        _title.AutoSize = true;
        _title.Font = AppFonts.PageTitle;
        _title.ForeColor = Theme.Text;
        _title.BackColor = Theme.Bg;
        _title.UseMnemonic = false;
        _subtitle.AutoSize = true;
        _subtitle.Font = AppFonts.Small;
        _subtitle.ForeColor = Theme.Muted;
        _subtitle.BackColor = Theme.Bg;
        _subtitle.UseMnemonic = false;
        Controls.Add(_title);
        Controls.Add(_subtitle);
        Controls.Add(_status);
    }

    public void SetPage(string title, string subtitle)
    {
        _title.Text = title;
        _subtitle.Text = subtitle;
        PerformLayout();
    }

    public void SetStatus(string text, BadgeTone tone, bool dot = true)
    {
        if (_status.SetBadge(text, tone, dot)) PositionChildren();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        PositionChildren();
    }

    private void PositionChildren()
    {
        float scale = Theme.Scale(this);
        _title.Location = new Point((int)(24 * scale), (int)(13 * scale));
        _subtitle.Location = new Point((int)(24 * scale), (int)(45 * scale));
        int x = Width - _status.Width - (int)(24 * scale);
        _status.Location = new Point(Math.Max((int)(24 * scale), x), (int)(25 * scale));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Divider, 1f);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

internal sealed class SidebarPanel : Panel
{
    private readonly List<Control> _nav = new();
    private Control? _footer;

    public SidebarPanel()
    {
        BackColor = Theme.SidebarBottom;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
    }

    public void Configure(IEnumerable<Control> nav, Control footer)
    {
        _nav.Clear();
        foreach (var c in nav)
        {
            _nav.Add(c);
            Controls.Add(c);
        }
        _footer = footer;
        Controls.Add(footer);
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        float scale = Theme.Scale(this);
        int x = (int)(12 * scale);
        int w = Math.Max(80, Width - x * 2);
        int y = (int)(94 * scale);
        int h = (int)(42 * scale);
        int gap = (int)(8 * scale);
        foreach (var c in _nav)
        {
            c.SetBounds(x, y, w, h);
            y += h + gap;
        }
        if (_footer != null)
        {
            int fh = (int)(64 * scale);
            int fy = Math.Max(y + (int)(16 * scale), Height - (int)(18 * scale) - fh);
            _footer.SetBounds(x, fy, w, fh);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        using (var brush = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), Theme.SidebarTop, Theme.SidebarBottom, LinearGradientMode.Vertical))
            g.FillRectangle(brush, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        float scale = Theme.Scale(this);
        using (var pen = new Pen(Color.FromArgb(20, 43, 33), 1f)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        float logoSize = 36f * scale;
        var logoRect = new RectangleF(18f * scale, 22f * scale, logoSize, logoSize);
        IconPainter.DrawLogo(g, logoRect);
        var titleRect = new Rectangle((int)(62 * scale), (int)(20 * scale), Math.Max(1, Width - (int)(72 * scale)), (int)(22 * scale));
        TextRenderer.DrawText(g, "GitHubGreen", AppFonts.Brand, titleRect, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        var subRect = new Rectangle((int)(62 * scale), (int)(42 * scale), Math.Max(1, Width - (int)(70 * scale)), (int)(18 * scale));
        TextRenderer.DrawText(g, "Windows · Hosts 加速", AppFonts.Small, subRect, Theme.Faint,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class SidebarFooter : Control
{
    private string _version = "";
    private string _platform = "";

    public SidebarFooter()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    public void SetInfo(string version, string platform)
    {
        if (_version == version && _platform == platform) return;
        _version = version;
        _platform = platform;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (Width <= 0 || Height <= 0) return;
        Theme.PaintBackdrop(this, g);
        float scale = Theme.Scale(this);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Theme.FillRoundRect(g, rect, 12f * scale, Theme.SurfaceAlt, Theme.Border);
        int pad = (int)(12 * scale);
        var line1 = new Rectangle(pad, (int)(10 * scale), Math.Max(1, Width - pad * 2), (int)(22 * scale));
        TextRenderer.DrawText(g, _version, AppFonts.BaseBold, line1, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        var platformSize = TextRenderer.MeasureText(_platform, AppFonts.Small, new Size(4096, 1024), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        var platformRect = new Rectangle(Width - pad - platformSize.Width - 2, (int)(10 * scale), platformSize.Width + 2, (int)(22 * scale));
        TextRenderer.DrawText(g, _platform, AppFonts.Small, platformRect, Theme.Faint,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        var line2 = new Rectangle(pad, (int)(34 * scale), Math.Max(1, Width - pad * 2), (int)(20 * scale));
        TextRenderer.DrawText(g, "仅 Hosts 模式", AppFonts.Small, line2, Theme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
}

internal class LayoutPanel : TableLayoutPanel
{
    public LayoutPanel()
    {
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0);
        Padding = new Padding(0);
    }
}

internal class StackPanel : LayoutPanel
{
    public StackPanel()
    {
        ColumnCount = 1;
        RowCount = 0;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
    }

    public void Add(Control control, int bottomMargin = 0)
    {
        control.Margin = new Padding(0, 0, 0, bottomMargin);
        RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(control, 0, RowCount - 1);
    }
}

internal sealed class TransparentFlow : FlowLayoutPanel
{
    public TransparentFlow()
    {
        BackColor = Color.Transparent;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = false;
        Margin = new Padding(0);
        Padding = new Padding(0);
    }
}
