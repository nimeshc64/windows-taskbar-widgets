using System.Drawing.Drawing2D;
using BtBattery;

namespace CalWidget;

sealed class CalWidget : TaskbarStrip
{
    const string CalendarGlyph = "";

    readonly CalendarService _svc;
    readonly CalSettings _settings;
    Rectangle _icon, _text, _join;
    CalEvent? _joinEv; // a meeting with a link that starts within 10 minutes or is under way

    static readonly TimeSpan JoinLead = TimeSpan.FromMinutes(10);

    public CalWidget(CalendarService svc, CalSettings settings, ContextMenuStrip menu) : base("Calendar Widget", menu)
    {
        _svc = svc;
        _settings = settings;
    }

    protected override string[] NeighborTitles => new[]
    {
        "System Tools Widget", "Network Widget", "Developer Tools Widget", "Now Playing Widget",
        "System Monitor Widget", "Audio Control Widget", "Bluetooth Battery Widget",
    };
    protected override Point? SavedLocation =>
        _settings.WidgetX is int x && _settings.WidgetY is int y ? new Point(x, y) : null;
    protected override void SaveLocation(Point? p) { _settings.WidgetX = p?.X; _settings.WidgetY = p?.Y; _settings.Save(); }

    protected override string CompactGlyph => CalendarGlyph;
    protected override Color CompactColor => NextSoon ? AccentColor : Fg;

    bool NextSoon => _svc.Next(DateTime.Now) is { } n && n.Start - DateTime.Now <= TimeSpan.FromMinutes(15);

    public void UpdateView()
    {
        _joinEv = _svc.Joinable(DateTime.Now, JoinLead);
        Relayout();
        Invalidate();
        Hover.Refresh();
    }

    Font TitleFont() => new("Segoe UI Semibold", 11.5f * S, GraphicsUnit.Pixel);
    Font SubFont() => new("Segoe UI", 10.5f * S, GraphicsUnit.Pixel);
    const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                                  TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
    const TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    string Line1 => DateTime.Now.ToString("ddd, MMM d");

    string Line2
    {
        get
        {
            if (!_settings.ShowNextEvent) return "";
            var now = DateTime.Now;
            var next = _svc.Next(now);
            if (next == null || next.Start.Date > now.Date.AddDays(1)) return "No upcoming events";
            if (next.Start <= now) return "Now · " + next.Title;
            var until = next.Start - now;
            string when = until.TotalMinutes < 60 ? $"in {Math.Max(1, (int)Math.Ceiling(until.TotalMinutes))} min"
                        : next.Start.Date == now.Date ? next.Start.ToString("t") : "Tomorrow " + next.Start.ToString("t");
            return $"{when} · {next.Title}";
        }
    }

    protected override int ContentWidth()
    {
        using var tf = TitleFont();
        using var sf = SubFont();
        int textW = Math.Max(TextRenderer.MeasureText(Line1, tf, Size.Empty, MeasureFlags).Width,
                             TextRenderer.MeasureText(Line2, sf, Size.Empty, MeasureFlags).Width);
        textW = Math.Clamp(textW, Px(60), Px(170));
        int x = Px(6);
        _icon = new Rectangle(x, (Px(34) - Px(24)) / 2, Px(24), Px(24));
        x += Px(24) + Px(8);
        _text = new Rectangle(x, 0, textW, Px(34));
        x += textW + Px(8);
        if (_joinEv != null)
        {
            _join = new Rectangle(x, (Px(34) - Px(24)) / 2, Px(46), Px(24));
            x = _join.Right + Px(6);
        }
        else _join = Rectangle.Empty;
        return x;
    }

    protected override void OnStripClick(Point location)
    {
        if (_joinEv?.Link is string link && Rectangle.Inflate(_join, Px(3), Px(5)).Contains(location)) CalendarService.OpenLink(link);
        else base.OnStripClick(location);
    }

    protected override void PaintStrip(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Bg);

        var accent = AccentColor;
        FillRounded(g, Theme.Mix(Bg, accent, Dark ? 0.35f : 0.2f), _icon, 5 * S);
        var top = new RectangleF(_icon.Left, _icon.Top, _icon.Width, 7 * S);
        using (var clip = Theme.Rounded(_icon, 5 * S))
        {
            g.SetClip(clip);
            using var b = new SolidBrush(accent);
            g.FillRectangle(b, top);
            g.ResetClip();
        }
        using (var dayFont = new Font("Segoe UI Semibold", 10.5f * S, GraphicsUnit.Pixel))
            TextRenderer.DrawText(g, DateTime.Now.Day.ToString(), dayFont,
                new Rectangle(_icon.Left, _icon.Top + (int)(6 * S), _icon.Width, _icon.Height - (int)(6 * S)), Fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        using var tf = TitleFont();
        using var sf = SubFont();
        var l2 = Line2;
        if (l2.Length > 0)
        {
            TextRenderer.DrawText(g, Line1, tf, new Rectangle(_text.Left, Px(3), _text.Width, Px(15)), Fg, Flags);
            TextRenderer.DrawText(g, l2, sf, new Rectangle(_text.Left, Px(17), _text.Width, Px(14)), NextSoon ? accent : Dim, Flags);
        }
        else TextRenderer.DrawText(g, Line1, tf, _text, Fg, Flags);

        if (!_join.IsEmpty)
        {
            FillRounded(g, accent, _join, 5 * S);
            using var jf = new Font("Segoe UI Semibold", 11f * S, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, "Join", jf, _join, Dark ? Color.FromArgb(20, 20, 20) : Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }
    }

    protected override HoverContent GetHoverContent()
    {
        var today = _svc.Day(DateTime.Today);
        var rows = today.Take(6).Select(ev => new HoverRow("", ev.Title,
            ev.AllDay ? "All day" : ev.Start.ToString("t"), ev.Color)).ToList();
        if (rows.Count == 0) rows.Add(new HoverRow("", "No events today", ""));
        string? more = today.Count > 6 ? $"+{today.Count - 6} more · " : "";
        string hint = _joinEv != null ? $"Click Join to open \"{_joinEv.Title}\"" : "Click to open the calendar";
        return new HoverContent(DateTime.Now.ToString("dddd, MMMM d"), rows, more + hint);
    }
}
