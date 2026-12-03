using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.YearInReview.Models;

/// <summary>The per-user annual report, as handed to the browser.</summary>
/// <remarks>
/// Serialized with camelCase by the controller, so the client contract does not follow server-side
/// renames of these members. Property names here are what the tab's JavaScript reads.
/// </remarks>
public sealed class WrappedReport
{
    /// <summary>Gets the year being reviewed.</summary>
    public int Year { get; set; }

    /// <summary>Gets the Jellyfin user id the report belongs to.</summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>Gets the user name, for headings.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>Gets when the report was generated.</summary>
    public DateTimeOffset GeneratedAtUtc { get; set; }

    /// <summary>Gets the first instant of the reviewed period.</summary>
    public DateTimeOffset PeriodStartUtc { get; set; }

    /// <summary>Gets the last instant covered, which is "now" for the current year.</summary>
    public DateTimeOffset PeriodEndUtc { get; set; }

    /// <summary>Gets the headline numbers.</summary>
    public WrappedTotals Totals { get; set; } = new();

    /// <summary>Gets the same totals for the year before, when comparison is enabled. Null on the first run for a user.</summary>
    public WrappedTotals? PreviousYear { get; set; }

    /// <summary>Gets the top movies, most-watched first.</summary>
    public List<WrappedTopItem> TopMovies { get; set; } = [];

    /// <summary>Gets the top series, most-watched first.</summary>
    public List<WrappedTopItem> TopSeries { get; set; } = [];

    /// <summary>Gets genres by watched time.</summary>
    public List<WrappedGenre> Genres { get; set; } = [];

    /// <summary>Gets watched hours per weekday, index 0 is Monday.</summary>
    public double[] HoursByDayOfWeek { get; set; } = new double[7];

    /// <summary>Gets watched minutes per hour of day, index 0 is midnight in the configured time zone.</summary>
    public double[] MinutesByHourOfDay { get; set; } = new double[24];

    /// <summary>Gets clients by watched time.</summary>
    public List<WrappedNamedStat> Clients { get; set; } = [];

    /// <summary>Gets devices by watched time.</summary>
    public List<WrappedNamedStat> Devices { get; set; } = [];

    /// <summary>Gets the first thing watched in the period.</summary>
    public WrappedHighlight? FirstWatch { get; set; }

    /// <summary>Gets the most recent thing watched in the period.</summary>
    public WrappedHighlight? LastWatch { get; set; }

    /// <summary>Gets the biggest single day.</summary>
    public WrappedHighlight? LongestDay { get; set; }

    /// <summary>Gets the longest single sitting.</summary>
    public WrappedHighlight? TopBinge { get; set; }

    /// <summary>Gets the user's rank by watched time among users with a report for this year. Null when unknown.</summary>
    public int? Rank { get; set; }

    /// <summary>Gets how many users the rank is measured against.</summary>
    public int? RankedUserCount { get; set; }

    /// <summary>Gets how many watched items no longer exist in the library, so their time is counted but unnamed.</summary>
    public int UnresolvedItems { get; set; }

    /// <summary>Gets operator-visible notes about incomplete data.</summary>
    public List<string> Notes { get; set; } = [];
}

/// <summary>Headline totals for one period.</summary>
public sealed class WrappedTotals
{
    /// <summary>Gets total watched seconds.</summary>
    public long TotalSeconds { get; set; }

    /// <summary>Gets total watched hours, rounded to one decimal.</summary>
    public double TotalHours { get; set; }

    /// <summary>Gets hours spent on movies.</summary>
    public double MovieHours { get; set; }

    /// <summary>Gets hours spent on TV.</summary>
    public double ShowHours { get; set; }

    /// <summary>Gets distinct movies watched.</summary>
    public int MoviesWatched { get; set; }

    /// <summary>Gets distinct episodes watched.</summary>
    public int EpisodesWatched { get; set; }

    /// <summary>Gets distinct series watched.</summary>
    public int SeriesWatched { get; set; }

    /// <summary>Gets days on which anything was watched.</summary>
    public int ActiveDays { get; set; }

    /// <summary>Gets average hours per active day.</summary>
    public double HoursPerActiveDay { get; set; }

    /// <summary>Gets movies watched to at least 90 percent of their runtime.</summary>
    public int MoviesFinished { get; set; }
}

/// <summary>A top-list entry for a movie or a series.</summary>
public sealed class WrappedTopItem
{
    /// <summary>Gets the Jellyfin item id, null when the item is gone from the library.</summary>
    public string? ItemId { get; set; }

    /// <summary>Gets the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets watched hours.</summary>
    public double Hours { get; set; }

    /// <summary>Gets how many separate plays contributed.</summary>
    public int Plays { get; set; }

    /// <summary>Gets the release year from Jellyfin metadata.</summary>
    public int? ReleaseYear { get; set; }

    /// <summary>Gets genres from Jellyfin metadata.</summary>
    public List<string> Genres { get; set; } = [];

    /// <summary>Gets episodes watched, for series only.</summary>
    public int? EpisodesWatched { get; set; }

    /// <summary>Gets a relative poster URL for the browser to resolve through the web client.</summary>
    public string? ImagePath { get; set; }
}

/// <summary>Watched time attributed to one genre.</summary>
/// <param name="Name">Genre name.</param>
/// <param name="Hours">Watched hours.</param>
/// <param name="Share">Share of all watched time, 0 to 1.</param>
public readonly record struct WrappedGenre(string Name, double Hours, double Share);

/// <summary>Watched time attributed to a client or device name.</summary>
/// <param name="Name">Client or device name.</param>
/// <param name="Hours">Watched hours.</param>
public readonly record struct WrappedNamedStat(string Name, double Hours);

/// <summary>A single standout moment.</summary>
public sealed class WrappedHighlight
{
    /// <summary>Gets the item id, when known.</summary>
    public string? ItemId { get; set; }

    /// <summary>Gets the display name, or a description for day-length highlights.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets when it happened.</summary>
    public DateTimeOffset? WhenUtc { get; set; }

    /// <summary>Gets the hours involved.</summary>
    public double Hours { get; set; }

    /// <summary>Gets a count, such as episodes in one sitting.</summary>
    public int? Count { get; set; }
}

/// <summary>What the browser is allowed to show right now.</summary>
public sealed class WrappedStatus
{
    /// <summary>Gets whether the plugin is enabled at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets whether the tab should appear for this user right now.</summary>
    public bool Visible { get; set; }

    /// <summary>Gets whether the release window is currently open.</summary>
    public bool Unlocked { get; set; }

    /// <summary>Gets the year that would be reviewed.</summary>
    public int Year { get; set; }

    /// <summary>Gets the years this user can open, newest first.</summary>
    public List<int> Years { get; set; } = [];

    /// <summary>Gets the tab label.</summary>
    public string TabLabel { get; set; } = DefaultTabLabel;

    /// <summary>
    /// Text on the header entry when the administrator has left the setting empty.
    /// </summary>
    /// <remarks>
    /// Named because three places need the same word: this model, the status builder that fills it in
    /// for a blank setting, and the client, which answers before the first status arrives.
    /// </remarks>
    public const string DefaultTabLabel = "Wrapped";

    /// <summary>Gets when the current or next window opens, for the countdown.</summary>
    public DateTimeOffset? OpensUtc { get; set; }

    /// <summary>Gets when the current window closes.</summary>
    public DateTimeOffset? ClosesUtc { get; set; }

    /// <summary>Gets whether the caller is an administrator, which unlocks the tools in the tab footer.</summary>
    public bool IsAdmin { get; set; }

    /// <summary>Gets why the tab is hidden, for the dashboard and logs. Null when visible.</summary>
    public string? Reason { get; set; }
}
