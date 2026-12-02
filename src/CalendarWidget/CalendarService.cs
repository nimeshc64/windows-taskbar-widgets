using System.Text.RegularExpressions;
using BtBattery;
using Ical.Net;
using Ical.Net.CalendarComponents;

namespace CalWidget;

public sealed class CalSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Color { get; set; } = "#3B82F6";
    public bool Enabled { get; set; } = true;
}

public sealed class LocalEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Start { get; set; }
    public int Minutes { get; set; } = 30;
    public bool AllDay { get; set; }
    public string Title { get; set; } = "";
    public string? Link { get; set; }
    public string? Note { get; set; }
}

public sealed class CalSettings
{
    public bool ShowWidget { get; set; } = true;
    public bool ShowNextEvent { get; set; } = true;
    public bool WeekStartsSunday { get; set; }
    public bool Reminders { get; set; } = true;
    public int ReminderMinutes { get; set; } = 5;
    public int RefreshMinutes { get; set; } = 15;
    public string LocalColor { get; set; } = "#22C55E";
    public List<CalSource> Calendars { get; set; } = new();
    public List<LocalEvent> Events { get; set; } = new();
    public int? WidgetX { get; set; }
    public int? WidgetY { get; set; }
    public void Save() => AppFiles.Save(CalendarService.AppName, this);
}

public sealed record CalEvent(string Title, DateTime Start, DateTime End, bool AllDay, string Calendar, Color Color,
                              string? Location, string? Link, string? LocalId)
{
    public string Key => $"{Calendar}|{Title}|{Start:O}";
}

sealed class CalendarService
{
    public const string AppName = "CalendarWidget";
    public const string LocalName = "My events";

    public static readonly string[] Palette =
        { "#3B82F6", "#A855F7", "#22C55E", "#F59E0B", "#EF4444", "#06B6D4", "#EC4899", "#6366F1" };

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    static readonly Regex LinkRx = new(@"https://[^\s""<>]*(meet\.google\.com|zoom\.us|teams\.microsoft\.com|teams\.live\.com|webex\.com|whereby\.com|gotomeeting\.com)[^\s""<>]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    readonly CalSettings _settings;
    readonly Dictionary<string, Calendar> _parsed = new();
    readonly Dictionary<(string, DateTime), List<CalEvent>> _monthCache = new();
    readonly object _lock = new();

    public Dictionary<string, string> Errors { get; } = new();
    public DateTime? LastSync { get; private set; }
    public bool Syncing { get; private set; }
    public event Action? Changed;

    public CalendarService(CalSettings settings)
    {
        _settings = settings;
        foreach (var c in settings.Calendars) LoadCached(c);
    }

    static string CacheFile(CalSource c) => Path.Combine(AppFiles.Folder(AppName), "cache", c.Id + ".ics");

    public static Color ParseColor(string hex)
    {
        try { return ColorTranslator.FromHtml(hex); } catch { return Color.SteelBlue; }
    }

    public Color ColorOf(string calendar) =>
        calendar == LocalName ? ParseColor(_settings.LocalColor)
        : ParseColor(_settings.Calendars.FirstOrDefault(c => c.Name == calendar)?.Color ?? "#3B82F6");

    void LoadCached(CalSource c)
    {
        try
        {
            var f = CacheFile(c);
            if (File.Exists(f)) Parse(c, File.ReadAllText(f));
        }
        catch (Exception ex) { AppFiles.Log(AppName, $"Cache {c.Name}: {ex.Message}"); }
    }

    void Parse(CalSource c, string ics)
    {
        var cal = Calendar.Load(ics);
        lock (_lock) { _parsed[c.Id] = cal; _monthCache.Clear(); }
    }

    public static string NormalizeUrl(string url)
    {
        url = url.Trim();
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[9..];
        return url;
    }

    public async Task<string?> TestAsync(string url)
    {
        try
        {
            var text = await Http.GetStringAsync(NormalizeUrl(url));
            if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                return "That link isn't an iCal calendar (.ics). Copy the iCal / ICS address.";
            Calendar.Load(text);
            return null;
        }
        catch (HttpRequestException ex) { return "Couldn't download it: " + ex.Message; }
        catch (TaskCanceledException) { return "The calendar server didn't answer in time."; }
        catch (Exception ex) { return "Couldn't read the calendar: " + ex.Message; }
    }

    public async Task SyncAsync()
    {
        if (Syncing) return;
        Syncing = true;
        Changed?.Invoke();
        try
        {
            foreach (var c in _settings.Calendars.Where(c => c.Enabled).ToList())
            {
                try
                {
                    var text = await Http.GetStringAsync(NormalizeUrl(c.Url));
                    if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Not an iCal calendar");
                    await Task.Run(() => Parse(c, text));
                    Directory.CreateDirectory(Path.GetDirectoryName(CacheFile(c))!);
                    await File.WriteAllTextAsync(CacheFile(c), text);
                    Errors.Remove(c.Id);
                }
                catch (Exception ex)
                {
                    Errors[c.Id] = ex is HttpRequestException or TaskCanceledException ? "Can't reach this calendar" : "Can't read this calendar";
                    AppFiles.Log(AppName, $"Sync {c.Name}: {ex.Message}");
                }
            }
            LastSync = DateTime.Now;
        }
        finally
        {
            Syncing = false;
            Changed?.Invoke();
        }
    }

    public void Forget(CalSource c)
    {
        lock (_lock) { _parsed.Remove(c.Id); _monthCache.Clear(); }
        Errors.Remove(c.Id);
        try { File.Delete(CacheFile(c)); } catch { }
    }

    public void Invalidate()
    {
        lock (_lock) _monthCache.Clear();
        Changed?.Invoke();
    }

    public List<CalEvent> Month(DateTime month)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        lock (_lock)
        {
            if (_monthCache.TryGetValue(("m", first), out var cached)) return cached;
        }
        var list = Between(first.AddDays(-7), first.AddMonths(1).AddDays(14));
        lock (_lock) _monthCache[("m", first)] = list;
        return list;
    }

    public List<CalEvent> Day(DateTime day) =>
        Month(day).Where(e => OnDay(e, day.Date)).OrderBy(e => !e.AllDay).ThenBy(e => e.Start).ToList();

    public static bool OnDay(CalEvent e, DateTime day) =>
        e.AllDay ? e.Start.Date <= day && day < (e.End.Date > e.Start.Date ? e.End.Date : e.Start.Date.AddDays(1))
                 : e.Start.Date == day || (e.Start.Date < day && e.End > day);

    public List<CalEvent> Between(DateTime from, DateTime to)
    {
        var result = new List<CalEvent>();
        List<(CalSource Src, Calendar Cal)> cals;
        lock (_lock)
            cals = _settings.Calendars.Where(c => c.Enabled && _parsed.ContainsKey(c.Id)).Select(c => (c, _parsed[c.Id])).ToList();

        foreach (var (src, cal) in cals)
        {
            var color = ParseColor(src.Color);
            try
            {
                foreach (var occ in cal.GetOccurrences(from, to))
                {
                    if (occ.Source is not CalendarEvent ev) continue;
                    if (string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                    bool allDay = ev.IsAllDay;
                    DateTime start = allDay ? occ.Period.StartTime.Date : occ.Period.StartTime.AsSystemLocal;
                    DateTime end;
                    if (occ.Period.EndTime != null) end = allDay ? occ.Period.EndTime.Date : occ.Period.EndTime.AsSystemLocal;
                    else end = start + (ev.Duration > TimeSpan.Zero ? ev.Duration : allDay ? TimeSpan.FromDays(1) : TimeSpan.Zero);
                    var text = $"{ev.Location} {ev.Description} {ev.Url}";
                    var link = LinkRx.Match(text) is { Success: true } m ? m.Value.TrimEnd('.', ',', ')', '>') : null;
                    result.Add(new CalEvent(string.IsNullOrWhiteSpace(ev.Summary) ? "(No title)" : ev.Summary.Trim(),
                        start, end, allDay, src.Name, color, string.IsNullOrWhiteSpace(ev.Location) ? null : ev.Location.Trim(), link, null));
                }
            }
            catch (Exception ex) { AppFiles.Log(AppName, $"Occurrences {src.Name}: {ex.Message}"); }
        }

        var localColor = ParseColor(_settings.LocalColor);
        foreach (var e in _settings.Events)
        {
            var start = e.AllDay ? e.Start.Date : e.Start;
            var end = e.AllDay ? start.AddDays(1) : start.AddMinutes(Math.Max(1, e.Minutes));
            if (end <= from || start >= to) continue;
            result.Add(new CalEvent(e.Title, start, end, e.AllDay, LocalName, localColor, null,
                string.IsNullOrWhiteSpace(e.Link) ? null : e.Link.Trim(), e.Id));
        }
        return result;
    }

    /// <summary>The meeting you could join right now: has a link, starts within <paramref name="lead"/> or is under way.</summary>
    public CalEvent? Joinable(DateTime now, TimeSpan lead) =>
        Between(now.Date, now.Date.AddDays(1).AddHours(1))
            .Where(e => !e.AllDay && e.Link != null && e.Start - lead <= now && now < e.End)
            .OrderBy(e => e.Start)
            .FirstOrDefault();

    public static void OpenLink(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { AppFiles.Log(AppName, "Open link: " + ex.Message); }
    }

    public CalEvent? Next(DateTime now)
    {
        return Between(now.Date, now.Date.AddDays(2))
            .Where(e => !e.AllDay && e.End > now)
            .OrderBy(e => e.Start)
            .FirstOrDefault();
    }
}
