using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.YearInReview.Jellystat;

/// <summary>
/// One playback row from Jellystat's <c>getUserHistory</c>, i.e. one stop of one session.
/// </summary>
/// <remarks>
/// Property names mirror the Postgres column names, which arrive in PascalCase. Deserialization is
/// case-insensitive, so a Jellystat version that snake-cases its output still binds, and every scalar
/// is read through <see cref="TolerantJson"/> because the column types do not survive the trip through
/// node-postgres: <c>PlaybackDuration</c> is a <c>bigint</c> that JavaScript cannot hold, so it arrives
/// as a string, and the paging fields come back as the strings the query string carried.
/// Fields this plugin does not read are deliberately absent. <c>Id</c> was here as a <c>long</c> and
/// took every user's year with it when it turned out to be <c>text</c> in the schema (migration
/// <c>007_jf_playback_activity_table.js</c>) - a column nobody looks at has no business being a reason
/// a report fails, so it is not declared at all now.
/// </remarks>
public sealed class JellystatActivityRow
{
    /// <summary>Gets the Jellyfin user id, as a string. This is the same id Jellyfin uses.</summary>
    public string? UserId { get; init; }

    /// <summary>Gets the user name recorded at the time of playback.</summary>
    public string? UserName { get; init; }

    /// <summary>Gets the client app name, e.g. <c>Web</c>, <c>Jellyfin Android</c>.</summary>
    public string? Client { get; init; }

    /// <summary>Gets the device name, e.g. <c>Chrome on Windows</c>.</summary>
    public string? DeviceName { get; init; }

    /// <summary>Gets the played item id (a movie, or the episode for TV).</summary>
    public string? NowPlayingItemId { get; init; }

    /// <summary>Gets the played item name.</summary>
    public string? NowPlayingItemName { get; init; }

    /// <summary>Gets the series name, set for episodes only.</summary>
    public string? SeriesName { get; init; }

    /// <summary>Gets the episode id, set for episodes only.</summary>
    public string? EpisodeId { get; init; }

    /// <summary>Gets the season id, set for episodes only.</summary>
    public string? SeasonId { get; init; }

    /// <summary>Gets Jellystat's composed display name, "Series : S1E2 - Episode".</summary>
    public string? FullName { get; init; }

    /// <summary>Gets the episode number when Jellystat could resolve it.</summary>
    public int? EpisodeNumber { get; init; }

    /// <summary>Gets the season number when Jellystat could resolve it.</summary>
    public int? SeasonNumber { get; init; }

    /// <summary>Gets the watched seconds of this row. Null when Jellystat stored no duration.</summary>
    public double? PlaybackDuration { get; init; }

    /// <summary>Gets whether the row is a pause event rather than watched time.</summary>
    public bool? IsPaused { get; init; }

    /// <summary>Gets the play method, e.g. <c>DirectPlay</c>, <c>Transcode</c>.</summary>
    public string? PlayMethod { get; init; }

    /// <summary>Gets the raw timestamp string; use <see cref="Timestamp"/> to interpret it.</summary>
    public string? ActivityDateInserted { get; init; }

    /// <summary>
    /// Gets the row's instant.
    /// </summary>
    /// <remarks>
    /// Jellystat stores UTC wall clock and its API returns ISO 8601. A value with no offset is read
    /// as UTC, never as the Jellyfin server's local time, so a report does not change shape depending
    /// on where Jellyfin runs. <paramref name="correctionHours"/> covers a Jellystat container whose
    /// time zone made Node shift the values on the way out.
    /// </remarks>
    /// <param name="correctionHours">Whole and fractional hours to add to every parsed timestamp.</param>
    /// <returns>The instant, or null when Jellystat gave something unparseable.</returns>
    public DateTimeOffset? Timestamp(double correctionHours)
    {
        if (string.IsNullOrWhiteSpace(ActivityDateInserted))
        {
            return null;
        }

        if (!TryParseTimestamp(ActivityDateInserted, out var value))
        {
            return null;
        }

        return value.AddHours(correctionHours);
    }

    /// <summary>Gets whether this row is TV playback rather than a movie.</summary>
    /// <remarks>
    /// Only a fallback. The authoritative answer comes from the Jellyfin item, and that is what the
    /// aggregator uses when the item still exists in the library.
    /// </remarks>
    /// <returns>True when the row carries an episode id.</returns>
    public bool LooksLikeEpisode()
        => !string.IsNullOrWhiteSpace(EpisodeId) || !string.IsNullOrWhiteSpace(SeriesName);

    /// <summary>Gets the item id to resolve in Jellyfin.</summary>
    /// <returns>The parsed item id, or null when absent or not a Guid.</returns>
    public Guid? ItemId()
        => Guid.TryParse(NowPlayingItemId, out var id) ? id : null;

    /// <summary>Gets the display name for the row, preferring the composed one.</summary>
    /// <returns>A non-empty name.</returns>
    public string DisplayName()
        => !string.IsNullOrWhiteSpace(FullName)
            ? FullName!
            : !string.IsNullOrWhiteSpace(NowPlayingItemName)
                ? NowPlayingItemName!
                : "Unknown item";

    private static bool TryParseTimestamp(string raw, out DateTimeOffset value)
    {
        // Offset present: honour it. Offset absent: Postgres gave UTC wall clock.
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            var hasOffset = raw.EndsWith('Z')
                || (raw.LastIndexOfAny(['+', '-']) > 10);

            value = hasOffset
                ? parsed.ToUniversalTime()
                : new DateTimeOffset(parsed.UtcDateTime.Ticks, TimeSpan.Zero);
            return true;
        }

        value = default;
        return false;
    }
}

/// <summary>
/// A page of Jellystat user history.
/// </summary>
/// <remarks>
/// <see cref="Results"/> stays as unevaluated JSON on purpose. Binding the envelope is one thing; letting
/// one strange row throw and lose the other four hundred and ninety-nine is another. The client binds
/// each element and skips the ones it cannot read.
/// </remarks>
public sealed class JellystatHistoryPage
{
    /// <summary>Gets the 1-based page that was returned.</summary>
    [JsonPropertyName("current_page")]
    public int CurrentPage { get; init; }

    /// <summary>Gets the total number of pages for the filter.</summary>
    [JsonPropertyName("pages")]
    public int Pages { get; init; }

    /// <summary>Gets the page size the server used.</summary>
    [JsonPropertyName("size")]
    public int Size { get; init; }

    /// <summary>Gets the raw rows on this page, bound one at a time by the client.</summary>
    [JsonPropertyName("results")]
    public JsonElement[] Results { get; init; } = [];
}

/// <summary>Outcome of a Jellystat connectivity check.</summary>
/// <param name="Success">Whether the API answered and accepted the key.</param>
/// <param name="Message">Short human-readable result, safe to show in the dashboard.</param>
/// <param name="LatencyMs">Round-trip time in milliseconds.</param>
public readonly record struct JellystatProbeResult(bool Success, string Message, long LatencyMs);
