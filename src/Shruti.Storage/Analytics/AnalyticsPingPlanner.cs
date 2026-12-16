using System.Globalization;

namespace Shruti.Storage.Analytics;

/// <summary>
/// UTC calendar periods derived from a single UTC timestamp.
/// </summary>
public sealed record AnalyticsCalendarPeriods(
    int DayNumber,
    string Day,
    string Week,
    string Month)
{
    public static AnalyticsCalendarPeriods FromUtcTimestamp(DateTimeOffset utcTimestamp)
    {
        DateTime utc = utcTimestamp.UtcDateTime;
        var date = DateOnly.FromDateTime(utc);
        int isoYear = ISOWeek.GetYear(utc);
        int isoWeek = ISOWeek.GetWeekOfYear(utc);

        return new AnalyticsCalendarPeriods(
            DayNumber: date.DayNumber,
            Day: date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Week: string.Create(CultureInfo.InvariantCulture, $"{isoYear:0000}-W{isoWeek:00}"),
            Month: date.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }

    public static bool TryParseIsoDay(string? value, out int dayNumber)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
        {
            dayNumber = parsed.DayNumber;
            return true;
        }

        dayNumber = 0;
        return false;
    }
}

public sealed record AnalyticsPingPlan(
    AnalyticsCalendarPeriods Periods,
    bool Daily,
    bool Weekly,
    bool Monthly,
    bool FirstSeen,
    int? DaysSinceLastActive);

public static class AnalyticsPingPlanner
{
    public static AnalyticsPingPlan? PlanPing(AnalyticsState state, AnalyticsCalendarPeriods now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(now);

        if (string.Equals(state.LastDay, now.Day, StringComparison.Ordinal))
        {
            return null;
        }

        bool firstSeen = string.IsNullOrWhiteSpace(state.LastDay);
        int? daysSinceLastActive = null;
        if (AnalyticsCalendarPeriods.TryParseIsoDay(state.LastDay, out int previousDayNumber))
        {
            int difference = now.DayNumber - previousDayNumber;
            if (difference > 0)
            {
                daysSinceLastActive = difference;
            }
        }

        bool weekly = !string.Equals(state.LastWeek, now.Week, StringComparison.Ordinal);
        bool monthly = !string.Equals(state.LastMonth, now.Month, StringComparison.Ordinal);

        return new AnalyticsPingPlan(
            Periods: now,
            Daily: true,
            Weekly: weekly,
            Monthly: monthly,
            FirstSeen: firstSeen,
            DaysSinceLastActive: daysSinceLastActive);
    }

    public static AnalyticsState ApplyPing(AnalyticsState state, AnalyticsPingPlan plan)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(plan);

        return state with
        {
            LastDay = plan.Periods.Day,
            LastWeek = plan.Periods.Week,
            LastMonth = plan.Periods.Month
        };
    }
}
