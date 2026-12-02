using System.Drawing.Drawing2D;
using BtBattery;

namespace CalWidget;

/// <summary>
/// A meeting reminder card shown above the tray: title, time, and Join / Snooze / Dismiss buttons.
/// It never takes focus away from what you're doing, and closes itself when the event ends.
/// </summary>
sealed class ReminderPopup : Form
{
    const int W = 360, H = 138;
    public const int SnoozeMinutes = 5;

    public CalEvent Event { get; }
    public event Action<ReminderPopup>? Snoozed;

    readonly System.Windows.Forms.Timer _tick = new() { Interval = 15_000 };
    readonly List<(Rectangle R, string Key, Action Click)> _hits = new();
    string? _hover;

    public ReminderPopup(CalEvent ev)
    {
        Event = ev;
        Text = "Calendar reminder";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        _tick.Tick += (_, _) => { if (DateTime.Now >= Event.End) Close(); else Invalidate(); };
        _tick.Start();
    }

    // Tool window (no taskbar button/Alt-Tab), topmost, and never activated, so typing isn't interrupted.
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x8 | 0x08000000; return cp; }
    }
    protected override bool ShowWithoutActivation => true;

    float S => DeviceDpi / 96f;
    int Px(float v) => (int)Math.Round(v * S);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.StyleWindow(Handle, Theme.AppsDark);
    }

    /// <summary>Places the card at the bottom-right of the main screen, <paramref name="slot"/> cards up from the bottom.</summary>
    public void Place(int slot)
    {
        var wa = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = new Size(Px(W), Px(H));
        Bounds = new Rectangle(wa.Right - size.Width - Px(12), wa.Bottom - (size.Height + Px(10)) * (slot + 1) - Px(2), size.Width, size.Height);
    }

    string When()
    {
        var now = DateTime.Now;
        if (Event.Start <= now) return "Now";
        int mins = (int)Math.Ceiling((Event.Start - now).TotalMinutes);
        return $"In {mins} min"; // same wording as the taskbar strip
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var p = Palette.Get(Theme.AppsDark);
        g.Clear(p.Background);
        _hits.Clear();

        const TextFormatFlags L = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                  TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                  TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        int x = Px(18), right = Width - Px(14);

        // Calendar colour stripe down the left edge.
        using (var b = new SolidBrush(Event.Color)) g.FillRectangle(b, 0, 0, Px(4), Height);

        using var small = new Font("Segoe UI Semibold", 11.5f * S, GraphicsUnit.Pixel);
        using var title = new Font("Segoe UI Semibold", 15f * S, GraphicsUnit.Pixel);
        using var sub = new Font("Segoe UI", 12f * S, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, $"{When()} · {Event.Calendar}", small, new Rectangle(x, Px(12), right - x - Px(30), Px(18)), p.Accent, L);
        Button(g, p, new Rectangle(right - Px(26), Px(8), Px(26), Px(26)), "", "close", Close, iconOnly: true);
        TextRenderer.DrawText(g, Event.Title, title, new Rectangle(x, Px(32), right - x, Px(24)), p.Text, L);
        var line = $"{Event.Start:t}–{Event.End:t}" + (Event.Location != null ? " · " + Event.Location : "");
        TextRenderer.DrawText(g, line, sub, new Rectangle(x, Px(58), right - x, Px(18)), p.SubText, L);

        int by = Height - Px(46), bx = x;
        if (Event.Link is string link)
        {
            Button(g, p, new Rectangle(bx, by, Px(84), Px(32)), "Join", "join", () => { CalendarService.OpenLink(link); Close(); }, accent: true);
            bx += Px(92);
        }
        Button(g, p, new Rectangle(bx, by, Px(112), Px(32)), $"Snooze {SnoozeMinutes} min", "snooze", () => { Snoozed?.Invoke(this); Close(); });
        bx += Px(120);
        Button(g, p, new Rectangle(bx, by, Px(84), Px(32)), "Dismiss", "dismiss", Close);

        void Button(Graphics gr, Palette pal, Rectangle r, string text, string key, Action click, bool accent = false, bool iconOnly = false)
        {
            _hits.Add((r, key, click));
            bool hover = _hover == key;
            var bg = accent ? pal.Accent : iconOnly ? (hover ? pal.Hover : Color.Empty) : pal.Chip;
            if (hover && !iconOnly) bg = Theme.Mix(bg, pal.Text, accent ? 0.15f : 0.08f);
            if (bg != Color.Empty)
            {
                using var bb = new SolidBrush(bg);
                using var path = Theme.Rounded(r, 5 * S);
                gr.FillPath(bb, path);
            }
            var fg = accent ? (Theme.AppsDark ? Color.FromArgb(20, 20, 20) : Color.White) : pal.Text;
            using var f = iconOnly ? new Font(Theme.IconFont, 10f * S, GraphicsUnit.Pixel) : new Font("Segoe UI Semibold", 12f * S, GraphicsUnit.Pixel);
            TextRenderer.DrawText(gr, text, f, r, fg, C);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var key = _hits.LastOrDefault(h => h.R.Contains(e.Location)).Key;
        if (key != _hover) { _hover = key; Cursor = key != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null) { _hover = null; Invalidate(); }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _hits.LastOrDefault(h => h.R.Contains(e.Location)) is { Click: not null } hit) hit.Click();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tick.Stop();
        _tick.Dispose();
        base.OnFormClosed(e);
    }
}
