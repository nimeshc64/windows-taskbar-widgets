using BtBattery;
using Microsoft.Win32;

namespace CalWidget;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "CalendarWidget.SingleInstance", out bool first);
        if (!first) return;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => AppFiles.Log(CalendarService.AppName, "UI error: " + e.Exception);
        ApplicationConfiguration.Initialize();
        Application.Run(new CalTrayApp());
    }
}

sealed class CalTrayApp : ApplicationContext
{
    readonly CalSettings _settings = AppFiles.Load<CalSettings>(CalendarService.AppName);
    readonly CalendarService _svc;
    readonly CalFlyout _flyout;
    readonly NotifyIcon _icon;
    readonly ContextMenuStrip _menu = new();
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 30_000 };
    readonly HashSet<string> _reminded = new();
    readonly List<ReminderPopup> _popups = new();
    readonly Dictionary<string, (CalEvent Ev, DateTime At)> _snoozed = new();
    CalWidget? _widget;
    IntPtr _hIcon;
    string _iconKey = "";
    DateTime _lastSync = DateTime.MinValue;

    public CalTrayApp()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        _svc = new CalendarService(_settings);
        _flyout = new CalFlyout(_svc, _settings);

        _menu.Opening += (_, _) => BuildMenu();
        BuildMenu();
        _icon = new NotifyIcon { ContextMenuStrip = _menu, Visible = true, Text = "Calendar" };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFlyout(null); };
        _icon.BalloonTipClicked += (_, _) => ShowFlyout(null);

        _svc.Changed += () => { _widget?.UpdateView(); UpdateIcon(); };
        if (_settings.ShowWidget) SetWidget(true);
        UpdateIcon();

        _tick.Tick += (_, _) => OnTick();
        _tick.Start();
        SystemEvents.UserPreferenceChanged += OnThemeChanged;
        SystemEvents.TimeChanged += (_, _) => _widget?.UpdateView();
        Sync();
    }

    void Sync()
    {
        _lastSync = DateTime.Now;
        if (_settings.Calendars.Count > 0) _ = _svc.SyncAsync();
    }

    void OnTick()
    {
        if ((DateTime.Now - _lastSync).TotalMinutes >= Math.Max(5, _settings.RefreshMinutes)) Sync();
        _widget?.UpdateView();
        UpdateIcon();
        if (_settings.Reminders) Remind();
    }

    void Remind()
    {
        var now = DateTime.Now;
        foreach (var ev in _svc.Between(now, now.AddMinutes(_settings.ReminderMinutes + 1)))
        {
            if (ev.AllDay || ev.Start < now || !_reminded.Add(ev.Key)) continue;
            ShowReminder(ev);
        }
        foreach (var (key, s) in _snoozed.ToList())
        {
            if (s.At > now) continue;
            _snoozed.Remove(key);
            if (now < s.Ev.End) ShowReminder(s.Ev);
        }
        if (_reminded.Count > 500) _reminded.Clear();
    }

    void ShowReminder(CalEvent ev)
    {
        if (_popups.Any(p => p.Event.Key == ev.Key)) return;
        var popup = new ReminderPopup(ev);
        popup.Snoozed += p => _snoozed[p.Event.Key] = (p.Event, DateTime.Now.AddMinutes(ReminderPopup.SnoozeMinutes));
        popup.FormClosed += (_, _) => { _popups.Remove(popup); StackPopups(); }; // a closed modeless form disposes itself
        _popups.Add(popup);
        StackPopups();
        popup.Show();
        System.Media.SystemSounds.Asterisk.Play();
    }

    void StackPopups()
    {
        for (int i = 0; i < _popups.Count; i++) _popups[i].Place(i);
    }

    void UpdateIcon()
    {
        string key = DateTime.Today.Day + "" + Theme.TaskbarDark + IconRenderer.TraySize;
        if (key != _iconKey)
        {
            using var bmp = IconRenderer.Glyph("", Theme.TaskbarDark, false);
            var h = bmp.GetHicon();
            _icon.Icon = Icon.FromHandle(h);
            if (_hIcon != IntPtr.Zero) Native.DestroyIcon(_hIcon);
            _hIcon = h;
            _iconKey = key;
        }
        var next = _svc.Next(DateTime.Now);
        var text = DateTime.Now.ToString("dddd, MMMM d") + (next != null ? $"\nNext: {next.Start:t} {next.Title}" : "");
        _icon.Text = text.Length <= 127 ? text : text[..124] + "...";
    }

    void ShowFlyout(Rectangle? anchor)
    {
        if (_flyout.Visible) { _flyout.HideFlyout(); return; }
        if ((DateTime.Now - _flyout.LastHidden).TotalMilliseconds < 300) return;
        _flyout.ShowAt(anchor);
    }

    void SetWidget(bool on)
    {
        if (on)
        {
            if (_widget == null)
            {
                _widget = new CalWidget(_svc, _settings, _menu);
                _widget.Clicked += () => ShowFlyout(_widget.Bounds);
            }
            _widget.ShowStrip();
        }
        else if (_widget != null)
        {
            _widget.Close();
            _widget.Dispose();
            _widget = null;
        }
    }

    void BuildMenu()
    {
        _menu.Items.Clear();
        var open = new ToolStripMenuItem("Open calendar", null, (_, _) => ShowFlyout(null));
        open.Font = new Font(open.Font, FontStyle.Bold);
        _menu.Items.Add(open);
        _menu.Items.Add(new ToolStripMenuItem(_svc.Syncing ? "Refreshing…" : "Refresh calendars", null, (_, _) => Sync())
            { Enabled = !_svc.Syncing && _settings.Calendars.Count > 0 });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(Toggle("Show taskbar widget", _settings.ShowWidget, v => { _settings.ShowWidget = v; SetWidget(v); }));
        _menu.Items.Add(Toggle("Show next event in widget", _settings.ShowNextEvent, v => { _settings.ShowNextEvent = v; _widget?.UpdateView(); }));
        _menu.Items.Add(Toggle("Week starts on Sunday", _settings.WeekStartsSunday, v => { _settings.WeekStartsSunday = v; _flyout.Invalidate(); }));

        var remind = new ToolStripMenuItem("Reminders");
        remind.DropDownItems.Add(new ToolStripMenuItem("Off", null, (_, _) => { _settings.Reminders = false; _settings.Save(); })
            { Checked = !_settings.Reminders });
        foreach (var m in new[] { 1, 5, 10, 15, 30 })
            remind.DropDownItems.Add(new ToolStripMenuItem($"{m} minute{(m == 1 ? "" : "s")} before", null,
                (_, _) => { _settings.Reminders = true; _settings.ReminderMinutes = m; _settings.Save(); })
                { Checked = _settings.Reminders && _settings.ReminderMinutes == m });
        _menu.Items.Add(remind);

        var every = new ToolStripMenuItem("Refresh every");
        foreach (var m in new[] { 5, 15, 30, 60 })
            every.DropDownItems.Add(new ToolStripMenuItem(m < 60 ? $"{m} minutes" : "1 hour", null,
                (_, _) => { _settings.RefreshMinutes = m; _settings.Save(); }) { Checked = _settings.RefreshMinutes == m });
        _menu.Items.Add(every);

        _menu.Items.Add(Toggle("Start with Windows", AppFiles.StartupEnabled(CalendarService.AppName),
            v => AppFiles.SetStartup(CalendarService.AppName, v)));
        if (_widget != null) _menu.Items.Add("Reset widget position", null, (_, _) => _widget?.ResetPosition());
        _menu.Items.Add(new ToolStripSeparator());
        Credit.AddToMenu(_menu);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit", null, (_, _) => ExitApp());
        AppFiles.ThemeMenu(_menu);
    }

    ToolStripMenuItem Toggle(string text, bool on, Action<bool> set) =>
        new(text, null, (_, _) => { set(!on); _settings.Save(); }) { Checked = on };

    void OnThemeChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (!_flyout.IsHandleCreated) _ = _flyout.Handle;
        _flyout.BeginInvoke(() => { _iconKey = ""; UpdateIcon(); _widget?.ApplyTheme(); _flyout.ApplyTheme(); });
    }

    void ExitApp()
    {
        SystemEvents.UserPreferenceChanged -= OnThemeChanged;
        _tick.Stop();
        foreach (var p in _popups.ToList()) p.Close();
        _icon.Visible = false;
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero) Native.DestroyIcon(_hIcon);
        _widget?.Close();
        _flyout.Close();
        ExitThread();
    }
}
