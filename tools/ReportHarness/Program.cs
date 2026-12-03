using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Jellystat;
using Jellyfin.Plugin.YearInReview.Models;
using Jellyfin.Plugin.YearInReview.Services;
using Jellyfin.Plugin.YearInReview.WebInjection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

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
        ClassificationTests();
        WireShapeTests();
        DashboardTests();
        VisibilityTests();
        ClientLabelTests();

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

    /// <summary>
    /// The settings page is open all year, and nothing can make it seasonal.
    /// </summary>
    /// <remarks>
    /// 0.1.0.2 shipped two settings, HideDashboardPageOutsideWindow (default: on) and
    /// KeepAdminDashboardLink (default: off). Outside the release window the plugin answered
    /// GET /web/ConfigurationPages with an empty list and every administrative endpoint with 403, so on a
    /// fresh install - always out of season, since installing happens whenever the administrator installs -
    /// the entry was missing from the menu, the page 404ed, and the only way to enter a Jellystat URL was
    /// to stop the server and edit plugins/configurations/Jellyfin.Plugin.YearInReview.xml. That was the
    /// whole configuration screen for a plugin nobody had configured yet.
    ///
    /// Jellyfin only asks this question of administrators, so the feature hid a page from the one person
    /// allowed on it and protected nothing. Asserted by reflection so the knob cannot come back wearing a
    /// better default.
    /// </remarks>
    private static void DashboardTests()
    {
        Section("the settings page stays open all year");

        var knobs = typeof(PluginConfiguration)
            .GetProperties()
            .Where(p => p.Name.Contains("Dashboard", StringComparison.OrdinalIgnoreCase)
                || p.Name.Contains("Hide", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Name)
            .ToArray();
        Check("no setting can hide the dashboard page", knobs.Length == 0, string.Join(", ", knobs));

        // What the calendar still decides is the tab, and the report inside it - for everybody except an
        // administrator who asked to keep the preview.
        var access = new UserAccess(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<UserAccess>.Instance);
        var shut = ReleaseCalendar.Evaluate(SeasonConfig(), new DateTimeOffset(2026, 4, 15, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        Check("off-season the window is shut", !shut.IsOpen);
        Check("off-season a plain user has no tab", !access.IsVisible(
            new RequestUser(Guid.Empty, "viewer", false), SeasonConfig(), shut, out _));
        Check("off-season an administrator keeps the preview", access.IsVisible(
            new RequestUser(Guid.Empty, "root", true), SeasonConfig(), shut, out _));
    }

    /// <summary>
    /// The entry in the header, which is a word painted by CSS rather than a value from the server.
    ///
    /// Two ways it went wrong that no C# assertion would notice. A label written straight onto the button
    /// is coloured by jellyfin-web's own hover and active-tab rules, which match the button and always
    /// beat an inherited colour, so the word stays plain exactly when a person looks at it. And a
    /// background that does not repeat runs out of tile half way along the animation, because
    /// background-clip:text paints only the glyphs a background actually reaches, so a word loses its
    /// first letters for half of every cycle. Asserted against the shipped text of the two client files,
    /// since nothing here can run a browser.
    /// </summary>
    private static void ClientLabelTests()
    {
        Section("the word in the header");

        Check("the tab is called Wrapped", WrappedStatus.DefaultTabLabel == "Wrapped", WrappedStatus.DefaultTabLabel);

        var js = ClientFile("wrapped.js");
        var css = ClientFile("wrapped.css");

        Check("the word goes in a span of its own", js.Contains("el('span', 'wrLabel')"));
        Check("the modern entry gets the span", js.Contains("setLabel(link") && js.Contains("setLabel(state.link"));
        Check("the legacy tab gets the span", js.Contains("setLabel(button.querySelector"));
        Check("nothing paints the label onto the entry itself",
            !js.Contains("link.textContent = label()") && !js.Contains("state.link.textContent = text"));

        // The invisible-word failure: transparent letters with no gradient promised underneath them.
        Check("transparent letters sit inside the guard that promises a gradient",
            !StripSupports(css).Contains("color: transparent", StringComparison.Ordinal));
        Check("the guard asks for the feature it uses",
            css.Contains("@supports ((-webkit-background-clip: text) or (background-clip: text))"));

        // The missing-letters failure: a layer that slides off the glyphs mid-animation.
        Check("the layers repeat rather than run out",
            css.Contains("background-repeat: repeat-x")
                && !css.Contains("background-repeat: no-repeat", StringComparison.Ordinal));
        Check("one pass moves exactly one tile", css.Contains("166.667%"));

        Check("the shine can be stilled", css.Contains("prefers-reduced-motion"));
        Check("the colour can be given up for contrast", css.Contains("prefers-contrast"));
    }

    /// <summary>Read a shipped client file, walking up from wherever the harness happens to be running.</summary>
    private static string ClientFile(string name)
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var path = Path.Combine(dir.FullName, "Jellyfin.Plugin.YearInReview", "Client", name);
                if (File.Exists(path))
                {
                    return File.ReadAllText(path);
                }
            }
        }

        throw new FileNotFoundException($"no Client/{name} above the directory the harness started in", name);
    }

    /// <summary>The stylesheet with every @supports block cut out, so a rule can be asked whether it is outside one.</summary>
    private static string StripSupports(string css)
    {
        var remaining = css;
        var open = remaining.IndexOf("@supports", StringComparison.Ordinal);
        while (open >= 0)
        {
            var brace = remaining.IndexOf('{', open);
            if (brace < 0)
            {
                break;
            }

            var depth = 0;
            var close = brace;
            for (; close < remaining.Length; close++)
            {
                if (remaining[close] == '{')
                {
                    depth++;
                }
                else if (remaining[close] == '}' && --depth == 0)
                {
                    break;
                }
            }

            if (depth != 0)
            {
                break;
            }

            remaining = string.Concat(remaining.AsSpan(0, open), remaining.AsSpan(close + 1));
            open = remaining.IndexOf("@supports", StringComparison.Ordinal);
        }

        return remaining;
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

    /// <summary>
    /// Which side of the report a library item belongs on, and whose artwork a card asks for.
    /// </summary>
    private static void ClassificationTests()
    {
        Section("films and shows, however the play was logged");

        // The kinds a play can be logged against. Live TV has no entity type of its own in the
        // library, so there is nothing here to test.
        (string Name, BaseItem Item, bool Television)[] kinds =
        [
            ("a film", new Movie(), false),
            ("a trailer", new Trailer(), false),
            ("a music video", new MusicVideo(), false),
            ("a box set", new BoxSet(), false),
            ("an episode", new Episode(), true),
            ("a series", new Series(), true),
            ("a season", new Season(), true)
        ];

        foreach (var (name, item, television) in kinds)
        {
            var answered = ItemResolver.IsTelevision(item);
            Check($"{name} belongs on the {(television ? "shows" : "films")} side", answered == television, answered);
        }

        // What a real server produced: plays logged against the series itself, no case for a Series in
        // the resolver, and a fall-through that filed them as films - with the series' genres and the
        // series' year, because that is where those live. The most watched "film" of the year came out
        // as Taskmaster at 59 plays, while the same show sat in the shows list as well, rebuilt from
        // its episode rows, and the two lists disagreed about how long it had been watched.
        var seriesPlay = Row(SeriesId, "Severance", null, "2025-02-02 20:00:00", 5400, "Android", "Living Room TV");
        var extraItems = new Dictionary<Guid, ResolvedItem>
        {
            [SeriesId] = new ResolvedItem(
                SeriesId,
                "Severance",
                true,
                2022,
                ["Drama", "Mystery"],
                TimeSpan.TicksPerMinute * 52,
                SeriesId,
                "Severance")
        };

        var both = Build([.. Rows(), seriesPlay], new PluginConfiguration(), extraItems: extraItems);

        Check(
            "a series played as itself is not filed as a film",
            both.TopMovies.All(static m => m.Name != "Severance"),
            string.Join(", ", both.TopMovies.Select(static m => m.Name)));
        Check(
            "a series played as itself appears once, among the shows",
            both.TopSeries.Count == 1 && both.TopSeries[0].Name == "Severance",
            string.Join(", ", both.TopSeries.Select(static s => s.Name + ":" + s.Hours)));
        Check(
            "its hours join the show's instead of counting twice",
            Close(both.TopSeries[0].Hours, 4.5, 0.02),
            both.TopSeries[0].Hours.ToString("0.00", CultureInfo.InvariantCulture));
        Check(
            "the counts of films and shows hold while it moves",
            both.Totals.MoviesWatched == 3 && both.Totals.SeriesWatched == 1,
            both.Totals.MoviesWatched + " films, " + both.Totals.SeriesWatched + " shows");

        // An episode carries no primary image of its own and the image service will not climb to the
        // parent for one, so every show card rendered a grey box with a question mark on it.
        var seriesArt = SeriesId.ToString("N", CultureInfo.InvariantCulture);
        var duneArt = DuneId.ToString("N", CultureInfo.InvariantCulture);
        Check(
            "a show card asks the series for artwork",
            both.TopSeries[0].ImagePath?.Contains(seriesArt, StringComparison.OrdinalIgnoreCase) == true,
            both.TopSeries[0].ImagePath);
        Check("a show card opens the series page, where its art is", both.TopSeries[0].ItemId == seriesArt, both.TopSeries[0].ItemId);
        Check("a film card still asks the film itself", both.TopMovies[0].ImagePath?.Contains(duneArt, StringComparison.OrdinalIgnoreCase) == true,
            both.TopMovies[0].ImagePath);
    }

    private static WrappedReport Build(
        List<JellystatActivityRow> rows,
        PluginConfiguration config,
        List<JellystatActivityRow>? previous = null,
        TimeZoneInfo? timeZone = null,
        Dictionary<Guid, ResolvedItem>? extraItems = null)
    {
        config.ReportYearOverride = 2025;
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var zone = timeZone ?? TimeZoneInfo.Utc;

        var items = new Dictionary<Guid, ResolvedItem>
        {
            [DuneId] = new ResolvedItem(DuneId, "Dune", false, 2021, ["Science Fiction", "Action"], TimeSpan.TicksPerMinute * 155, null, null),
            [ArrivalId] = new ResolvedItem(ArrivalId, "Arrival", false, 2016, ["Science Fiction", "Drama"], TimeSpan.TicksPerMinute * 144, null, null),
            // Episodes carry the series' genres, which is what ItemResolver does for them.
            [Episode1] = Episode(Episode1, "Good News About Hell"),
            [Episode2] = Episode(Episode2, "The Weirdest One"),
            [Episode3] = Episode(Episode3, "Hello Goodbye"),
            [Episode4] = Episode(Episode4, "The Outie")
        };

        // For a test that needs a kind of library item this year's rows do not contain, such as a play
        // the server logged against the series itself.
        if (extraItems is not null)
        {
            foreach (var pair in extraItems)
            {
                items[pair.Key] = pair.Value;
            }
        }

        return ReportAggregator.Build(new WrappedBuildContext
        {
            Config = config,
            Window = ReleaseCalendar.Evaluate(config, now, zone),
            UserId = Guid.NewGuid().ToString("N"),
            UserName = "tester",
            Rows = rows,
            PreviousYearRows = config.CompareWithPreviousYear ? previous : null,
            TimeZone = zone,
            Items = items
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

    /// <summary>
    /// Reads JSON in the shape Jellystat's Node/knex stack actually puts on the wire. Written because a
    /// real install failed with "The JSON value could not be converted to System.Int64. Path:
    /// $.results[0].Id": the row id is a text column, this plugin had declared it a long, and six users
    /// lost their year to a field the plugin never reads. Those scalars are now read tolerantly, and
    /// nothing this plugin ignores is declared at all.
    /// </summary>
    private static void WireShapeTests()
    {
        Section("reading Jellystat's real JSON shapes");

        var payload = """
        {
          "current_page": "1",
          "pages": 1,
          "size": "500",
          "sort": "ActivityDateInserted",
          "desc": true,
          "results": [
            { "Id": "1735689600000-a1b2", "IsPaused": false,
              "UserId": "6f2a4e1c-0000-0000-0000-000000000001", "UserName": "mia",
              "Client": "Jellyfin Web", "DeviceName": "Chrome",
              "NowPlayingItemId": "11111111-1111-1111-1111-111111111111",
              "NowPlayingItemName": "Dune", "SeriesName": null, "EpisodeId": null,
              "PlaybackDuration": "7180", "ActivityDateInserted": "2025-03-01T20:15:00.000Z",
              "PlayMethod": "DirectPlay", "EpisodeNumber": null, "SeasonNumber": null,
              "FullName": "Dune" },
            { "Id": null, "IsPaused": 0,
              "NowPlayingItemId": "33333333-3333-3333-3333-333333333331",
              "NowPlayingItemName": "Good News About Hell", "SeriesName": "Severance",
              "EpisodeId": "33333333-3333-3333-3333-333333333331",
              "PlaybackDuration": 2700.50, "ActivityDateInserted": "2025-03-03 18:00:00",
              "EpisodeNumber": "1", "SeasonNumber": "1",
              "FullName": "Severance : S1E1 - Good News About Hell" },
            { "Id": 42, "NowPlayingItemName": { "unexpected": "structure" },
              "PlaybackDuration": "not-a-number", "ActivityDateInserted": null },
            { "Id": "7", "NowPlayingItemName": "Unfinished",
              "PlaybackDuration": null, "ActivityDateInserted": "garbage",
              "NowPlayingItemId": "not-even-a-guid" }
          ]
        }
        """;

        JellystatHistoryPage? page = null;
        var threw = false;
        try
        {
            page = System.Text.Json.JsonSerializer.Deserialize<JellystatHistoryPage>(payload, TolerantJson.Options);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"        {ex.Message}");
            threw = true;
        }

        Check("a page in Jellystat's own shapes deserializes", !threw && page is not null);
        if (page is null)
        {
            return;
        }

        Check("paging hints quoted from the query string still read as numbers",
            page.CurrentPage == 1 && page.Size == 500 && page.Pages == 1,
            $"{page.CurrentPage}/{page.Size}/{page.Pages}");
        Check("every row on the page binds, including the nonsense ones", page.Results.Length == 4);

        var rows = page.Results
            .Select(element => element.Deserialize<JellystatActivityRow>(TolerantJson.Options))
            .Where(row => row is not null)
            .ToList();
        Check("no row throws when bound one at a time", rows.Count == 4, rows.Count);

        var movie = rows[0]!;
        Check("a text row id is simply not our business", movie.UserId == "6f2a4e1c-0000-0000-0000-000000000001");
        Check("a bigint duration arriving as a string is read as seconds", Close(movie.PlaybackDuration ?? 0, 7180, 0.001),
            movie.PlaybackDuration);
        Check("an ISO timestamp with an offset is honoured", movie.Timestamp(0) == new DateTimeOffset(2025, 3, 1, 20, 15, 0, TimeSpan.Zero),
            movie.Timestamp(0)?.ToString("o", CultureInfo.InvariantCulture));

        var episode = rows[1]!;
        Check("a fractional duration reads", Close(episode.PlaybackDuration ?? 0, 2700.5, 0.001), episode.PlaybackDuration);
        Check("0 for a boolean reads as false", episode.IsPaused == false, episode.IsPaused);
        Check("a season and episode quoted as strings read as numbers",
            episode.SeasonNumber == 1 && episode.EpisodeNumber == 1,
            $"S{episode.SeasonNumber}E{episode.EpisodeNumber}");
        Check("a timestamp with no offset is UTC, not the server's zone",
            episode.Timestamp(0) == new DateTimeOffset(2025, 3, 3, 18, 0, 0, TimeSpan.Zero),
            episode.Timestamp(0)?.ToString("o", CultureInfo.InvariantCulture));
        Check("the composed name is what a viewer would recognise", episode.DisplayName() == "Severance : S1E1 - Good News About Hell",
            episode.DisplayName());

        var nonsense = rows[2]!;
        Check("a structure where a string belongs yields no name rather than an exception",
            nonsense.NowPlayingItemName is null, nonsense.NowPlayingItemName);
        Check("an unparsable duration means no duration, not zero watched", nonsense.PlaybackDuration is null,
            nonsense.PlaybackDuration);
        Check("a row with no timestamp is not silently dated to the epoch", nonsense.Timestamp(0) is null);

        var unanchored = rows[3]!;
        Check("an unparseable timestamp is reported as absent", unanchored.Timestamp(0) is null);
        Check("an item id that is not a Guid resolves to nothing", unanchored.ItemId() is null);
        Check("a row with nothing on it still has a name to show", unanchored.DisplayName() == "Unfinished",
            unanchored.DisplayName());

        Section("rows that watch nothing do not bend a report");
        var readable = rows.OfType<JellystatActivityRow>().Where(r => r.Timestamp(0) is not null).ToList();
        Check("the two dated rows are the only ones a report can use", readable.Count == 2, readable.Count);

        var built = Build(readable, WindowConfig());
        Check("they make a report counting one film and one episode",
            built.Totals.MoviesWatched == 1 && built.Totals.EpisodesWatched == 1,
            $"{built.Totals.MoviesWatched} films, {built.Totals.EpisodesWatched} episodes");
        Check("a string bigint and a fractional one add up to the same seconds",
            built.Totals.TotalSeconds == 9880, built.Totals.TotalSeconds);
        Check("the movies and shows split by what Jellyfin says the item is",
            Close(built.Totals.MovieHours, 2.0, 0.02) && Close(built.Totals.ShowHours, 0.75, 0.06),
            $"{built.Totals.MovieHours:0.00} film / {built.Totals.ShowHours:0.00} shows");

        Section("which requests count as the web client's document");
        // The tab exists because this plugin rewrites the HTML of the page that boots the client, so a
        // path missed here is a tab that never appears - on every server, for every user, with a clean
        // log and a settings page insisting everything is configured. "/web/" is the address a browser
        // uses; the fragment in /web/#/home never reaches the server, so "/web/index.html" is not what
        // arrives. Checking the second and never the first is how this shipped.
        (string Path, bool IsDocument)[] Documents =
        {
            ("/", true),
            ("/index.html", true),
            ("/web", true),
            ("/web/", true),
            ("/web/index.html", true),
            ("/Web/Index.HTML", true),
            ("/web/index", false),
            ("/web/app.js", false),
            ("/web/serviceworker.js", false),
            ("/web/favicon.ico", false),
            ("/System/Info", false),
            ("/Items", false),
            ("/YearInReview/Client/Script", false),
            ("/Web/ConfigurationPage", false),
            (string.Empty, false),
        };
        foreach (var (path, isDocument) in Documents)
        {
            Check($"\"{path}\" is {(isDocument ? "a document to rewrite" : "left alone")}",
                ShellPaths.IsShell(path) == isDocument, ShellPaths.IsShell(path));
        }

        Check("no path at all is not a document", !ShellPaths.IsShell(null));
    }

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
