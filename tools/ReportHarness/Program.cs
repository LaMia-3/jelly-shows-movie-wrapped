using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Jellystat;
using Jellyfin.Plugin.YearInReview.Models;
using Jellyfin.Plugin.YearInReview.Services;

namespace YearInReview.Harness;

/// <summary>
/// Exercises the two pieces of the plugin that decide what a report says: the release calendar and
/// the aggregator. Both are pure, so this needs no server, no Jellystat and no browser.
/// Run with: dotnet run --project tools/ReportHarness
/// </summary>
internal static class Program
{
    private static int _checks;
    private static int _failures;

    private static readonly Guid DuneId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ArrivalId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Episode1 = Guid.Parse("33333333-3333-3333-3333-333333333331");
    private static readonly Guid Episode2 = Guid.Parse("33333333-3333-3333-3333-333333333332");
    private static readonly Guid Episode3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Episode4 = Guid.Parse("33333333-3333-3333-3333-333333333334");
    private static readonly Guid SeriesId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid GoneId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static int Main()
    {
        CalendarTests();
        AggregatorTests();
        FilterTests();
        DashboardTests();
        VisibilityTests();

        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? $"PASS  {_checks} checks"
            : $"FAIL  {_failures} of {_checks} checks failed");
        return _failures == 0 ? 0 : 1;
    }

    private static void CalendarTests()
    {
        Section("release calendar (Dec 26 - Jan 31, UTC)");
        var tz = TimeZoneInfo.Utc;

        var january = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero), tz);
        Check("inside the January half of the window", january.IsOpen);
        Check("January reviews 2025", january.ReportYear == 2025, january.ReportYear);
        Check("period covers all of 2025", january.PeriodStart == new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)
            && january.PeriodEnd == new DateTimeOffset(2025, 12, 31, 23, 59, 59, TimeSpan.Zero));
        Check("closes Jan 31 2026", january.ClosesLocal?.ToUniversalTime() == new DateTimeOffset(2026, 1, 31, 23, 59, 59, TimeSpan.Zero),
            january.ClosesLocal?.ToString("o", CultureInfo.InvariantCulture));

        var december = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2025, 12, 28, 9, 0, 0, TimeSpan.Zero), tz);
        Check("inside the December half of the window", december.IsOpen);
        Check("December reviews the same year, 2025", december.ReportYear == 2025, december.ReportYear);
        Check("December's period stops at now, not at year end", december.PeriodEnd < new DateTimeOffset(2025, 12, 31, 23, 59, 59, TimeSpan.Zero),
            december.PeriodEnd.ToString("o", CultureInfo.InvariantCulture));

        var before = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2025, 12, 20, 0, 0, 0, TimeSpan.Zero), tz);
        Check("closed before Dec 26", !before.IsOpen);
        Check("next opening is Dec 26 2025", before.OpensLocal.ToUniversalTime() == new DateTimeOffset(2025, 12, 26, 0, 0, 0, TimeSpan.Zero),
            before.OpensLocal.ToString("o", CultureInfo.InvariantCulture));

        var after = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero), tz);
        Check("closed after Jan 31", !after.IsOpen);
        Check("no window to close when waiting", after.ClosesLocal is null);
        Check("next opening is Dec 26 2026", after.OpensLocal.ToUniversalTime() == new DateTimeOffset(2026, 12, 26, 0, 0, 0, TimeSpan.Zero),
            after.OpensLocal.ToString("o", CultureInfo.InvariantCulture));

        // A window that does not wrap, for contrast.
        var straight = ReleaseCalendar.Evaluate(new PluginConfiguration
        {
            ReleaseStartMonth = 1,
            ReleaseStartDay = 10,
            ReleaseEndMonth = 2,
            ReleaseEndDay = 10
        }, new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero), tz);
        Check("non-wrapping window is open mid-range", straight.IsOpen);
        Check("non-wrapping window reviews the previous year", straight.ReportYear == 2025, straight.ReportYear);

        Section("pre-build scheduling");
        Check("prebuilds during the window", ReleaseCalendar.ShouldPrebuild(WindowConfig(), new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero), tz));
        Check("prebuilds three days ahead", ReleaseCalendar.ShouldPrebuild(WindowConfig(), new DateTimeOffset(2025, 12, 24, 0, 0, 0, TimeSpan.Zero), tz));
        Check("idle a week ahead", !ReleaseCalendar.ShouldPrebuild(WindowConfig(), new DateTimeOffset(2025, 12, 19, 0, 0, 0, TimeSpan.Zero), tz));

        var noPrebuild = WindowConfig();
        noPrebuild.PrebuildBeforeRelease = false;
        Check("never prebuilds when switched off", !ReleaseCalendar.ShouldPrebuild(noPrebuild, new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero), tz));

        Section("time zone handling");
        var berlin = new PluginConfiguration { TimeZoneId = "Europe/Berlin" };
        Check("a real zone resolves", ReleaseCalendar.ResolveTimeZone(berlin).Id == "Europe/Berlin", ReleaseCalendar.ResolveTimeZone(berlin).Id);
        Check("a zone that does not exist does not throw", ReleaseCalendar.ResolveTimeZone(new PluginConfiguration { TimeZoneId = "Mars/Olympus" }) is not null);
        Check("an empty zone falls back", ReleaseCalendar.ResolveTimeZone(new PluginConfiguration()) is not null);

        // Same instant, two zones: late in the day on Dec 25 in Tokyo is still Dec 25 in UTC, but
        // a window that opens on the 26th must open when the *server operator's* zone says so.
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        var tokyoOpens = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2025, 12, 25, 15, 0, 0, TimeSpan.Zero), tokyo);
        Check("Tokyo opens the window on its own new year eve", tokyoOpens.IsOpen, tokyoOpens.NowLocal.ToString("o", CultureInfo.InvariantCulture));
        Check("Tokyo still reviews 2025", tokyoOpens.ReportYear == 2025, tokyoOpens.ReportYear);
        Check("Tokyo's period is measured in Tokyo", tokyoOpens.PeriodStart.Offset == TimeSpan.FromHours(9), tokyoOpens.PeriodStart.Offset.ToString());

        var newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var stillOpenNy = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2026, 2, 1, 3, 0, 0, TimeSpan.Zero), newYork);
        Check("New York is still open an hour into February UTC", stillOpenNy.IsOpen, stillOpenNy.NowLocal.ToString("o", CultureInfo.InvariantCulture));
        var closedNy = ReleaseCalendar.Evaluate(WindowConfig(), new DateTimeOffset(2026, 2, 1, 6, 0, 0, TimeSpan.Zero), newYork);
        Check("New York closes once its own Jan 31 is over", !closedNy.IsOpen, closedNy.NowLocal.ToString("o", CultureInfo.InvariantCulture));
        Check("the next opening is New York's Dec 26", closedNy.OpensLocal.Offset == TimeSpan.FromHours(-5)
            && closedNy.OpensLocal.UtcDateTime == new DateTime(2026, 12, 26, 5, 0, 0),
            closedNy.OpensLocal.ToString("o", CultureInfo.InvariantCulture));
    }

    private static void AggregatorTests()
    {
        Section("aggregation of a year of history");
        var report = Build(Rows(), new PluginConfiguration());

        var t = report.Totals;
        Check("total seconds", t.TotalSeconds == 24000, t.TotalSeconds);
        Check("total hours", Close(t.TotalHours, 6.7, 0.05), t.TotalHours);
        Check("movie hours", Close(t.MovieHours, 3.7, 0.05), t.MovieHours);
        Check("show hours", Close(t.ShowHours, 3.0, 0.02), t.ShowHours);
        Check("distinct movies, including the deleted one", t.MoviesWatched == 3, t.MoviesWatched);
        Check("episodes watched", t.EpisodesWatched == 4, t.EpisodesWatched);
        Check("distinct series", t.SeriesWatched == 1, t.SeriesWatched);
        Check("active days counts a day once however much was watched on it", t.ActiveDays == 4, t.ActiveDays);
        Check("hours per active day", Close(t.HoursPerActiveDay, 6.667 / 4, 0.05), t.HoursPerActiveDay);
        Check("a movie watched to its full runtime counts as finished", t.MoviesFinished == 1, t.MoviesFinished);

        Check("top movies are ordered by time", report.TopMovies.Count == 3 && report.TopMovies[0].Name == "Dune",
            string.Join(", ", report.TopMovies.Select(m => $"{m.Name}:{m.Hours}")));
        Check("repeat plays accumulate on one movie", report.TopMovies[0].Plays == 2 && Close(report.TopMovies[0].Hours, 2.5, 0.02),
            $"{report.TopMovies[0].Plays} plays, {report.TopMovies[0].Hours}h");
        Check("a deleted item still counts its time, unnamed", report.TopMovies.Any(m => m.ItemId is null && m.Name == "Deleted film"),
            string.Join(", ", report.TopMovies.Select(m => m.Name)));
        Check("unresolved items are reported", report.UnresolvedItems == 1, report.UnresolvedItems);

        Check("top series carries the series name, not the episode", report.TopSeries.Count == 1 && report.TopSeries[0].Name == "Severance",
            string.Join(", ", report.TopSeries.Select(s => s.Name)));
        Check("top series counts its episodes", report.TopSeries[0].EpisodesWatched == 4, report.TopSeries[0].EpisodesWatched);

        // Drama is the arrival of the series genres onto four episodes; Science Fiction is two movies.
        Check("genres are ranked by watched time", report.Genres.Count > 0 && report.Genres[0].Name == "Drama",
            string.Join(", ", report.Genres.Select(g => $"{g.Name}:{g.Hours}")));
        Check("a genre shared by a movie and a series adds both",
            Close(report.Genres.First(g => g.Name == "Drama").Hours, 4.0, 0.02),
            report.Genres.First(g => g.Name == "Drama").Hours.ToString("0.00", CultureInfo.InvariantCulture));
        Check("genre hours add the same item to each of its genres",
            Close(report.Genres.First(g => g.Name == "Science Fiction").Hours, 3.5, 0.02),
            report.Genres.First(g => g.Name == "Science Fiction").Hours.ToString("0.00", CultureInfo.InvariantCulture));
        Check("genre share is a fraction of everything watched", report.Genres.All(g => g.Share > 0 && g.Share <= 1));
        Check("series genres come through the episode", report.Genres.Any(g => g.Name == "Mystery"),
            string.Join(", ", report.Genres.Select(g => g.Name)));

        Check("weekday buckets sum to the total", Close(report.HoursByDayOfWeek.Sum(), 6.667, 0.05), report.HoursByDayOfWeek.Sum());
        Check("Sunday is the heaviest day here", MaxIndex(report.HoursByDayOfWeek) == 6, MaxIndex(report.HoursByDayOfWeek));
        Check("hour buckets sum to the total", Close(report.MinutesByHourOfDay.Sum(), 400, 1), report.MinutesByHourOfDay.Sum());

        Check("first watch is the earliest row", report.FirstWatch?.Name == "Dune"
            && report.FirstWatch.WhenUtc == new DateTimeOffset(2025, 1, 4, 20, 0, 0, TimeSpan.Zero),
            $"{report.FirstWatch?.Name} {report.FirstWatch?.WhenUtc:o}");
        Check("last watch is the latest row", report.LastWatch?.WhenUtc == new DateTimeOffset(2025, 12, 28, 22, 0, 0, TimeSpan.Zero),
            $"{report.LastWatch?.Name} {report.LastWatch?.WhenUtc:o}");
        Check("longest day is Dec 28", report.LongestDay?.WhenUtc?.UtcDateTime.Day == 28
            && report.LongestDay?.WhenUtc?.UtcDateTime.Month == 12,
            $"{report.LongestDay?.Name} {report.LongestDay?.WhenUtc:o}");
        Check("longest day measures hours, not items", Close(report.LongestDay!.Hours, 3.17, 0.05), report.LongestDay.Hours);
        Check("binge is the four episodes in one sitting", report.TopBinge?.Count == 4 && report.TopBinge.Name == "Severance",
            $"{report.TopBinge?.Name} x{report.TopBinge?.Count}");
        Check("binge hours are the sitting's watched time", Close(report.TopBinge!.Hours, 3.0, 0.05), report.TopBinge.Hours);

        Check("client ranking sees the browser", report.Clients.Any(c => c.Name == "Firefox"),
            string.Join(", ", report.Clients.Select(c => c.Name)));
        Check("device ranking sees the tv", report.Devices.Any(c => c.Name == "Living Room TV"),
            string.Join(", ", report.Devices.Select(c => c.Name)));

        Check("the reviewed period is the whole year", report.PeriodStartUtc.UtcDateTime == new DateTime(2025, 1, 1)
            && report.PeriodEndUtc.UtcDateTime >= new DateTime(2025, 12, 31),
            $"{report.PeriodStartUtc:o} .. {report.PeriodEndUtc:o}");
        Check("the year on the report is the reviewed year", report.Year == 2025, report.Year);

        Section("comparison with the year before");
        var previous = Build(Rows(), new PluginConfiguration(), PreviousRows());
        Check("previous totals are attached", previous.PreviousYear is not null);
        Check("previous hours", Close(previous.PreviousYear!.TotalHours, 2.0, 0.02), previous.PreviousYear.TotalHours);

        var off = Build(Rows(), new PluginConfiguration { CompareWithPreviousYear = false }, PreviousRows());
        Check("comparison is omitted when switched off", off.PreviousYear is null);
    }

    private static void FilterTests()
    {
        Section("filters");
        var noShows = Build(Rows(), new PluginConfiguration { IncludeShows = false });
        Check("shows off drops series time", Close(noShows.Totals.TotalSeconds, 13200, 0.5), noShows.Totals.TotalSeconds);
        Check("shows off leaves no series list", noShows.TopSeries.Count == 0 && noShows.Genres.All(g => g.Name != "Mystery"));

        var noMovies = Build(Rows(), new PluginConfiguration { IncludeMovies = false });
        Check("movies off drops movie time", Close(noMovies.Totals.TotalSeconds, 10800, 0.5), noMovies.Totals.TotalSeconds);
        Check("movies off leaves no movie list", noMovies.TopMovies.Count == 0);

        var threshold = Build(Rows(), new PluginConfiguration { MinimumPlaySeconds = 1000 });
        Check("short plays are dropped from the total", Close(threshold.Totals.TotalSeconds, 23400, 0.5), threshold.Totals.TotalSeconds);
        Check("short plays do not make a movie look watched", threshold.Totals.MoviesWatched == 2, threshold.Totals.MoviesWatched);

        var onlyMovies = Build(Rows().Where(static r => !r.LooksLikeEpisode()).ToList(), new PluginConfiguration());
        Check("a long movie watched once is not a binge", onlyMovies.TopBinge is null, onlyMovies.TopBinge?.Name);

        var topTwo = Build(Rows(), new PluginConfiguration { TopN = 2 });
        Check("top N is respected", topTwo.TopMovies.Count == 2, topTwo.TopMovies.Count);

        var shifted = Build(Rows(), new PluginConfiguration { TimestampCorrectionHours = -5 });
        Check("a timestamp correction moves the first watch", shifted.FirstWatch?.WhenUtc == new DateTimeOffset(2025, 1, 4, 15, 0, 0, TimeSpan.Zero),
            shifted.FirstWatch?.WhenUtc?.ToString("o", CultureInfo.InvariantCulture));

        var broken = Build(Rows().Where(r => r.ActivityDateInserted == "not a date").ToList(), new PluginConfiguration());
        Check("unparseable rows leave an empty report rather than throwing", broken.Totals.TotalSeconds == 0);
        Check("an empty report still has its buckets", broken.HoursByDayOfWeek.Length == 7 && broken.MinutesByHourOfDay.Length == 24);

        var utc = Build(Rows(), new PluginConfiguration());
        var berlin = Build(Rows(), new PluginConfiguration(), null, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        Check("a zone one hour east moves the peak hour with it",
            MaxIndex(berlin.MinutesByHourOfDay) == (MaxIndex(utc.MinutesByHourOfDay) + 1) % 24,
            $"utc peak {MaxIndex(utc.MinutesByHourOfDay)}h, berlin peak {MaxIndex(berlin.MinutesByHourOfDay)}h");
        Check("changing the zone does not change how much was watched",
            Close(berlin.Totals.TotalSeconds, utc.Totals.TotalSeconds, 0.5), berlin.Totals.TotalSeconds);
    }

    /* ------------------------------------------------------------------ fixtures ---- */

    /// <summary>A plugin that is configured and about to go out of season.</summary>
    private static PluginConfiguration SeasonConfig() => new()
    {
        JellystatUrl = "http://jellystat:3001",
        JellystatApiKey = "stub-key",
        ReleaseStartMonth = 12,
        ReleaseStartDay = 26,
        ReleaseEndMonth = 1,
        ReleaseEndDay = 31
    };

    /// <summary>Whether the dashboard would show the page for one combination of settings.</summary>
    private static void DashboardTests()
    {
        Section("the settings page while the review is closed");

        var closed = SeasonConfig();
        var open = SeasonConfig();

        Check("a plugin nobody configured is never sealed", !DashboardAccess.IsSealed(
            new PluginConfiguration { ReleaseStartMonth = 12, ReleaseStartDay = 26, ReleaseEndMonth = 1, ReleaseEndDay = 31 },
            windowIsOpen: false));
        Check("configured and out of season, it is sealed", DashboardAccess.IsSealed(closed, windowIsOpen: false));
        Check("in season it is not sealed", !DashboardAccess.IsSealed(open, windowIsOpen: true));

        Check("sealed: absent from the dashboard menu", !DashboardAccess.PageVisible(closed, false, DashboardCall.MenuListing));
        Check("sealed: its address does not answer either", !DashboardAccess.PageVisible(closed, false, DashboardCall.PageFetch));
        Check("sealed: the settings endpoints are shut too", !DashboardAccess.EndpointsOpen(closed, false));

        closed.KeepAdminDashboardLink = true;
        Check("keeping the link still keeps the menu empty", !DashboardAccess.PageVisible(closed, false, DashboardCall.MenuListing));
        Check("keeping the link lets a bookmark through", DashboardAccess.PageVisible(closed, false, DashboardCall.PageFetch));
        Check("keeping the link opens the endpoints with the page", DashboardAccess.EndpointsOpen(closed, false));

        closed.KeepAdminDashboardLink = false;
        closed.HideDashboardPageOutsideWindow = false;
        Check("hiding is optional: everything stays with it off", DashboardAccess.PageVisible(closed, false, DashboardCall.MenuListing)
            && DashboardAccess.EndpointsOpen(closed, false));

        closed.HideDashboardPageOutsideWindow = true;
        closed.AdminOnly = true;
        Check("development mode keeps the page open off-season", !DashboardAccess.IsSealed(closed, false));

        var sentence = DashboardAccess.SealedMessage(ReleaseCalendar.Evaluate(
            SeasonConfig(), new DateTimeOffset(2026, 2, 15, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
        Check("the sentence names the file that gets you back in",
            sentence.Contains("plugins/configurations/Jellyfin.Plugin.YearInReview.xml", StringComparison.Ordinal), sentence);
        Check("the sentence says when it opens", sentence.Contains("2026-12-26", StringComparison.Ordinal), sentence);
        Check("the sentence says to stop the server first", sentence.Contains("stop Jellyfin", StringComparison.Ordinal), sentence);
        Check("the sentence says to change the element that is there",
            sentence.Contains("editing the element already in that file", StringComparison.Ordinal), sentence);

        Section("telling the dashboard's two requests apart");
        Check("/web/ConfigurationPage is the page", DashboardCallScope.IsPageFetchPath("/web/ConfigurationPage"));
        Check("a trailing slash is still the page", DashboardCallScope.IsPageFetchPath("/web/ConfigurationPage/"));
        Check("/web/ConfigurationPages is the menu", !DashboardCallScope.IsPageFetchPath("/web/ConfigurationPages"));
        Check("anything else is the menu", !DashboardCallScope.IsPageFetchPath("/Items"));
        Check("no path at all is the menu", !DashboardCallScope.IsPageFetchPath(null));
        Check("an unmarked request reads as the menu", DashboardCallScope.Now == DashboardCall.MenuListing);
    }

    /// <summary>Who the tab appears to, which is a different question from the dashboard.</summary>
    private static void VisibilityTests()
    {
        Section("development mode on the tab");

        // IsVisible consults neither collaborator; it is pure over (user, config, window).
        var access = new UserAccess(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<UserAccess>.Instance);
        var admin = new RequestUser(Guid.Empty, "root", true);
        var plain = new RequestUser(Guid.Empty, "viewer", false);
        var tz = TimeZoneInfo.Utc;
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);

        var inSeason = ReleaseCalendar.Evaluate(SeasonConfig(), now, tz);
        var dev = SeasonConfig();
        dev.AdminOnly = true;

        Check("in season everyone is asked to look", access.IsVisible(plain, SeasonConfig(), inSeason, out _)
            && access.IsVisible(admin, SeasonConfig(), inSeason, out _));

        Check("development mode refuses a plain user", !access.IsVisible(plain, dev, inSeason, out var why));
        Check("and says why, in words a user can act on", (why ?? string.Empty).Contains("administrators only", StringComparison.Ordinal), why);
        Check("development mode still shows the tab to an administrator", access.IsVisible(admin, dev, inSeason, out _));

        var offSeason = ReleaseCalendar.Evaluate(SeasonConfig(), new DateTimeOffset(2026, 2, 15, 12, 0, 0, TimeSpan.Zero), tz);
        var nobodySeesIt = SeasonConfig();
        nobodySeesIt.ShowToAdministratorsOutsideWindow = false;
        Check("out of season, with no preview, nobody sees it", !access.IsVisible(plain, nobodySeesIt, offSeason, out _)
            && !access.IsVisible(admin, nobodySeesIt, offSeason, out _));

        var preview = SeasonConfig();
        preview.ShowToAdministratorsOutsideWindow = true;
        Check("an administrator can still preview out of season", access.IsVisible(admin, preview, offSeason, out _)
            && !access.IsVisible(plain, preview, offSeason, out _));

        // Development mode implies that preview. Otherwise turning it on in February hides the tab from
        // the one person it exists for, which is the mistake this whole setting is meant to avoid.
        var devOutSeason = SeasonConfig();
        devOutSeason.AdminOnly = true;
        devOutSeason.ShowToAdministratorsOutsideWindow = false;
        Check("development mode keeps the tab for the administrator off-season too",
            access.IsVisible(admin, devOutSeason, offSeason, out _));
        Check("but never for anybody else", !access.IsVisible(plain, devOutSeason, offSeason, out _));
    }

    private static PluginConfiguration WindowConfig() => new()
    {
        ReleaseStartMonth = 12,
        ReleaseStartDay = 26,
        ReleaseEndMonth = 1,
        ReleaseEndDay = 31
    };

    private static WrappedReport Build(
        List<JellystatActivityRow> rows,
        PluginConfiguration config,
        List<JellystatActivityRow>? previous = null,
        TimeZoneInfo? timeZone = null)
    {
        config.ReportYearOverride = 2025;
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var zone = timeZone ?? TimeZoneInfo.Utc;

        return ReportAggregator.Build(new WrappedBuildContext
        {
            Config = config,
            Window = ReleaseCalendar.Evaluate(config, now, zone),
            UserId = Guid.NewGuid().ToString("N"),
            UserName = "tester",
            Rows = rows,
            PreviousYearRows = config.CompareWithPreviousYear ? previous : null,
            TimeZone = zone,
            Items = new Dictionary<Guid, ResolvedItem>
            {
                [DuneId] = new ResolvedItem(DuneId, "Dune", false, 2021, ["Science Fiction", "Action"], TimeSpan.TicksPerMinute * 155, null, null),
                [ArrivalId] = new ResolvedItem(ArrivalId, "Arrival", false, 2016, ["Science Fiction", "Drama"], TimeSpan.TicksPerMinute * 144, null, null),
                // Episodes carry the series' genres, which is what ItemResolver does for them.
                [Episode1] = Episode(Episode1, "Good News About Hell"),
                [Episode2] = Episode(Episode2, "The Weirdest One"),
                [Episode3] = Episode(Episode3, "Hello Goodbye"),
                [Episode4] = Episode(Episode4, "The Outie")
            }
        });
    }

    private static List<JellystatActivityRow> Rows() =>
    [
        Row(DuneId, "Dune", null, "2025-01-04 20:00:00", 7200, "Firefox", "Laptop"),
        Row(DuneId, "Dune", null, "2025-01-05 21:00:00", 1800, "Firefox", "Laptop"),
        Row(ArrivalId, "Arrival", null, "2025-07-15 13:00:00", 3600, "Jellyfin Media Player", "Desktop"),
        Row(Episode1, "Good News About Hell", "Severance", "2025-12-28 18:00:00", 2700, "Android", "Living Room TV"),
        Row(Episode2, "The Weirdest One", "Severance", "2025-12-28 18:50:00", 2700, "Android", "Living Room TV"),
        Row(Episode3, "Hello Goodbye", "Severance", "2025-12-28 19:40:00", 2700, "Android", "Living Room TV"),
        Row(Episode4, "The Outie", "Severance", "2025-12-28 20:30:00", 2700, "Android", "Living Room TV"),
        Row(Guid.NewGuid(), "Two second abandon", null, "2025-07-15 13:05:00", 5, "Firefox", "Laptop"),
        Row(GoneId, "Deleted film", null, "2025-12-28 22:00:00", 600, "Firefox", "Laptop"),
        Row(Guid.NewGuid(), "Broken row", null, "not a date", 900, "Firefox", "Laptop")
    ];

    private static List<JellystatActivityRow> PreviousRows() =>
    [
        Row(DuneId, "Dune", null, "2024-03-04 20:00:00", 7200, "Firefox", "Laptop")
    ];

    private static ResolvedItem Episode(Guid id, string name)
        => new(id, name, true, 2022, ["Drama", "Mystery"], TimeSpan.TicksPerMinute * 45, SeriesId, "Severance");

    private static JellystatActivityRow Row(Guid id, string name, string? series, string when, double seconds, string client, string device)
        => new()
        {
            NowPlayingItemId = id.ToString(),
            NowPlayingItemName = name,
            SeriesName = series,
            // Jellyfin's activity rows name the episode itself, so no separate episode id arrives.
            EpisodeId = null,
            FullName = series is null ? name : $"{series}: {name}",
            ActivityDateInserted = when,
            PlaybackDuration = seconds,
            Client = client,
            DeviceName = device,
            UserId = "jellystat-user-id",
            UserName = "tester"
        };

    /* ------------------------------------------------------------------ assertions ---- */

    private static void Section(string title) => Console.WriteLine($"\n-- {title}");

    private static void Check(string what, bool ok, object? actual = null)
    {
        _checks++;
        if (ok)
        {
            Console.WriteLine($"  ok    {what}");
            return;
        }

        _failures++;
        Console.WriteLine($"  FAIL  {what}" + (actual is null ? string.Empty : $"  (got: {actual})"));
    }

    private static bool Close(double actual, double expected, double tolerance)
        => Math.Abs(actual - expected) <= tolerance;

    private static int MaxIndex(double[] values)
    {
        var best = 0;
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] > values[best])
            {
                best = i;
            }
        }

        return best;
    }
}
