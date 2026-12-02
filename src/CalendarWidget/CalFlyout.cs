
using System.Globalization;
using BtBattery;

namespace CalWidget;

sealed class CalFlyout : FlyoutBase
{
    const int W = 880, Pad = 24, Cell = 66, Gap = 7, GridTop = 132, PanelW = 304, RowH = 54, Height0 = 600;
    const string GCal = "", GLeft = "", GRight = "", GClose = "", GAdd = "",
                 GRefresh = "", GClock = "", GVideo = "", GDelete = "";

    readonly CalendarService _svc;
    readonly CalSettings _settings;
    readonly TextBox _time = Box("Time"), _title = Box("New event"), _name = Box("Name (e.g. Work)"), _url = Box("Paste the iCal (.ics) link");
    // Edit form for your own ("My events") events.
    readonly TextBox _eTitle = Box("Title"), _eDate = Box("Date"), _eTime = Box("All day"), _eLink = Box("Meeting link (optional)"),
                     _eNote = Box("Note (optional)");
    static readonly int[] Durations = { 15, 30, 45, 60, 90, 120 };
    DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    DateTime _selected = DateTime.Today;
    bool _manage;
    string? _addStatus;
    bool _adding;
    string? _editId, _editError;
    int _eMinutes = 30;

    public CalFlyout(CalendarService svc, CalSettings settings) : base("Calendar")
    {
        _svc = svc;
        _settings = settings;
        _eNote.Multiline = true;
        _eNote.AcceptsReturn = true;
        Controls.AddRange(new Control[] { _time, _title, _name, _url, _eTitle, _eDate, _eTime, _eLink, _eNote });
        foreach (var b in new[] { _eTitle, _eDate, _eTime, _eLink })
            b.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveEdit(); } };
        _eTime.TextChanged += (_, _) => Invalidate(); // the duration row greys out when the time is empty (all day)
        _title.TextChanged += (_, _) => Invalidate(); // live "what I understood" preview
        _title.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; QuickAdd(); } };
        _time.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _title.Focus(); } };
        _url.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = AddCalendarAsync(); } };
        _name.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _url.Focus(); } };
        _svc.Changed += () => { if (IsHandleCreated) BeginInvoke(RefreshLayout); };
    }

    static TextBox Box(string placeholder) => new()
    {
        BorderStyle = BorderStyle.None, PlaceholderText = placeholder, Visible = false, TabStop = false,
    };

    protected override int LogicalWidth => W;
    protected override int ContentHeight() => Height0;

    protected override void OnOpening()
    {
        _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _selected = DateTime.Today;
        _manage = false;
        _addStatus = null;
        _editId = null;
        _time.Text = DefaultTime().ToString("t");
        _title.Text = "";
    }

    static DateTime DefaultTime()
    {
        var n = DateTime.Now;
        var t = n.Date.AddHours(n.Hour).AddMinutes(n.Minute < 30 ? 30 : 60);
        return t;
    }

    DayOfWeek FirstDay => _settings.WeekStartsSunday ? DayOfWeek.Sunday : DayOfWeek.Monday;

    protected override void PaintContent(Graphics g, Palette p)
    {
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var cellBg = Theme.AppsDark ? Color.FromArgb(44, 44, 46) : Color.FromArgb(232, 232, 234);
        var panelBg = Theme.AppsDark ? Color.FromArgb(40, 40, 42) : Color.FromArgb(236, 236, 238);
        int left = Px(Pad);

        using (var big = UiFont(26, true))
            TextRenderer.DrawText(g, _month.ToString("MMMM, yyyy"), big, new Rectangle(left, Px(14), Px(400), Px(46)), p.Text, L);

        int bx = Width - Px(Pad);
        int by = Px(20);
        var close = new Rectangle(bx - Px(34), by, Px(34), Px(34));
        IconButton(g, p, close, GClose, "close", _ => HideFlyout(), glyphPx: 13);
        var next = new Rectangle(close.Left - Px(40), by, Px(34), Px(34));
        IconButton(g, p, next, GRight, "next", _ => { _month = _month.AddMonths(1); Invalidate(); }, glyphPx: 13);
        var prev = new Rectangle(next.Left - Px(38), by, Px(34), Px(34));
        IconButton(g, p, prev, GLeft, "prev", _ => { _month = _month.AddMonths(-1); Invalidate(); }, glyphPx: 13);
        var today = new Rectangle(prev.Left - Px(70), by, Px(64), Px(34));
        AddHit(today, "today", _ => { _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); _selected = DateTime.Today; _manage = false; Invalidate(); });
        if (IsHover("today")) Fill(g, p.Hover, today, 6);
        using (var tf = UiFont(13, true)) TextRenderer.DrawText(g, "Today", tf, today, p.Accent, C);
        var sync = new Rectangle(today.Left - Px(40), by, Px(34), Px(34));
        IconButton(g, p, sync, GRefresh, "sync", pt => _ = _svc.SyncAsync(), _svc.Syncing ? p.Accent : null, 13, !_svc.Syncing);
        var cals = new Rectangle(sync.Left - Px(110), by, Px(102), Px(34));
        Pill(g, p, cals, "Calendars", "cals", () => { _manage = !_manage; _editId = null; _addStatus = null; Invalidate(); },
            _manage ? PillStyle.Accent : PillStyle.Neutral);

        DrawLegend(g, p, left, Px(66));
        DrawGrid(g, p, left, cellBg);

        var panel = new Rectangle(Width - Px(Pad + PanelW), Px(96), Px(PanelW), Px(Height0 - 96 - 20));
        Fill(g, panelBg, panel, 14);
        if (_manage) DrawManage(g, p, panel, cellBg);
        else if (_editId != null) DrawEdit(g, p, panel, cellBg);
        else DrawDay(g, p, panel, cellBg);
        LayoutBoxes(panelBg, p);
    }

    void DrawLegend(Graphics g, Palette p, int x, int y)
    {
        using var f = UiFont(12);
        var items = _settings.Calendars.Where(c => c.Enabled).Select(c => (c.Name, CalendarService.ParseColor(c.Color))).ToList();
        items.Add((CalendarService.LocalName, CalendarService.ParseColor(_settings.LocalColor)));
        if (_settings.Calendars.Count == 0)
        {
            TextRenderer.DrawText(g, "No calendars connected yet. Click Calendars to add Google, Outlook, iCloud or any iCal link.", f,
                new Rectangle(x, y, Px(W - Pad * 2 - PanelW - 10), Px(20)), p.SubText, L);
            return;
        }
        int limit = Width - Px(Pad + PanelW + 20);
        foreach (var (name, color) in items)
        {
            int w = TextRenderer.MeasureText(g, name, f, Size.Empty, TextFormatFlags.NoPadding).Width;
            if (x + Px(14) + w > limit) break;
            using (var b = new SolidBrush(color)) g.FillEllipse(b, x, y + Px(6), Px(8), Px(8));
            TextRenderer.DrawText(g, name, f, new Rectangle(x + Px(13), y, w + Px(4), Px(20)), p.SubText, L);
            x += Px(13) + w + Px(16);
        }
    }

    void DrawGrid(Graphics g, Palette p, int left, Color cellBg)
    {
        var culture = CultureInfo.CurrentCulture;
        using var dayHead = UiFont(11, true);
        for (int i = 0; i < 7; i++)
        {
            var dow = (DayOfWeek)(((int)FirstDay + i) % 7);
            var r = new Rectangle(left + i * Px(Cell + Gap), Px(98), Px(Cell), Px(26));
            Fill(g, cellBg, r, 13);
            bool isToday = dow == DateTime.Today.DayOfWeek && _month.Month == DateTime.Today.Month && _month.Year == DateTime.Today.Year;
            TextRenderer.DrawText(g, culture.DateTimeFormat.GetAbbreviatedDayName(dow).ToUpperInvariant(), dayHead, r,
                isToday ? p.Text : p.SubText, C);
        }

        var events = _svc.Month(_month);
        int offset = ((int)_month.DayOfWeek - (int)FirstDay + 7) % 7;
        int days = DateTime.DaysInMonth(_month.Year, _month.Month);
        using var num = UiFont(15);
        using var numBold = UiFont(15, true);
        using var chip = UiFont(10, true);
        using var glyph = IconFont(12);
        for (int d = 1; d <= days; d++)
        {
            int idx = offset + d - 1;
            int col = idx % 7, row = idx / 7;
            var r = new Rectangle(left + col * Px(Cell + Gap), Px(GridTop) + row * Px(Cell + Gap), Px(Cell), Px(Cell));
            var date = new DateTime(_month.Year, _month.Month, d);
            bool isToday = date == DateTime.Today, sel = date == _selected;
            string key = "d" + d;
            AddHit(r, key, _ =>
            {
                _selected = date;
                _manage = false;
                if (_editId != null) _eDate.Text = DateText(date); // while editing, a click picks the date
                Invalidate();
            });

            var bg = sel ? p.AccentSoft : IsHover(key) ? Theme.Mix(cellBg, p.Text, 0.06f) : cellBg;
            Fill(g, bg, r, 12);
            if (sel)
            {
                using var pen = new Pen(p.Accent, Math.Max(1.5f, 2 * S));
                using var path = Theme.Rounded(Rectangle.Inflate(r, -1, -1), 12 * S);
                g.DrawPath(pen, path);
            }
            bool past = date < DateTime.Today;
            TextRenderer.DrawText(g, d.ToString(), isToday || sel ? numBold : num,
                new Rectangle(r.Left, r.Bottom - Px(28), r.Width, Px(22)),
                isToday ? p.Accent : past ? Theme.Mix(p.SubText, cellBg, 0.2f) : p.Text, C);

            var dayEvents = events.Where(e => CalendarService.OnDay(e, date)).OrderBy(e => !e.AllDay).ThenBy(e => e.Start).ToList();
            if (dayEvents.Count == 0) continue;
            var first = dayEvents[0];
            int bs = Px(24);
            int extra = dayEvents.Count - 1;
            int groupW = bs + (extra > 0 ? Px(26) : 0);
            var badge = new Rectangle(r.Left + (r.Width - groupW) / 2, r.Top + Px(10), bs, bs);
            Fill(g, first.Color, badge, 7);
            TextRenderer.DrawText(g, GCal, glyph, badge, Color.White, C);
            if (extra > 0)
            {
                var c = new Rectangle(badge.Right - Px(2), badge.Top + Px(4), Px(26), Px(17));
                Fill(g, Theme.Mix(cellBg, p.Text, 0.18f), c, 8);
                TextRenderer.DrawText(g, "+" + extra, chip, c, p.Text, C);
            }
            var colors = dayEvents.Select(e => e.Color).Distinct().Take(3).ToList();
            for (int i = 0; i < colors.Count; i++)
            {
                using var b = new SolidBrush(colors[i]);
                g.FillEllipse(b, r.Right - Px(11) - i * Px(8), r.Top + Px(6), Px(6), Px(6));
            }
        }
    }

    void DrawDay(Graphics g, Palette p, Rectangle panel, Color cellBg)
    {
        int x = panel.Left + Px(18), right = panel.Right - Px(18);
        var list = _svc.Day(_selected);
        string head = DayLabel(_selected);
        using (var hf = UiFont(17, true))
            TextRenderer.DrawText(g, head, hf, new Rectangle(x, panel.Top + Px(14), Px(180), Px(28)), p.Text, L);
        using (var sf = UiFont(12))
            TextRenderer.DrawText(g, list.Count == 1 ? "1 event" : $"{list.Count} events", sf,
                new Rectangle(right - Px(100), panel.Top + Px(14), Px(100), Px(28)), p.SubText, R);

        int y = panel.Top + Px(54);
        string? preview = QuickPreview();
        int bottom = panel.Bottom - Px(preview != null ? 92 : 70);
        if (list.Count == 0)
        {
            using var ef = UiFont(13);
            TextRenderer.DrawText(g, _settings.Calendars.Count == 0 ? "No events. Connect a calendar with the\nCalendars button, or add one below." : "Nothing scheduled.",
                ef, new Rectangle(x, y + Px(10), right - x, Px(44)), p.SubText,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        using var timeF = UiFont(12);
        using var titleF = UiFont(14, true);
        using var subF = UiFont(11.5f);
        using var glyph = IconFont(14);
        int shown = 0;
        foreach (var ev in list)
        {
            if (y + Px(RowH) > bottom)
            {
                TextRenderer.DrawText(g, $"+{list.Count - shown} more", timeF, new Rectangle(x, y, right - x, Px(20)), p.SubText, L);
                break;
            }
            var row = new Rectangle(panel.Left + Px(8), y, panel.Width - Px(16), Px(RowH - 4));
            string key = "ev" + shown;
            // Your own events open the editor; connected (read-only) events open their meeting link, if any.
            AddHit(row, key, ev.LocalId is string lid ? _ => BeginEdit(lid) : ev.Link != null ? _ => Open(ev.Link) : null);
            // The row's own Delete/Join button sits on top of it; hovering that button must keep the row
            // hovered, or the button vanishes, the row re-hovers, the button returns... (flicker loop).
            bool hover = IsHover(key) || IsHover("del" + shown) || IsHover("join" + shown);
            if (hover) Fill(g, Theme.Mix(cellBg, p.Text, 0.04f), row, 8);

            TextRenderer.DrawText(g, ev.AllDay ? "All day" : ev.Start.ToString("t"), timeF,
                new Rectangle(x, row.Top + Px(6), Px(70), Px(18)), p.SubText, L);
            var badge = new Rectangle(x + Px(74), row.Top + (row.Height - Px(30)) / 2, Px(30), Px(30));
            Fill(g, ev.Color, badge, 8);
            TextRenderer.DrawText(g, ev.Link != null ? GVideo : GCal, glyph, badge, Color.White, C);
            int tx = badge.Right + Px(10);
            int tw = right - tx - (hover && (ev.Link != null || ev.LocalId != null) ? Px(46) : 0);
            TextRenderer.DrawText(g, ev.Title, titleF, new Rectangle(tx, row.Top + Px(5), tw, Px(20)), p.Text, L);
            var sub = ev.Calendar + (ev.Location != null ? " · " + ev.Location : "")
                      + (!ev.AllDay ? $" · {ev.Start:t}–{ev.End:t}" : "");
            TextRenderer.DrawText(g, sub, subF, new Rectangle(tx, row.Top + Px(26), tw, Px(18)), p.SubText, L);

            if (hover && ev.Link != null)
                Pill(g, p, new Rectangle(right - Px(46), row.Top + (row.Height - Px(26)) / 2, Px(46), Px(26)), "Join", "join" + shown, () => Open(ev.Link));
            else if (hover && ev.LocalId is string id)
                IconButton(g, p, new Rectangle(right - Px(34), row.Top + (row.Height - Px(30)) / 2, Px(30), Px(30)), GDelete, "del" + shown,
                    _ => DeleteEvent(id), glyphPx: 12);
            y += Px(RowH);
            shown++;
        }

        var bar = new Rectangle(panel.Left + Px(10), panel.Bottom - Px(58), panel.Width - Px(20), Px(46));
        if (preview != null)
        {
            bool ok = !preview.StartsWith("!");
            using var pf = UiFont(11.5f);
            TextRenderer.DrawText(g, ok ? "→ " + preview : preview[1..], pf,
                new Rectangle(bar.Left + Px(8), bar.Top - Px(24), bar.Width - Px(16), Px(20)), ok ? p.Accent : Theme.Red, L);
        }
        Fill(g, Theme.Mix(cellBg, p.Text, 0.02f), bar, 12);
        var timeBox = new Rectangle(bar.Left + Px(6), bar.Top + Px(6), Px(108), bar.Height - Px(12));
        Fill(g, Theme.Mix(cellBg, p.Text, 0.07f), timeBox, 8);
        using (var ic = IconFont(13))
            TextRenderer.DrawText(g, GClock, ic, new Rectangle(timeBox.Right - Px(26), timeBox.Top, Px(22), timeBox.Height), p.SubText, C);
        var add = new Rectangle(bar.Right - Px(38), bar.Top + Px(7), Px(32), Px(32));
        AddHit(add, "add", _ => QuickAdd());
        using (var ab = new SolidBrush(IsHover("add") ? Theme.Mix(cellBg, p.Text, 0.25f) : Theme.Mix(cellBg, p.Text, 0.15f)))
            g.FillEllipse(ab, add);
        // Draw the plus as two strokes: font glyphs carry side bearings that push them off-centre in a circle.
        using (var pen = new Pen(p.Text, Px(2)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round })
        {
            float cx = add.Left + add.Width / 2f, cy = add.Top + add.Height / 2f, arm = add.Width * 0.22f;
            g.DrawLine(pen, cx - arm, cy, cx + arm, cy);
            g.DrawLine(pen, cx, cy - arm, cx, cy + arm);
        }
        _timeRect = new Rectangle(timeBox.Left + Px(10), timeBox.Top + (timeBox.Height - Px(18)) / 2, timeBox.Width - Px(40), Px(18));
        _titleRect = new Rectangle(timeBox.Right + Px(10), bar.Top + (bar.Height - Px(18)) / 2, add.Left - timeBox.Right - Px(16), Px(18));
        _title.PlaceholderText = "Lunch fri 1pm 45m";
    }

    static string DayLabel(DateTime d) =>
        d.Date == DateTime.Today ? "Today"
        : d.Date == DateTime.Today.AddDays(1) ? "Tomorrow"
        : d.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
        : d.Year == DateTime.Today.Year ? d.ToString("ddd, MMM d") : d.ToString("ddd, MMM d, yyyy");

    static string Span(DateTime start, int minutes) => $"{start:t}–{start.AddMinutes(minutes):t}";

    /// <summary>What the quick-add box will create, or null when it's empty. Starts with "!" when it can't be added yet.</summary>
    string? QuickPreview()
    {
        var text = _title.Text.Trim();
        if (text.Length == 0) return null;
        var (ev, error) = BuildQuick(text);
        if (ev == null) return "!" + error;
        return $"{DayLabel(ev.Start)} · {(ev.AllDay ? "All day" : Span(ev.Start, ev.Minutes))} · {ev.Title}"
               + (ev.Link != null ? " · link" : "");
    }

    /// <summary>
    /// Turns the quick-add text into an event. Dates, times, durations and links typed in the text win;
    /// otherwise it uses the selected day and the time box (an empty time box means all day).
    /// </summary>
    (LocalEvent? Event, string? Error) BuildQuick(string text)
    {
        var parsed = QuickParse.Parse(text, _selected, DateTime.Now);
        if (parsed.Title.Length == 0) return (null, "Add a title for the event");
        var date = parsed.Date ?? _selected.Date;
        TimeSpan? time = null;
        if (!parsed.AllDay)
        {
            if (parsed.Time != null) time = parsed.Time;
            else if (_time.Text.Trim().Length > 0)
            {
                time = QuickParse.ParseTime(_time.Text);
                if (time == null) return (null, $"Can't read the time \"{_time.Text.Trim()}\"");
            }
        }
        return (new LocalEvent
        {
            Title = parsed.Title,
            AllDay = time == null,
            Start = date + (time ?? TimeSpan.Zero),
            Minutes = parsed.Minutes ?? 30,
            Link = parsed.Link,
        }, null);
    }

    Rectangle _timeRect, _titleRect, _nameRect, _urlRect;
    Font? _boxFont;
    int _boxDpi;

    void DrawManage(Graphics g, Palette p, Rectangle panel, Color cellBg)
    {
        int x = panel.Left + Px(18), right = panel.Right - Px(18);
        using (var hf = UiFont(17, true))
            TextRenderer.DrawText(g, "Calendars", hf, new Rectangle(x, panel.Top + Px(14), Px(180), Px(28)), p.Text, L);
        using var nameF = UiFont(13, true);
        using var subF = UiFont(11.5f);
        int y = panel.Top + Px(50);

        var rows = _settings.Calendars.ToList();
        for (int i = 0; i < rows.Count; i++)
        {
            var c = rows[i];
            var dot = new Rectangle(x, y + Px(9), Px(16), Px(16));
            AddHit(Rectangle.Inflate(dot, Px(4), Px(4)), "color" + i, _ => { c.Color = NextColor(c.Color); _settings.Save(); _svc.Invalidate(); });
            using (var b = new SolidBrush(CalendarService.ParseColor(c.Color))) g.FillEllipse(b, dot);
            TextRenderer.DrawText(g, c.Name, nameF, new Rectangle(x + Px(26), y + Px(2), right - x - Px(110), Px(18)), p.Text, L);
            var status = _svc.Errors.TryGetValue(c.Id, out var err) ? err
                       : !c.Enabled ? "Hidden"
                       : _svc.Syncing ? "Syncing…"
                       : _svc.LastSync is DateTime t ? $"Synced {t:t}" : "Not synced yet";
            TextRenderer.DrawText(g, status, subF, new Rectangle(x + Px(26), y + Px(20), right - x - Px(110), Px(16)),
                err != null ? Theme.Red : p.SubText, L);
            Switch(g, p, new Rectangle(right - Px(78), y + Px(8), Px(40), Px(20)), c.Enabled, "en" + i,
                () => { c.Enabled = !c.Enabled; _settings.Save(); _svc.Invalidate(); if (c.Enabled) _ = _svc.SyncAsync(); });
            IconButton(g, p, new Rectangle(right - Px(30), y + Px(3), Px(30), Px(30)), GDelete, "rm" + i,
                _ => { _settings.Calendars.Remove(c); _svc.Forget(c); _settings.Save(); _svc.Invalidate(); }, glyphPx: 12);
            y += Px(42);
            if (y > panel.Top + Px(230)) break;
        }

        var localDot = new Rectangle(x, y + Px(9), Px(16), Px(16));
        AddHit(Rectangle.Inflate(localDot, Px(4), Px(4)), "color-local", _ => { _settings.LocalColor = NextColor(_settings.LocalColor); _settings.Save(); _svc.Invalidate(); });
        using (var b = new SolidBrush(CalendarService.ParseColor(_settings.LocalColor))) g.FillEllipse(b, localDot);
        TextRenderer.DrawText(g, CalendarService.LocalName, nameF, new Rectangle(x + Px(26), y + Px(2), right - x - Px(40), Px(18)), p.Text, L);
        TextRenderer.DrawText(g, "Events you add here · click a dot to change colour", subF,
            new Rectangle(x + Px(26), y + Px(20), right - x - Px(26), Px(16)), p.SubText, L);
        y += Px(50);

        using (var lf = UiFont(12, true)) TextRenderer.DrawText(g, "Add a calendar", lf, new Rectangle(x, y, Px(200), Px(20)), p.SubText, L);
        y += Px(24);
        var nameBox = new Rectangle(x, y, right - x, Px(32));
        Fill(g, cellBg, nameBox, 8);
        _nameRect = new Rectangle(nameBox.Left + Px(10), nameBox.Top + Px(7), nameBox.Width - Px(20), Px(18));
        y += Px(38);
        var urlBox = new Rectangle(x, y, right - x, Px(32));
        Fill(g, cellBg, urlBox, 8);
        _urlRect = new Rectangle(urlBox.Left + Px(10), urlBox.Top + Px(7), urlBox.Width - Px(20), Px(18));
        y += Px(40);
        Pill(g, p, new Rectangle(x, y, Px(90), Px(30)), _adding ? "Checking…" : "Add", "addcal", () => _ = AddCalendarAsync(), enabled: !_adding);
        if (_addStatus != null)
            TextRenderer.DrawText(g, _addStatus, subF, new Rectangle(x + Px(100), y, right - x - Px(100), Px(30)),
                _addStatus.StartsWith("Added") ? p.SubText : Theme.Red, L | TextFormatFlags.WordBreak);
        y += Px(38);
        TextRenderer.DrawText(g,
            "Google: Settings → your calendar → Integrate calendar → Secret address in iCal format.\n" +
            "Outlook: Settings → Calendar → Shared calendars → Publish → ICS link.\n" +
            "iCloud: share the calendar as Public and copy the link.",
            subF, new Rectangle(x, y, right - x, panel.Bottom - y - Px(10)), p.SubText,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    Rectangle _eTitleRect, _eDateRect, _eTimeRect, _eLinkRect, _eNoteRect;

    void DrawEdit(Graphics g, Palette p, Rectangle panel, Color cellBg)
    {
        int x = panel.Left + Px(18), right = panel.Right - Px(18), w = right - x;
        using (var hf = UiFont(17, true))
            TextRenderer.DrawText(g, "Edit event", hf, new Rectangle(x, panel.Top + Px(14), Px(180), Px(28)), p.Text, L);
        IconButton(g, p, new Rectangle(right - Px(30), panel.Top + Px(14), Px(30), Px(30)), GClose, "ecancel", _ => EndEdit(), glyphPx: 11);

        using var lf = UiFont(11.5f, true);
        int y = panel.Top + Px(52);
        Rectangle Field(string label, int fx, int fw, int fy, int h = 32)
        {
            TextRenderer.DrawText(g, label, lf, new Rectangle(fx, fy, fw, Px(16)), p.SubText, L);
            var box = new Rectangle(fx, fy + Px(18), fw, Px(h));
            Fill(g, cellBg, box, 8);
            return new Rectangle(box.Left + Px(10), box.Top + Px(7), box.Width - Px(20), box.Height - Px(14));
        }

        _eTitleRect = Field("Title", x, w, y);
        y += Px(58);
        int half = (w - Px(10)) / 2;
        _eDateRect = Field("Date", x, half, y);
        _eTimeRect = Field("Time (empty = all day)", x + half + Px(10), half, y);
        y += Px(58);

        bool allDay = _eTime.Text.Trim().Length == 0;
        TextRenderer.DrawText(g, "Duration", lf, new Rectangle(x, y, w, Px(16)), p.SubText, L);
        int gap = Px(5), pw = (w - gap * (Durations.Length - 1)) / Durations.Length;
        for (int i = 0; i < Durations.Length; i++)
        {
            int m = Durations[i];
            string text = m < 60 ? $"{m}m" : m % 60 == 0 ? $"{m / 60}h" : $"{m / 60.0:0.#}h";
            Pill(g, p, new Rectangle(x + i * (pw + gap), y + Px(18), pw, Px(28)), text, "dur" + m,
                () => { _eMinutes = m; Invalidate(); },
                !allDay && _eMinutes == m ? PillStyle.Accent : PillStyle.Neutral, enabled: !allDay);
        }
        y += Px(54);

        _eLinkRect = Field("Meeting link", x, w, y);
        y += Px(58);
        _eNoteRect = Field("Note", x, w, y, 60);
        y += Px(86);

        if (_editError != null)
        {
            using var ef = UiFont(11.5f);
            TextRenderer.DrawText(g, _editError, ef, new Rectangle(x, y, w, Px(18)), Theme.Red, L);
        }

        int by = panel.Bottom - Px(46);
        Pill(g, p, new Rectangle(x, by, Px(80), Px(32)), "Save", "esave", SaveEdit);
        Pill(g, p, new Rectangle(x + Px(88), by, Px(80), Px(32)), "Cancel", "ecancel2", EndEdit, PillStyle.Neutral);
        Pill(g, p, new Rectangle(right - Px(80), by, Px(80), Px(32)), "Delete", "edelete", () => { if (_editId != null) DeleteEvent(_editId); },
            PillStyle.Danger);
    }

    void BeginEdit(string id)
    {
        var ev = _settings.Events.FirstOrDefault(e => e.Id == id);
        if (ev == null) return;
        _editId = id;
        _editError = null;
        _manage = false;
        _eTitle.Text = ev.Title;
        _eDate.Text = DateText(ev.Start);
        _eTime.Text = ev.AllDay ? "" : ev.Start.ToString("t");
        _eMinutes = ev.Minutes;
        _eLink.Text = ev.Link ?? "";
        _eNote.Text = ev.Note ?? "";
        Invalidate();
        // Paint first so the boxes get their real size; selecting before that scrolls the text and clips its first letter.
        BeginInvoke(() => { Update(); _eTitle.Focus(); _eTitle.SelectAll(); });
    }

    static string DateText(DateTime d) => d.Year == DateTime.Today.Year ? d.ToString("ddd, MMM d") : d.ToString("MMM d, yyyy");

    void EndEdit()
    {
        _editId = null;
        _editError = null;
        Invalidate();
        Focus();
    }

    void SaveEdit()
    {
        var ev = _settings.Events.FirstOrDefault(e => e.Id == _editId);
        if (ev == null) { EndEdit(); return; }
        string Fail(string msg, TextBox box) { _editError = msg; Invalidate(); box.Focus(); box.SelectAll(); return msg; }

        var title = _eTitle.Text.Trim();
        if (title.Length == 0) { Fail("Add a title.", _eTitle); return; }
        if (QuickParse.ParseDate(_eDate.Text, DateTime.Now) is not DateTime date) { Fail("Can't read that date. Try \"Nov 25\" or \"tomorrow\".", _eDate); return; }
        TimeSpan? time = null;
        if (_eTime.Text.Trim().Length > 0 && (time = QuickParse.ParseTime(_eTime.Text)) == null) { Fail("Can't read that time. Try \"3:30 PM\".", _eTime); return; }
        var link = _eLink.Text.Trim();
        if (link.Length > 0 && !link.Contains("://")) link = "https://" + link;
        if (link.Length > 0 && !Uri.TryCreate(link, UriKind.Absolute, out _)) { Fail("That link doesn't look right.", _eLink); return; }

        ev.Title = title;
        ev.AllDay = time == null;
        ev.Start = date + (time ?? TimeSpan.Zero);
        ev.Minutes = _eMinutes;
        ev.Link = link.Length > 0 ? link : null;
        ev.Note = _eNote.Text.Trim() is { Length: > 0 } n ? n : null;
        _settings.Save();
        _selected = date;
        _month = new DateTime(date.Year, date.Month, 1);
        EndEdit();
        _svc.Invalidate();
    }

    void DeleteEvent(string id)
    {
        _settings.Events.RemoveAll(e => e.Id == id);
        _settings.Save();
        if (_editId == id) EndEdit();
        _svc.Invalidate();
    }

    static string NextColor(string current)
    {
        int i = Array.FindIndex(CalendarService.Palette, c => c.Equals(current, StringComparison.OrdinalIgnoreCase));
        return CalendarService.Palette[(i + 1) % CalendarService.Palette.Length];
    }

    void LayoutBoxes(Color panelBg, Palette p)
    {
        if (_boxFont == null || _boxDpi != DeviceDpi) { _boxFont?.Dispose(); _boxFont = UiFont(13); _boxDpi = DeviceDpi; }
        var font = _boxFont;
        var cellBg = Theme.AppsDark ? Color.FromArgb(44, 44, 46) : Color.FromArgb(232, 232, 234);
        void Set(TextBox b, bool show, Rectangle r, Color bg)
        {
            if (b.Visible != show) b.Visible = show;
            if (!show) return;
            if (b.Bounds != r) b.Bounds = r;
            if (b.BackColor != bg) b.BackColor = bg;
            if (b.ForeColor != p.Text) b.ForeColor = p.Text;
            if (b.Font.Size != font.Size) b.Font = font;
        }
        var barBg = Theme.Mix(cellBg, p.Text, 0.02f);
        bool day = !_manage && _editId == null, edit = !_manage && _editId != null;
        Set(_time, day, _timeRect, Theme.Mix(cellBg, p.Text, 0.07f));
        Set(_title, day, _titleRect, barBg);
        Set(_name, _manage, _nameRect, cellBg);
        Set(_url, _manage, _urlRect, cellBg);
        Set(_eTitle, edit, _eTitleRect, cellBg);
        Set(_eDate, edit, _eDateRect, cellBg);
        Set(_eTime, edit, _eTimeRect, cellBg);
        Set(_eLink, edit, _eLinkRect, cellBg);
        Set(_eNote, edit, _eNoteRect, cellBg);
    }

    void QuickAdd()
    {
        if (_title.Text.Trim().Length == 0) { _title.Focus(); return; }
        var (ev, _) = BuildQuick(_title.Text);
        if (ev == null) { _title.Focus(); Invalidate(); return; } // the preview line already says what's wrong
        _settings.Events.Add(ev);
        _settings.Save();
        _title.Text = "";
        _selected = ev.Start.Date; // jump to the day it landed on, e.g. "tomorrow"
        _month = new DateTime(ev.Start.Year, ev.Start.Month, 1);
        _svc.Invalidate();
    }

    async Task AddCalendarAsync()
    {
        var url = _url.Text.Trim();
        if (url.Length == 0) { _addStatus = "Paste an iCal (.ics) link first."; Invalidate(); _url.Focus(); return; }
        _adding = true;
        _addStatus = null;
        Invalidate();
        var error = await _svc.TestAsync(url);
        _adding = false;
        if (error != null) { _addStatus = error; Invalidate(); return; }
        var name = _name.Text.Trim();
        if (name.Length == 0) name = GuessName(url, _settings.Calendars.Count + 1);
        var used = _settings.Calendars.Select(c => c.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var color = CalendarService.Palette.FirstOrDefault(c => !used.Contains(c)) ?? CalendarService.Palette[0];
        _settings.Calendars.Add(new CalSource { Name = name, Url = CalendarService.NormalizeUrl(url), Color = color });
        _settings.Save();
        _name.Text = _url.Text = "";
        _addStatus = $"Added {name}.";
        await _svc.SyncAsync();
    }

    static string GuessName(string url, int n)
    {
        var u = url.ToLowerInvariant();
        if (u.Contains("google.com")) return "Google Calendar";
        if (u.Contains("outlook") || u.Contains("office365") || u.Contains("live.com")) return "Outlook";
        if (u.Contains("icloud.com")) return "iCloud";
        return "Calendar " + n;
    }

    static void Open(string url) => CalendarService.OpenLink(url);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && _editId != null) { e.Handled = true; EndEdit(); return; } // Esc leaves the editor, not the calendar
        if (ActiveControl is not TextBox)
        {
            switch (e.KeyCode)
            {
                case Keys.PageUp: _month = _month.AddMonths(-1); Invalidate(); break;
                case Keys.PageDown: _month = _month.AddMonths(1); Invalidate(); break;
                case Keys.Left: Select(_selected.AddDays(-1)); break;
                case Keys.Right: Select(_selected.AddDays(1)); break;
                case Keys.Up: Select(_selected.AddDays(-7)); break;
                case Keys.Down: Select(_selected.AddDays(7)); break;
            }
        }
        base.OnKeyDown(e);
    }

    void Select(DateTime d)
    {
        _selected = d;
        _month = new DateTime(d.Year, d.Month, 1);
        _manage = false;
        Invalidate();
    }
}
