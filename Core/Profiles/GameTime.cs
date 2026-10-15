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

    // "less than an hour ago", "7 hours ago", "2 days ago", "a year and 12 days ago".
    public static string Ago(long ticks) => ticks < TicksPerHour ? "less than an hour ago" : Span(ticks) + " ago";

    // The same period without "ago": "an hour", "7 hours", "a day", "31 days", "a year and 12 days".
    public static string Span(long ticks)
    {
        if (ticks < 0) ticks = 0;
        var hours = (ticks + (TicksPerHour / 2)) / TicksPerHour;
        if (hours < 1) return "less than an hour";
        if (hours < 2 * 24) return hours == 1 ? "an hour" : Count(hours, "hours");
        var days = (ticks + (TicksPerDay / 2)) / TicksPerDay;
        if (days < DaysPerYear) return days == 1 ? "a day" : Count(days, "days");
        var years = days / DaysPerYear;
        var remainder = days % DaysPerYear;
        var yearsText = years == 1 ? "a year" : Count(years, "years");
        return remainder == 0 ? yearsText : yearsText + " and " + (remainder == 1 ? "a day" : Count(remainder, "days"));
    }

    // An age in years and days: "39 years and 71 days", "39 years", "24 days".
    public static string Age(long ageTicks)
    {
        if (ageTicks < 0) ageTicks = 0;
        var years = ageTicks / TicksPerYear;
        var days = (ageTicks % TicksPerYear) / TicksPerDay;
        if (years == 0) return days == 1 ? "a day" : Count(days, "days");
        var yearsText = years == 1 ? "a year" : Count(years, "years");
        return days == 0 ? yearsText : yearsText + " and " + (days == 1 ? "a day" : Count(days, "days"));
    }

    public static int Years(long ageTicks) => (int)(Math.Max(0, ageTicks) / TicksPerYear);

    private static string Count(long value, string unit) => value.ToString(CultureInfo.InvariantCulture) + " " + unit;
}
