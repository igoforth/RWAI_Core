using System.Globalization;

namespace AICore.Profiles;

// Ticks as the periods a reader can hold: whole hours under two days, whole days under a year, then years and
// days. Never a decimal of days, which the profile lab saw read as hours ("1.3 days ago" became "thirteen hours").
public static class GameTime
{
    public const long TicksPerHour = 2_500;
    public const long TicksPerDay = 60_000;
    public const int DaysPerYear = 60;
    public const long TicksPerYear = TicksPerDay * DaysPerYear;

    // "less than an hour ago", "7 hours ago", "2 days ago", "a year and 12 days ago"; phrases give the words of the
    // game's language (English when null).
    public static string Ago(long ticks, TimePhrases? phrases = null)
    {
        var p = phrases ?? TimePhrases.English;
        return ticks < TicksPerHour ? p.LessThanHourAgo : TextFrame.Format(p.Ago, Span(ticks, p));
    }

    // The same period without "ago": "an hour", "7 hours", "a day", "31 days", "a year and 12 days".
    public static string Span(long ticks, TimePhrases? phrases = null)
    {
        var p = phrases ?? TimePhrases.English;
        if (ticks < 0) ticks = 0;
        var hours = (ticks + (TicksPerHour / 2)) / TicksPerHour;
        if (hours < 1) return p.LessThanHour;
        if (hours < 2 * 24) return hours == 1 ? p.Hour : Count(hours, p.Hours);
        var days = (ticks + (TicksPerDay / 2)) / TicksPerDay;
        if (days < DaysPerYear) return DaysText(days, p);
        return YearsAndDays(days / DaysPerYear, days % DaysPerYear, p);
    }

    // An age in years and days: "39 years and 71 days", "39 years", "24 days".
    public static string Age(long ageTicks, TimePhrases? phrases = null)
    {
        var p = phrases ?? TimePhrases.English;
        if (ageTicks < 0) ageTicks = 0;
        var years = ageTicks / TicksPerYear;
        var days = (ageTicks % TicksPerYear) / TicksPerDay;
        return years == 0 ? DaysText(days, p) : YearsAndDays(years, days, p);
    }

    private static string YearsAndDays(long years, long days, TimePhrases p)
    {
        var yearsText = years == 1 ? p.Year : Count(years, p.Years);
        return days == 0 ? yearsText : TextFrame.Format(p.Combined, yearsText, DaysText(days, p));
    }

    private static string DaysText(long days, TimePhrases p) => days == 1 ? p.Day : Count(days, p.Days);

    public static int Years(long ageTicks) => (int)(Math.Max(0, ageTicks) / TicksPerYear);

    private static string Count(long value, string frame) => TextFrame.Format(frame, value.ToString(CultureInfo.InvariantCulture));
}
