using System;
using Jellyfin.Plugin.YearInReview.Configuration;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>
/// The evaluated release state for one instant in time.
/// </summary>
/// <param name="ReportYear">The calendar year being reviewed.</param>
/// <param name="IsOpen">Whether the release window contains <c>NowLocal</c>.</param>
/// <param name="NowLocal">The evaluated instant in the configured time zone.</param>
/// <param name="OpensLocal">When the current (or next) window opens.</param>
/// <param name="ClosesLocal">When the current window closes, null when closed and waiting for the next one.</param>
/// <param name="PeriodStart">First instant of the reviewed year.</param>
/// <param name="PeriodEnd">Last instant with data: end of the reviewed year, or now if still inside it.</param>
public readonly record struct ReleaseWindow(
    int ReportYear,
    bool IsOpen,
    DateTimeOffset NowLocal,
    DateTimeOffset OpensLocal,
    DateTimeOffset? ClosesLocal,
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd);

/// <summary>
/// Turns the admin's "release day" settings into a concrete window and report year.
/// </summary>
/// <remarks>
/// The window is annual and repeats on month/day, so nothing needs editing each year. A window that
/// runs Dec 26 to Jan 31 wraps the new year and still reviews the same year on both sides of it,
/// which is what a Wrapped release wants: late December shows that year (data through today),
/// and January shows the same, now complete, year.
/// </remarks>
public static class ReleaseCalendar
{
    /// <summary>Evaluates the window for <paramref name="now"/>.</summary>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="now">Instant to evaluate, usually UTC now.</param>
    /// <param name="timeZone">Time zone the admin chose for date arithmetic.</param>
    /// <returns>The evaluated window.</returns>
    public static ReleaseWindow Evaluate(PluginConfiguration config, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var local = now.ToOffset(timeZone.BaseUtcOffset);

        var startMonth = Math.Clamp(config.ReleaseStartMonth, 1, 12);
        var startDay = Math.Clamp(config.ReleaseStartDay, 1, 31);
        var endMonth = Math.Clamp(config.ReleaseEndMonth, 1, 12);
        var endDay = Math.Clamp(config.ReleaseEndDay, 1, 31);

        var wrapsYear = (endMonth * 100) + endDay < (startMonth * 100) + startDay;

        // Anchor on the most recent window start at or before today. Every date here is wall clock in
        // the configured zone, so each one is built with that zone's offset; midnight UTC would shift
        // the opening by up to twelve hours depending on which side of the meridian the server is on.
        var startYear = local.Year;
        var start = ClampToMonth(startYear, startMonth, startDay, local.Offset);
        if (local.Date < start.Date)
        {
            startYear--;
            start = ClampToMonth(startYear, startMonth, startDay, local.Offset);
        }

        var endYear = wrapsYear ? startYear + 1 : startYear;
        var end = ClampToMonth(endYear, endMonth, endDay, local.Offset).AddDays(1).AddSeconds(-1);

        // DateTimeOffset.Date hands back a DateTime, and converting that back to a DateTimeOffset
        // would read it as machine local time. Re-apply the zone's offset or the window opens hours
        // late everywhere east of Greenwich.
        start = new DateTimeOffset(start.Date, local.Offset);

        var open = local >= start && local <= end;

        // A window starting in the second half of a year reviews that year (partial in December,
        // complete once the year turns over). A window in the first half reviews the year before.
        var reportYear = config.ReportYearOverride > 0
            ? config.ReportYearOverride
            : startMonth >= 7 ? startYear : startYear - 1;

        var (periodStart, periodEnd) = PeriodFor(reportYear, local, config.ShowLiveProgressBeforeWindowEnd);

        return new ReleaseWindow(
            reportYear,
            open,
            local,
            open ? start : new DateTimeOffset(ClampToMonth(startYear + 1, startMonth, startDay, local.Offset).Date, local.Offset),
            open ? end : null,
            periodStart,
            periodEnd);
    }

    /// <summary>
    /// Gets the period a report for one year covers, for opening a past year directly.
    /// </summary>
    /// <param name="year">Year to cover.</param>
    /// <param name="now">Wall clock now, in the zone the dates are measured in.</param>
    /// <param name="allowLiveProgress">Whether an in-flight year may be reported as partial.</param>
    /// <returns>The start and end of the period.</returns>
    public static (DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd) PeriodForYear(
        int year,
        DateTimeOffset now,
        bool allowLiveProgress)
        => PeriodFor(year, now, allowLiveProgress);

    /// <summary>Whether the pre-build window is active: shortly before, or during, the release window.</summary>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="now">Instant to evaluate, usually UTC now.</param>
    /// <param name="timeZone">Time zone the admin chose for date arithmetic.</param>
    /// <returns>True when reports should be generated even though the tab may be hidden.</returns>
    public static bool ShouldPrebuild(PluginConfiguration config, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        if (!config.PrebuildBeforeRelease)
        {
            return false;
        }

        var window = Evaluate(config, now, timeZone);
        if (window.IsOpen)
        {
            return true;
        }

        return window.OpensLocal - local(now, timeZone) <= TimeSpan.FromDays(config.PrebuildLeadDays);
    }

    private static (DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd) PeriodFor(int year, DateTimeOffset local, bool allowLiveProgress)
    {
        var periodStart = new DateTimeOffset(year, 1, 1, 0, 0, 0, local.Offset);
        var yearEnd = new DateTimeOffset(year, 12, 31, 23, 59, 59, local.Offset);

        // A finished year is clipped at midnight; the year in flight is clipped at now, unless the
        // admin turned live progress off, in which case there is no report for it yet at all.
        var periodEnd = allowLiveProgress && local < yearEnd ? local : yearEnd;
        return (periodStart, periodEnd);
    }

    /// <summary>Resolves the configured time zone, falling back to the server's local zone.</summary>
    /// <param name="config">Plugin configuration.</param>
    /// <returns>A time zone that always exists, even when the configured id is stale.</returns>
    public static TimeZoneInfo ResolveTimeZone(PluginConfiguration config)
    {
        var id = config.TimeZoneId;
        if (!string.IsNullOrWhiteSpace(id))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id.Trim());
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // Fall through to local; the config page warns the admin the id was not recognized.
            }
        }

        return TimeZoneInfo.Local;
    }

    private static DateTimeOffset local(DateTimeOffset now, TimeZoneInfo timeZone)
        => now.ToOffset(timeZone.BaseUtcOffset);

    /// <remarks>
    /// The offset is the configured zone's offset at the moment being evaluated, which keeps the
    /// comparison against "now" honest. Across a DST change it can be an hour off, which only moves
    /// the exact hour the tab appears and never the day it appears on.
    /// </remarks>
    private static DateTimeOffset ClampToMonth(int year, int month, int day, TimeSpan offset)
    {
        var last = DateTime.DaysInMonth(year, month);
        return new DateTimeOffset(year, month, Math.Min(day, last), 0, 0, 0, offset);
    }
}
