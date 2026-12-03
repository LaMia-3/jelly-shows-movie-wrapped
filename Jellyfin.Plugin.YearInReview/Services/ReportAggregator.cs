using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Jellystat;
using Jellyfin.Plugin.YearInReview.Models;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>A watched thing at a moment, kept for the first/last watch highlights.</summary>
/// <param name="Instant">When it stopped, in the zone Jellystat meant.</param>
/// <param name="Name">Display name at the time it was aggregated.</param>
internal sealed record WatchMoment(DateTimeOffset Instant, string Name);

/// <summary>Inputs for <see cref="ReportAggregator.Build"/>.</summary>
public sealed class WrappedBuildContext
{
    /// <summary>Gets or sets plugin configuration, for the top-N size and filters.</summary>
    public required PluginConfiguration Config { get; init; }

    /// <summary>Gets or sets the evaluated release window, which carries the reviewed period.</summary>
    public required ReleaseWindow Window { get; init; }

    /// <summary>Gets or sets the Jellyfin user id.</summary>
    public required string UserId { get; init; }

    /// <summary>Gets or sets the user name.</summary>
    public required string UserName { get; init; }

    /// <summary>Gets or sets the playback rows, oldest first.</summary>
    public required IReadOnlyList<JellystatActivityRow> Rows { get; init; }

    /// <summary>Gets or sets library metadata for the ids in <see cref="Rows"/>.</summary>
    public IReadOnlyDictionary<Guid, ResolvedItem> Items { get; init; } = new Dictionary<Guid, ResolvedItem>();

    /// <summary>Gets or sets the time zone that day and hour buckets are measured in.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Local;

    /// <summary>Gets or sets the previous year's rows, used only for the comparison totals.</summary>
    public IReadOnlyList<JellystatActivityRow>? PreviousYearRows { get; init; }
}

/// <summary>
/// Turns raw playback rows into the report. Pure: no I/O, no clock, so the odd cases are testable.
/// </summary>
public static class ReportAggregator
{
    private const double SecondsPerHour = 3600d;
    private const double FinishedFraction = 0.9;

    // A new sitting starts when the gap since the previous stop exceeds this. Four hours is long
    // enough that "fell asleep, woke up, finished the season" stays one binge, and short enough
    // that two separate evenings do not merge.
    private static readonly TimeSpan BingeGap = TimeSpan.FromHours(4);

    /// <summary>Builds a report.</summary>
    /// <param name="context">The rows, their metadata and the period they were pulled for.</param>
    /// <returns>The report, without a rank; the caller fills rank from the store.</returns>
    public static WrappedReport Build(WrappedBuildContext context)
    {
        var config = context.Config;
        var timeZone = context.TimeZone;
        var items = context.Items;
        var correction = config.TimestampCorrectionHours;

        var state = new Accumulator();

        foreach (var row in context.Rows)
        {
            var instant = row.Timestamp(correction);
            if (instant is null)
            {
                state.SkippedTimestamps++;
                continue;
            }

            var seconds = row.PlaybackDuration ?? 0d;
            if (seconds <= 0d)
            {
                continue;
            }

            if (seconds < config.MinimumPlaySeconds)
            {
                // Scrubbing and two-second abandons. Counted nowhere, including "active days".
                state.SkippedShortPlays++;
                continue;
            }

            var id = row.ItemId();
            ResolvedItem? resolved = id.HasValue && items.TryGetValue(id.Value, out var found) ? found : null;
            if (id.HasValue && resolved is null)
            {
                state.UnresolvedItems++;
            }

            var isEpisode = resolved?.IsEpisode ?? row.LooksLikeEpisode();
            if (isEpisode && !config.IncludeShows)
            {
                continue;
            }

            if (!isEpisode && !config.IncludeMovies)
            {
                continue;
            }

            var name = resolved?.Name ?? row.DisplayName();
            var local = TimeZoneInfo.ConvertTime(instant.Value, timeZone);

            state.AddTime(local, seconds);

            if (state.First is null || instant < state.First.Instant)
            {
                state.First = new WatchMoment(instant.Value, name);
            }

            if (state.Last is null || instant >= state.Last.Instant)
            {
                state.Last = new WatchMoment(instant.Value, name);
            }

            AddNamed(state.Clients, row.Client, seconds);
            AddNamed(state.Devices, row.DeviceName, seconds);

            var genres = resolved?.Genres;
            if (genres is { Count: > 0 })
            {
                foreach (var genre in genres)
                {
                    if (!string.IsNullOrWhiteSpace(genre))
                    {
                        AddNamed(state.Genres, genre, seconds);
                    }
                }
            }

            if (isEpisode)
            {
                var seriesKey = resolved?.SeriesId?.ToString("N", CultureInfo.InvariantCulture)
                    ?? ("name:" + (resolved?.SeriesName ?? row.SeriesName ?? name));
                var seriesName = resolved?.SeriesName ?? row.SeriesName ?? name;

                var entry = state.Show(seriesKey, seriesName, resolved);
                entry.Seconds += seconds;
                entry.Plays++;

                // One stop of a session is not proof of a distinct episode, so fall back to the played item id.
                var episodeKey = row.EpisodeId ?? row.NowPlayingItemId ?? (seriesKey + "|" + name);
                if (state.Episodes.Add(seriesKey + "|" + episodeKey))
                {
                    entry.Children++;
                }

                state.AddBingeRow(seriesKey, seriesName, instant.Value, seconds, episodeKey);
            }
            else
            {
                var movieKey = id?.ToString("N", CultureInfo.InvariantCulture) ?? ("name:" + name);
                var entry = state.Movie(movieKey, name, resolved);
                entry.Seconds += seconds;
                entry.Plays++;
                state.AddBingeRow(movieKey, name, instant.Value, seconds, movieKey);
            }
        }

        var report = new WrappedReport
        {
            Year = context.Window.ReportYear,
            UserId = context.UserId,
            UserName = context.UserName,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            PeriodStartUtc = context.Window.PeriodStart.ToUniversalTime(),
            PeriodEndUtc = context.Window.PeriodEnd.ToUniversalTime(),
            Totals = state.Totals(config),
            TopMovies = state.TopMovies(config.TopN),
            TopSeries = state.TopShows(config.TopN),
            Genres = state.TopGenres(),
            Clients = TopNamed(state.Clients),
            Devices = TopNamed(state.Devices),
            UnresolvedItems = state.UnresolvedItems
        };

        for (var hour = 0; hour < 24; hour++)
        {
            report.MinutesByHourOfDay[hour] = Math.Round(state.HoursByHour[hour] / 60d, 1);
        }

        for (var day = 0; day < 7; day++)
        {
            report.HoursByDayOfWeek[day] = Math.Round(state.HoursByDayOfWeek[day] / SecondsPerHour, 1);
        }

        if (state.First is { } firstWatch)
        {
            report.FirstWatch = new WrappedHighlight
            {
                Name = firstWatch.Name,
                WhenUtc = firstWatch.Instant.ToUniversalTime()
            };
        }

        if (state.Last is { } lastWatch)
        {
            report.LastWatch = new WrappedHighlight
            {
                Name = lastWatch.Name,
                WhenUtc = lastWatch.Instant.ToUniversalTime()
            };
        }

        if (state.LongestDay() is { } longestDay)
        {
            report.LongestDay = new WrappedHighlight
            {
                Name = longestDay.Date.ToString("dddd d MMMM", CultureInfo.CurrentCulture),
                WhenUtc = MidnightUtc(longestDay.Date, timeZone),
                Hours = Math.Round(longestDay.Seconds / SecondsPerHour, 1)
            };
        }

        if (state.BestBinge() is { } binge)
        {
            report.TopBinge = new WrappedHighlight
            {
                Name = binge.Name,
                WhenUtc = binge.StartUtc,
                Hours = Math.Round(binge.Seconds / SecondsPerHour, 1),
                Count = binge.Count
            };
        }

        if (context.PreviousYearRows is { } previousRows)
        {
            report.PreviousYear = SummarizeTotals(previousRows, config, timeZone);
        }

        if (state.UnresolvedItems > 0)
        {
            report.Notes.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} watched item(s) are no longer in the library; their time counts but they cannot be named or pictured.",
                state.UnresolvedItems));
        }

        if (state.SkippedShortPlays > 0)
        {
            report.Notes.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} play(s) shorter than {1}s were ignored.",
                state.SkippedShortPlays,
                config.MinimumPlaySeconds));
        }

        if (state.SkippedTimestamps > 0)
        {
            report.Notes.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0} row(s) had a timestamp Jellystat did not return in a readable form.",
                state.SkippedTimestamps));
        }

        return report;
    }

    /// <summary>Computes headline totals only, without library lookups.</summary>
    /// <remarks>
    /// The year-over-year comparison needs a number, not names, and it must not double the cost of
    /// a report by resolving last year's items too. Episode detection falls back to the row itself.
    /// </remarks>
    /// <param name="rows">Rows for the compared period.</param>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="timeZone">Time zone for the active-day count.</param>
    /// <returns>The totals.</returns>
    public static WrappedTotals SummarizeTotals(
        IReadOnlyList<JellystatActivityRow> rows,
        PluginConfiguration config,
        TimeZoneInfo timeZone)
    {
        var state = new Accumulator();

        foreach (var row in rows)
        {
            var instant = row.Timestamp(config.TimestampCorrectionHours);
            var seconds = row.PlaybackDuration ?? 0d;
            if (instant is null || seconds < config.MinimumPlaySeconds)
            {
                continue;
            }

            var isEpisode = row.LooksLikeEpisode();
            if (isEpisode && !config.IncludeShows)
            {
                continue;
            }

            if (!isEpisode && !config.IncludeMovies)
            {
                continue;
            }

            state.AddTime(TimeZoneInfo.ConvertTime(instant.Value, timeZone), seconds);

            if (isEpisode)
            {
                var key = row.SeriesName ?? row.NowPlayingItemName ?? "unknown";
                state.Show(key, key, null).Seconds += seconds;
                if (row.EpisodeId is not null)
                {
                    state.Episodes.Add(key + "|" + row.EpisodeId);
                }
            }
            else
            {
                state.Movie(row.NowPlayingItemId ?? row.NowPlayingItemName ?? "unknown", row.NowPlayingItemName ?? "unknown", null)
                    .Seconds += seconds;
            }
        }

        return state.Totals(config);
    }

    /// <summary>Converts a local calendar date, at midnight, to UTC.</summary>
    /// <param name="day">The day.</param>
    /// <param name="timeZone">Zone the day was measured in.</param>
    /// <returns>Instant of that midnight, or UTC midnight when the zone has no such instant (the rare spring-forward day).</returns>
    private static DateTimeOffset MidnightUtc(DateOnly day, TimeZoneInfo timeZone)
    {
        var wallClock = DateTime.SpecifyKind(day.ToDateTime(new TimeOnly(0, 0)), DateTimeKind.Unspecified);
        try
        {
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(wallClock, timeZone));
        }
        catch (ArgumentException)
        {
            return new DateTimeOffset(wallClock, TimeSpan.Zero);
        }
    }

    private static void AddNamed(Dictionary<string, double> target, string? key, double seconds)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        target[key] = target.GetValueOrDefault(key) + seconds;
    }

    private static List<WrappedNamedStat> TopNamed(Dictionary<string, double> source)
    {
        var list = new List<WrappedNamedStat>(source.Count);
        foreach (var pair in source)
        {
            list.Add(new WrappedNamedStat(pair.Key, Math.Round(pair.Value / SecondsPerHour, 1)));
        }

        list.Sort(static (a, b) => b.Hours.CompareTo(a.Hours));
        return list;
    }

    private sealed class Accumulator
    {
        private readonly Dictionary<string, Entry> _movies = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Entry> _shows = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _genres = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _clients = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _devices = new(StringComparer.Ordinal);
        private readonly Dictionary<DateOnly, double> _secondsByDay = new();
        private readonly Dictionary<string, List<BingeRow>> _bingeRows = new(StringComparer.Ordinal);

        internal readonly double[] HoursByHour = new double[24];
        internal readonly double[] HoursByDayOfWeek = new double[7];
        internal readonly HashSet<string> Episodes = new(StringComparer.Ordinal);

        internal WatchMoment? First { get; set; }

        internal WatchMoment? Last { get; set; }

        internal int UnresolvedItems { get; set; }

        internal int SkippedShortPlays { get; set; }

        internal int SkippedTimestamps { get; set; }

        internal Dictionary<string, double> Genres => _genres;

        internal Dictionary<string, double> Clients => _clients;

        internal Dictionary<string, double> Devices => _devices;

        internal double TotalSeconds { get; private set; }

        internal void AddTime(DateTimeOffset local, double seconds)
        {
            TotalSeconds += seconds;

            // DateOnly, because "which days did they watch" must not depend on the time of day.
            var day = DateOnly.FromDateTime(local.Date);
            _secondsByDay[day] = _secondsByDay.TryGetValue(day, out var existing) ? existing + seconds : seconds;
            HoursByHour[local.Hour] += seconds;

            // Index 0 is Monday, which is how the client labels the bars.
            HoursByDayOfWeek[((int)local.DayOfWeek + 6) % 7] += seconds;
        }

        internal Entry Movie(string key, string name, ResolvedItem? resolved)
        {
            if (!_movies.TryGetValue(key, out var entry))
            {
                entry = new Entry(name, resolved);
                _movies[key] = entry;
            }

            return entry;
        }

        internal Entry Show(string key, string name, ResolvedItem? resolved)
        {
            if (!_shows.TryGetValue(key, out var entry))
            {
                entry = new Entry(name, resolved);
                _shows[key] = entry;
            }

            return entry;
        }

        internal void AddBingeRow(string key, string name, DateTimeOffset instant, double seconds, string childKey)
        {
            if (!_bingeRows.TryGetValue(key, out var rows))
            {
                rows = [];
                _bingeRows[key] = rows;
            }

            rows.Add(new BingeRow(name, instant, seconds, childKey));
        }

        internal WrappedTotals Totals(PluginConfiguration config)
        {
            // Seconds are tracked per entry, so movie and show splits come from the entries rather
            // than a second pass over the rows.
            double movieSeconds = 0d, showSeconds = 0d;
            var finished = 0;

            foreach (var entry in _movies.Values)
            {
                movieSeconds += entry.Seconds;
                if (entry.RuntimeSeconds is { } runtime && runtime > 0 && entry.Seconds >= runtime * FinishedFraction)
                {
                    finished++;
                }
            }

            foreach (var entry in _shows.Values)
            {
                showSeconds += entry.Seconds;
            }

            var activeDays = _secondsByDay.Count;

            return new WrappedTotals
            {
                TotalSeconds = (long)Math.Round(TotalSeconds),
                TotalHours = Round(TotalSeconds),
                MovieHours = Round(movieSeconds),
                ShowHours = Round(showSeconds),
                MoviesWatched = _movies.Count,
                EpisodesWatched = Episodes.Count,
                SeriesWatched = _shows.Count,
                ActiveDays = activeDays,
                HoursPerActiveDay = activeDays == 0 ? 0 : Math.Round(TotalSeconds / activeDays / SecondsPerHour, 1),
                MoviesFinished = finished
            };
        }

        internal List<WrappedTopItem> TopMovies(int topN) => Top(_movies, topN, false);

        internal List<WrappedTopItem> TopShows(int topN) => Top(_shows, topN, true);

        internal List<WrappedGenre> TopGenres()
        {
            var list = new List<WrappedGenre>(_genres.Count);
            foreach (var pair in _genres)
            {
                var share = TotalSeconds <= 0 ? 0 : Math.Clamp(pair.Value / TotalSeconds, 0d, 1d);
                list.Add(new WrappedGenre(pair.Key, Round(pair.Value), Math.Round(share, 3)));
            }

            list.Sort(static (a, b) => b.Hours.CompareTo(a.Hours));
            return list;
        }

        internal (DateOnly Date, double Seconds)? LongestDay()
        {
            (DateOnly Date, double Seconds)? best = null;
            foreach (var pair in _secondsByDay)
            {
                if (best is null || pair.Value > best.Value.Seconds)
                {
                    best = (pair.Key, pair.Value);
                }
            }

            return best;
        }

        internal Binge? BestBinge()
        {
            Binge? best = null;

            foreach (var group in _bingeRows.Values)
            {
                group.Sort(static (a, b) => a.Instant.CompareTo(b.Instant));

                var start = group[0];
                var seconds = start.Seconds;
                var children = new HashSet<string>(StringComparer.Ordinal) { start.ChildKey };
                var previous = start;

                for (var i = 1; i <= group.Count; i++)
                {
                    var endsHere = i == group.Count || group[i].Instant - previous.Instant > BingeGap;

                    if (!endsHere)
                    {
                        var current = group[i];
                        seconds += current.Seconds;
                        children.Add(current.ChildKey);
                        previous = current;
                        continue;
                    }

                    // One item watched once is not a binge, however long it ran: rows are grouped per
                    // item, so every movie is a one-item sitting and would otherwise win every year.
                    if (children.Count >= 2 && (best is null || seconds > best.Seconds))
                    {
                        best = new Binge(start.Name, seconds, children.Count, start.Instant.ToUniversalTime());
                    }

                    if (i < group.Count)
                    {
                        start = group[i];
                        previous = group[i];
                        seconds = group[i].Seconds;
                        children = new HashSet<string>(StringComparer.Ordinal) { group[i].ChildKey };
                    }
                }
            }

            return best;
        }

        private static double Round(double seconds) => Math.Round(seconds / SecondsPerHour, 1);

        private static List<WrappedTopItem> Top(Dictionary<string, Entry> source, int topN, bool isSeries)
        {
            var list = new List<Entry>(source.Values);
            list.Sort(static (a, b) => b.Seconds.CompareTo(a.Seconds));

            var result = new List<WrappedTopItem>(Math.Min(topN, list.Count));
            for (var i = 0; i < list.Count && i < topN; i++)
            {
                var entry = list[i];
                result.Add(new WrappedTopItem
                {
                    // Only link items that actually exist; a deleted item has no page to open. A show
                    // links to its series, which is the page the card's artwork came from.
                    ItemId = entry.Resolved is null
                        ? null
                        : (isSeries ? entry.Resolved.ImageItemId : entry.Resolved.Id)
                            .ToString("N", CultureInfo.InvariantCulture),
                    Name = entry.Name,
                    Hours = Round(entry.Seconds),
                    Plays = entry.Plays,
                    ReleaseYear = entry.Resolved?.ReleaseYear,
                    Genres = entry.Resolved?.Genres is { Count: > 0 } g ? [.. g] : [],
                    EpisodesWatched = isSeries ? entry.Children : null,
                    // Relative, no leading slash: the browser resolves it against wherever the web
                    // client is mounted, which is also where the image service is. Asked of the
                    // series, because that is where the poster is; asked of an episode it 404s and the
                    // card renders a question mark.
                    ImagePath = entry.Resolved is null
                        ? null
                        : $"Items/{entry.Resolved.ImageItemId:N}/Images/Primary?fillWidth=320&fillHeight=480&quality=80&format=webp"
                });
            }

            return result;
        }

        internal sealed class Entry(string name, ResolvedItem? resolved)
        {
            internal string Name { get; } = name;

            internal ResolvedItem? Resolved { get; } = resolved;

            internal double Seconds { get; set; }

            internal int Plays { get; set; }

            internal int Children { get; set; }

            internal double? RuntimeSeconds
                => Resolved?.RuntimeTicks > 0 ? Resolved.RuntimeTicks!.Value / TimeSpan.TicksPerSecond : null;
        }

        private sealed record BingeRow(string Name, DateTimeOffset Instant, double Seconds, string ChildKey);

        internal sealed record Binge(string Name, double Seconds, int Count, DateTimeOffset StartUtc);
    }
}
