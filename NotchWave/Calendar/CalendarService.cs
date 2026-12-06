using System.Globalization;
using System.Net.Http;
using Microsoft.UI.Dispatching;

namespace NotchWave.Calendar;

public sealed record CalendarEvent(string Title, DateTime Start, DateTime End);

/// <summary>
/// Your calendar in the notch. Reads a calendar link (the private "iCal" address that
/// Google Calendar, Outlook and Apple Calendar give out), checks it every 15 minutes,
/// and says when something is about to start: "Physics lab in 10 min", then "Now:
/// Physics lab" when it begins. All-day events are left out.
///
/// Handles the usual shapes of an .ics file: times in UTC, local time or a named time
/// zone; events that repeat daily or weekly (on chosen days, every n weeks, until a date
/// or a number of times), with cancelled dates skipped.
/// </summary>
public sealed class CalendarService
{
    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly DispatcherQueueTimer check;
    private readonly HashSet<string> told = new();
    private List<CalendarEvent> events = new();
    private string url = "";
    private int remindMinutes = 10;
    private DateTime fetchedAt = DateTime.MinValue;

    /// <summary>Glyph and text to show in the notch.</summary>
    public event Action<string, string>? Remind;

    /// <summary>After each fetch: the next event, or null; and whether the link worked.</summary>
    public event Action<CalendarEvent?, bool>? Updated;

    public CalendarEvent? Next => events.FirstOrDefault(e => e.End > DateTime.Now);

    /// <summary>Events from about six weeks back to ten weeks ahead (the notch's month view).</summary>
    public IReadOnlyList<CalendarEvent> Events => events;

    /// <summary>A calendar link is set.</summary>
    public bool Linked => url.Length > 0;

    public CalendarService(DispatcherQueue ui)
    {
        check = ui.CreateTimer();
        check.Interval = TimeSpan.FromSeconds(30);
        check.Tick += (_, _) => _ = Tick();
    }

    /// <summary>Takes the link and the reminder time; an empty link turns it off.</summary>
    public void Configure(string link, int minutes)
    {
        link = (link ?? "").Trim();
        if (link.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) link = "https://" + link[9..];
        remindMinutes = Math.Clamp(minutes, 1, 60);
        if (link == url) return;
        url = link;
        events = new();
        fetchedAt = DateTime.MinValue;
        if (url.Length == 0)
        {
            check.Stop();
            Updated?.Invoke(null, true);
            return;
        }
        check.Start();
        _ = Tick();
    }

    /// <summary>Fetch now (the Calendar section's Save button).</summary>
    public Task Refresh()
    {
        fetchedAt = DateTime.MinValue;
        return Tick();
    }

    private async Task Tick()
    {
        if (url.Length == 0) return;
        if (DateTime.Now - fetchedAt > TimeSpan.FromMinutes(15))
        {
            fetchedAt = DateTime.Now;
            try
            {
                string ics = await http.GetStringAsync(url);
                events = Parse(ics, DateTime.Today.AddDays(-42), DateTime.Today.AddDays(72));
                Updated?.Invoke(Next, true);
            }
            catch (Exception)
            {
                Updated?.Invoke(null, false);
            }
        }

        var now = DateTime.Now;
        foreach (var e in events)
        {
            double minutes = (e.Start - now).TotalMinutes;
            string key = $"{e.Title}|{e.Start:O}";
            if (minutes > 0 && minutes <= remindMinutes && told.Add(key + "|soon"))
            {
                int m = Math.Max(1, (int)Math.Round(minutes));
                Remind?.Invoke("", $"{e.Title} in {m} min");
            }
            else if (minutes <= 0 && minutes > -1.5 && told.Add(key + "|now"))
            {
                Remind?.Invoke("", $"Now: {e.Title}");
            }
        }
    }

    // =====================================================================
    //  Reading .ics
    // =====================================================================

    /// <summary>Events (repeats expanded) that overlap the window from → to, earliest first.</summary>
    public static List<CalendarEvent> Parse(string ics, DateTime from, DateTime to)
    {
        var found = new List<CalendarEvent>();
        // Long lines are folded: a line starting with a space continues the one before.
        var lines = ics.Replace("\r\n", "\n").Replace("\n ", "").Replace("\n\t", "").Split('\n');
        Dictionary<string, (string Params, string Value)>? ev = null;
        var exdates = new List<DateTime>();
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd('\r');
            if (line == "BEGIN:VEVENT")
            {
                ev = new();
                exdates = new();
                continue;
            }
            if (line == "END:VEVENT" && ev != null)
            {
                Expand(ev, exdates, from, to, found);
                ev = null;
                continue;
            }
            if (ev == null) continue;
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string head = line[..colon], value = line[(colon + 1)..];
            int semi = head.IndexOf(';');
            string name = (semi < 0 ? head : head[..semi]).ToUpperInvariant();
            string pars = semi < 0 ? "" : head[(semi + 1)..];
            if (name == "EXDATE")
            {
                foreach (var v in value.Split(',')) if (When(pars, v) is DateTime d) exdates.Add(d);
            }
            else
            {
                ev[name] = (pars, value);
            }
        }
        return found.OrderBy(e => e.Start).ToList();
    }

    private static void Expand(Dictionary<string, (string Params, string Value)> ev, List<DateTime> exdates, DateTime from, DateTime to, List<CalendarEvent> found)
    {
        if (!ev.TryGetValue("DTSTART", out var startField)) return;
        if (startField.Params.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase) && !startField.Params.Contains("DATE-TIME", StringComparison.OrdinalIgnoreCase)) return; // all-day
        if (ev.TryGetValue("STATUS", out var status) && status.Value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)) return;
        if (When(startField.Params, startField.Value) is not DateTime start) return;
        DateTime end = ev.TryGetValue("DTEND", out var endField) && When(endField.Params, endField.Value) is DateTime e ? e : start.AddHours(1);
        var length = end - start;
        string title = ev.TryGetValue("SUMMARY", out var summary) ? Unescape(summary.Value) : "Event";

        if (!ev.TryGetValue("RRULE", out var rule))
        {
            if (end > from && start < to) found.Add(new CalendarEvent(title, start, end));
            return;
        }

        // Repeats: FREQ=DAILY|WEEKLY, INTERVAL, BYDAY, UNTIL, COUNT.
        var parts = rule.Value.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0].ToUpperInvariant(), p => p[1]);
        string freq = parts.GetValueOrDefault("FREQ", "");
        int interval = int.TryParse(parts.GetValueOrDefault("INTERVAL", "1"), out var iv) ? Math.Max(1, iv) : 1;
        int count = int.TryParse(parts.GetValueOrDefault("COUNT", ""), out var c) ? c : int.MaxValue;
        DateTime until = parts.TryGetValue("UNTIL", out var u) && When("", u) is DateTime ud ? ud : DateTime.MaxValue;
        var days = parts.TryGetValue("BYDAY", out var bd)
            ? bd.Split(',').Select(d => Day(d[^2..])).Where(d => d != null).Select(d => d!.Value).ToHashSet()
            : new HashSet<DayOfWeek> { start.DayOfWeek };

        int made = 0;
        for (var day = start.Date; day <= to.Date && day <= until.Date && made < count; day = day.AddDays(1))
        {
            bool on = freq switch
            {
                "DAILY" => (day - start.Date).Days % interval == 0,
                "WEEKLY" => days.Contains(day.DayOfWeek) && ((day - start.Date).Days / 7) % interval == 0,
                _ => day == start.Date,
            };
            if (!on) continue;
            var s = day + start.TimeOfDay;
            if (s < start || s > until) continue;
            made++;
            if (exdates.Any(x => Math.Abs((x - s).TotalMinutes) < 1)) continue;
            if (s + length > from && s < to) found.Add(new CalendarEvent(title, s, s + length));
        }
    }

    /// <summary>An .ics date-time as local time: "…Z" is UTC, TZID=… a named zone, plain is local.</summary>
    private static DateTime? When(string pars, string value)
    {
        value = value.Trim();
        string[] formats = { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm", "yyyyMMdd" };
        bool utc = value.EndsWith('Z');
        if (!DateTime.TryParseExact(value.TrimEnd('Z'), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        if (utc) return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
        var tzid = pars.Split(';').FirstOrDefault(p => p.StartsWith("TZID=", StringComparison.OrdinalIgnoreCase))?[5..].Trim('"');
        if (tzid != null)
        {
            try
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById(tzid); // IANA ("Asia/Kolkata") or Windows names
                return TimeZoneInfo.ConvertTime(t, zone, TimeZoneInfo.Local);
            }
            catch (Exception)
            {
                // Unknown zone: treat as local.
            }
        }
        return t;
    }

    private static DayOfWeek? Day(string d) => d.ToUpperInvariant() switch
    {
        "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
        "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, "SU" => DayOfWeek.Sunday, _ => null,
    };

    private static string Unescape(string s) => s.Replace("\\,", ",").Replace("\\;", ";").Replace("\\n", " ").Replace("\\N", " ").Replace("\\\\", "\\").Trim();
}
