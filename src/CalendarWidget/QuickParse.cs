using System.Globalization;
using System.Text.RegularExpressions;

namespace CalWidget;

/// <summary>What the quick-add box understood from text like "Lunch with Sam tomorrow 1pm 45m".</summary>
public sealed record ParsedEvent(string Title, DateTime? Date, TimeSpan? Time, int? Minutes, bool AllDay, string? Link);

/// <summary>
/// Small, forgiving English parser for the quick-add box. It pulls dates, times, durations and a link out of
/// the text and leaves the rest as the title. Anything it doesn't recognise simply stays in the title.
/// </summary>
public static class QuickParse
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    const string Month = @"(jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)";
    const string Weekday = @"(mon(?:day)?|tue(?:s(?:day)?)?|wed(?:nesday)?|thu(?:r(?:s(?:day)?)?)?|fri(?:day)?|sat(?:urday)?|sun(?:day)?)";
    const string AmPm = @"([ap]\.?m\.?)"; // not a bare "a"/"p": "call 3 a day" must not become 3 AM

    static readonly Regex UrlRx = new(@"\bhttps?://\S+", O);
    static readonly Regex AllDayRx = new(@"\ball[\s-]?day\b", O);
    static readonly Regex RelTimeRx = new(@"\bin\s+(\d{1,3})\s*(m|mins?|minutes?|h|hrs?|hours?)\b", O);
    static readonly Regex RelDayRx = new(@"\bin\s+(\d{1,2})\s*(days?|weeks?)\b", O);
    static readonly Regex RangeRx = new(
        $@"\b(?:from\s+)?(\d{{1,2}})(?::(\d{{2}}))?\s*{AmPm}?\s*(?:-|–|to|until|till)\s*(\d{{1,2}})(?::(\d{{2}}))?\s*{AmPm}?(?![\w:])", O);
    static readonly Regex TimeRx = new($@"\b(?:at\s+|@\s*)?(\d{{1,2}})(?::(\d{{2}}))?\s*{AmPm}(?![\w])", O);
    static readonly Regex Time24Rx = new(@"\b(?:at\s+|@\s*)?([01]?\d|2[0-3]):([0-5]\d)\b", O);
    static readonly Regex AtHourRx = new(@"\b(?:at|@)\s*(\d{1,2})\b(?!\s*(?:st|nd|rd|th|/))", O);
    static readonly Regex NamedTimeRx = new(@"\b(?:at\s+)?(noon|midday|midnight)\b", O);
    static readonly Regex DurationRx = new(@"\b(?:for\s+)?(?:(\d{1,2})\s*h(?:rs?|ours?)?\s*(\d{1,2})\s*m(?:ins?|inutes?)?|(\d+(?:\.\d+)?)\s*(h|hrs?|hours?|m|mins?|minutes?))\b", O);
    static readonly Regex DayAfterRx = new(@"\b(?:the\s+)?day\s+after\s+tomorrow\b", O);
    static readonly Regex TodayRx = new(@"\b(?:on\s+)?(today|tonight|tomorrow|tmrw|tmr)\b", O);
    static readonly Regex WeekdayRx = new($@"\b(?:on\s+|next\s+|this\s+)?{Weekday}\b", O);
    static readonly Regex MonthDayRx = new($@"\b(?:on\s+)?{Month}\.?\s+(\d{{1,2}})(?:st|nd|rd|th)?(?:,?\s+(\d{{4}}))?\b", O);
    static readonly Regex DayMonthRx = new($@"\b(?:on\s+)?(?:the\s+)?(\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?{Month}\.?(?:,?\s+(\d{{4}}))?\b", O);
    static readonly Regex SlashDateRx = new(@"\b(?:on\s+)?(\d{1,2})/(\d{1,2})(?:/(\d{2,4}))?\b", O);
    static readonly Regex OrdinalRx = new(@"\b(?:on\s+)?(?:the\s+)?(\d{1,2})(st|nd|rd|th)\b", O);

    public static ParsedEvent Parse(string input, DateTime baseDate, DateTime now)
    {
        string s = " " + input + " ";
        string? link = null;
        DateTime? date = null;
        TimeSpan? time = null;
        int? minutes = null;
        bool allDay = false;

        bool Take(Regex rx, Func<Match, bool> use)
        {
            var m = rx.Match(s);
            while (m.Success)
            {
                if (use(m)) { s = s.Remove(m.Index, m.Length).Insert(m.Index, " "); return true; }
                m = m.NextMatch();
            }
            return false;
        }

        Take(UrlRx, m => { link = m.Value.TrimEnd('.', ',', ')'); return true; });
        if (Take(AllDayRx, _ => true)) allDay = true;

        // "in 30 min" / "in 2 hours": a moment relative to now (date and time together).
        Take(RelTimeRx, m =>
        {
            int n = int.Parse(m.Groups[1].Value);
            var at = now.AddMinutes(m.Groups[2].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? n * 60 : n);
            at = at.AddSeconds(-at.Second).AddMilliseconds(-at.Millisecond);
            date = at.Date; time = at.TimeOfDay;
            return true;
        });

        // Dates.
        if (date == null) Take(DayAfterRx, _ => { date = now.Date.AddDays(2); return true; });
        if (date == null) Take(RelDayRx, m =>
        {
            int n = int.Parse(m.Groups[1].Value);
            date = now.Date.AddDays(m.Groups[2].Value.StartsWith("w", StringComparison.OrdinalIgnoreCase) ? n * 7 : n);
            return true;
        });
        bool tonight = false;
        if (date == null) Take(TodayRx, m =>
        {
            var w = m.Groups[1].Value.ToLowerInvariant();
            tonight = w == "tonight";
            date = w is "today" or "tonight" ? now.Date : now.Date.AddDays(1);
            return true;
        });
        if (date == null) Take(MonthDayRx, m => TrySetDate(MonthIndex(m.Groups[1].Value), m.Groups[2].Value, m.Groups[3].Value, now, ref date));
        if (date == null) Take(DayMonthRx, m => TrySetDate(MonthIndex(m.Groups[2].Value), m.Groups[1].Value, m.Groups[3].Value, now, ref date));
        if (date == null) Take(SlashDateRx, m =>
        {
            bool dayFirst = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern.TrimStart().StartsWith("d", StringComparison.OrdinalIgnoreCase);
            var (d, mo) = dayFirst ? (m.Groups[1].Value, m.Groups[2].Value) : (m.Groups[2].Value, m.Groups[1].Value);
            return int.TryParse(mo, out int month) && TrySetDate(month, d, m.Groups[3].Value, now, ref date);
        });
        if (date == null) Take(WeekdayRx, m =>
        {
            var target = WeekdayOf(m.Groups[1].Value);
            int ahead = ((int)target - (int)now.DayOfWeek + 7) % 7;
            if (ahead == 0) ahead = 7; // "friday" said on a Friday means next Friday
            date = now.Date.AddDays(ahead);
            return true;
        });
        if (date == null) Take(OrdinalRx, m =>
        {
            int day = int.Parse(m.Groups[1].Value);
            var month = new DateTime(baseDate.Year, baseDate.Month, 1);
            if (day > DateTime.DaysInMonth(month.Year, month.Month)) return false;
            var d = month.AddDays(day - 1);
            if (d < now.Date && month <= now.Date) d = month.AddMonths(1).AddDays(day - 1);
            date = d;
            return true;
        });

        // Times. A range ("2-3pm") also gives the duration.
        if (time == null) Take(RangeRx, m =>
        {
            string ap1 = m.Groups[3].Value, ap2 = m.Groups[6].Value;
            bool hasColon = m.Groups[2].Success || m.Groups[5].Success;
            bool hasFrom = m.Value.TrimStart().StartsWith("from", StringComparison.OrdinalIgnoreCase);
            if (ap1.Length == 0 && ap2.Length == 0 && !hasColon && !hasFrom) return false; // "2-3" alone is too vague
            var end = ToTime(m.Groups[4].Value, m.Groups[5].Value, ap2.Length > 0 ? ap2 : ap1);
            var start = ToTime(m.Groups[1].Value, m.Groups[2].Value, ap1.Length > 0 ? ap1 : null);
            if (start == null || end == null) return false;
            if (ap1.Length == 0 && ap2.Length > 0 && start > end && start.Value.Add(TimeSpan.FromHours(-12)) >= TimeSpan.Zero)
                start = start.Value.Add(TimeSpan.FromHours(-12)); // "11-1pm": start in the morning
            else if (ap1.Length == 0 && ap2.Length > 0 && start.Value.Hours < 12 && end.Value.Hours >= 12 && start.Value.Add(TimeSpan.FromHours(12)) <= end)
                start = start.Value.Add(TimeSpan.FromHours(12)); // "2-3pm": both afternoon
            var dur = end.Value - start.Value;
            if (dur <= TimeSpan.Zero) dur += TimeSpan.FromHours(dur.TotalHours > -12 && ap2.Length == 0 ? 12 : 24);
            time = start; minutes = (int)dur.TotalMinutes;
            return true;
        });
        if (time == null) Take(TimeRx, m => (time = ToTime(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)) != null);
        if (time == null) Take(Time24Rx, m => (time = ToTime(m.Groups[1].Value, m.Groups[2].Value, null)) != null);
        if (time == null) Take(NamedTimeRx, m =>
        {
            time = m.Groups[1].Value.Equals("midnight", StringComparison.OrdinalIgnoreCase) ? TimeSpan.Zero : TimeSpan.FromHours(12);
            return true;
        });
        if (time == null) Take(AtHourRx, m =>
        {
            int h = int.Parse(m.Groups[1].Value);
            if (h > 23) return false;
            if (h is >= 1 and <= 7) h += 12; // "at 3" almost always means the afternoon
            time = TimeSpan.FromHours(h);
            return true;
        });
        if (time == null && tonight) time = TimeSpan.FromHours(19);

        if (minutes == null) Take(DurationRx, m =>
        {
            int mins;
            if (m.Groups[1].Success) mins = int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value);
            else
            {
                double n = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                mins = (int)Math.Round(m.Groups[4].Value.StartsWith("h", StringComparison.OrdinalIgnoreCase) ? n * 60 : n);
            }
            if (mins <= 0 || mins > 24 * 60) return false;
            minutes = mins;
            return true;
        });

        if (allDay) time = null;
        return new ParsedEvent(CleanTitle(s), date, time, minutes, allDay, link);
    }

    static bool TrySetDate(int month, string dayText, string yearText, DateTime now, ref DateTime? date)
    {
        if (month < 1 || month > 12 || !int.TryParse(dayText, out int day)) return false;
        int year = now.Year;
        bool explicitYear = int.TryParse(yearText, out int y);
        if (explicitYear) year = y < 100 ? 2000 + y : y;
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        var d = new DateTime(year, month, day);
        // A date without a year that has already passed (by more than a week) means next year.
        if (!explicitYear && d < now.Date.AddDays(-7)) d = d.AddYears(1);
        date = d;
        return true;
    }

    static TimeSpan? ToTime(string hour, string minute, string? ampm)
    {
        if (!int.TryParse(hour, out int h)) return null;
        int m = int.TryParse(minute, out int mm) ? mm : 0;
        if (m > 59) return null;
        if (!string.IsNullOrEmpty(ampm))
        {
            if (h < 1 || h > 12) return null;
            bool pm = ampm.StartsWith("p", StringComparison.OrdinalIgnoreCase);
            h = h % 12 + (pm ? 12 : 0);
        }
        else if (h > 23) return null;
        return new TimeSpan(h, m, 0);
    }

    static int MonthIndex(string name) =>
        Array.FindIndex(new[] { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" },
            p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) + 1;

    static DayOfWeek WeekdayOf(string name) => name[..2].ToLowerInvariant() switch
    {
        "mo" => DayOfWeek.Monday, "tu" => DayOfWeek.Tuesday, "we" => DayOfWeek.Wednesday, "th" => DayOfWeek.Thursday,
        "fr" => DayOfWeek.Friday, "sa" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday,
    };

    static readonly Regex Spaces = new(@"\s{2,}");
    static readonly Regex Dangling = new(@"^(?:(?:at|on|for|from|by|@|-|–|,)\s+)+|(?:\s+(?:at|on|for|from|by|@|-|–|,))+$", O);

    static string CleanTitle(string s)
    {
        s = Spaces.Replace(s, " ").Trim();
        string prev;
        do { prev = s; s = Dangling.Replace(s, "").Trim().Trim(',', '-', '–').Trim(); } while (s != prev);
        return s;
    }

    /// <summary>Parses the edit form's date box: "tomorrow", "fri", "Nov 25", "25/11", or anything DateTime understands.</summary>
    public static DateTime? ParseDate(string text, DateTime now)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var d) && d.TimeOfDay == TimeSpan.Zero)
            return d.Date;
        var p = Parse(text, now, now);
        return p.Title.Length == 0 && p.Time == null ? p.Date : null;
    }

    /// <summary>Parses the time box: "3pm", "15:30", "3:30 PM", "noon". Empty means all day (returns null).</summary>
    public static TimeSpan? ParseTime(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (Regex.IsMatch(text, @"^\d{1,2}$") && int.TryParse(text, out int h) && h < 24) return TimeSpan.FromHours(h);
        var p = Parse(text, DateTime.Today, DateTime.Now);
        if (p.Time != null && p.Title.Length == 0) return p.Time;
        if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault, out var d)) return d.TimeOfDay;
        return null;
    }
}
