using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.YearInReview.Configuration;

/// <summary>
/// Plugin settings, persisted by Jellyfin to <c>plugins/configurations/*.xml</c>.
/// </summary>
/// <remarks>
/// Keep every property a simple settable type (string, int, bool). Jellyfin serializes this
/// with its own <c>IXmlSerializer</c>; collections and nullable value types round-trip badly.
/// </remarks>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the master switch. When false, no script is injected at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets the Jellystat base URL, e.g. <c>http://jellystat.internal:3000</c>.</summary>
    public string JellystatUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Jellystat API key (Jellystat Settings &gt; API key), sent as
    /// <c>x-api-token</c>. Jellystat uses one key for the whole server, not per user.
    /// </summary>
    public string JellystatApiKey { get; set; } = string.Empty;

    /// <summary>Gets or sets per-request timeout in seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 20;

    /// <summary>Gets or sets a comma separated list of Jellyfin user names that never see the tab.</summary>
    public string ExcludedUserNames { get; set; } = string.Empty;

    /// <summary>Gets or sets the release window's first day (month), the year-in-review unlock date.</summary>
    public int ReleaseStartMonth { get; set; } = 12;

    /// <summary>Gets or sets the release window's first day (day of month).</summary>
    public int ReleaseStartDay { get; set; } = 26;

    /// <summary>Gets or sets the release window's last day (month).</summary>
    public int ReleaseEndMonth { get; set; } = 1;

    /// <summary>Gets or sets the release window's last day (day of month).</summary>
    public int ReleaseEndDay { get; set; } = 31;

    /// <summary>Gets or sets whether administrators always see the tab, to preview before release.</summary>
    public bool ShowToAdministratorsOutsideWindow { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the tab is kept to administrators whatever the calendar says.
    /// </summary>
    /// <remarks>
    /// Development mode. The plugin can sit on a live server, producing real reports for real accounts,
    /// without anyone who is not an administrator seeing that it exists. The dashboard page stays
    /// reachable in this mode even when the release window is shut, since off-season is when the work
    /// happens.
    /// </remarks>
    public bool AdminOnly { get; set; }

    /// <summary>
    /// Gets or sets whether the plugin's page in the dashboard goes away with the release window.
    /// </summary>
    /// <remarks>
    /// On, the entry leaves the dashboard menu and the page's address starts returning 404 as soon as
    /// the window closes. See <see cref="KeepAdminDashboardLink"/> for staying in yourself.
    /// </remarks>
    public bool HideDashboardPageOutsideWindow { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the settings page keeps working by its direct address while it is hidden.
    /// </summary>
    /// <remarks>
    /// The way back in during the off-season. The menu entry is still gone, but an administrator who
    /// knows the address - and the address contains the plugin's id, so it is not guessable by accident
    /// rather than by design - still gets the page and its endpoints. With this off, a sealed dashboard
    /// is sealed for everybody and the settings file is the only way back.
    /// </remarks>
    public bool KeepAdminDashboardLink { get; set; }

    /// <summary>Gets or sets a year to review regardless of the calendar. 0 means automatic.</summary>
    public int ReportYearOverride { get; set; }

    /// <summary>Gets or sets whether users may switch to earlier years they already have a report for.</summary>
    public bool AllowBrowsingPreviousYears { get; set; } = true;

    /// <summary>Gets or sets how many entries each "top" list holds.</summary>
    public int TopN { get; set; } = 5;

    /// <summary>Gets or sets the shortest play, in seconds, that counts towards a title. Kills 2-second scrub noise.</summary>
    public int MinimumPlaySeconds { get; set; } = 30;

    /// <summary>Gets or sets whether movie playback is included.</summary>
    public bool IncludeMovies { get; set; } = true;

    /// <summary>Gets or sets whether TV playback is included.</summary>
    public bool IncludeShows { get; set; } = true;

    /// <summary>Gets or sets the tab label. Empty uses the year, e.g. "2026".</summary>
    public string TabLabel { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the <see cref="TimeZoneInfo.Id"/> used for "days watched", the hour-of-day
    /// chart and the release window. Empty uses the server's local time zone.
    /// </summary>
    public string TimeZoneId { get; set; } = string.Empty;

    /// <summary>Gets or sets how long a generated report stays valid, in minutes.</summary>
    public int ReportCacheMinutes { get; set; } = 180;

    /// <summary>Gets or sets the Jellystat page size used when paging user history.</summary>
    public int JellystatPageSize { get; set; } = 500;

    /// <summary>Gets or sets the hard cap on paged history requests per report, so a bad filter cannot loop forever.</summary>
    public int MaxHistoryPages { get; set; } = 80;

    /// <summary>Gets or sets whether the scheduled task pre-builds reports shortly before the window opens.</summary>
    public bool PrebuildBeforeRelease { get; set; } = true;

    /// <summary>Gets or sets how many days before the window opens the pre-build runs.</summary>
    public int PrebuildLeadDays { get; set; } = 3;

    /// <summary>Gets or sets whether to accept TLS certificates that do not validate (self-signed Jellystat).</summary>
    public bool AllowUntrustedTls { get; set; }

    /// <summary>Gets or sets whether administrators themselves appear in the ranked cohort.</summary>
    public bool IncludeAdministrators { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the report for the year still in flight is offered as partial, running
    /// data. When false, the report only appears once the reviewed year has ended.
    /// </summary>
    public bool ShowLiveProgressBeforeWindowEnd { get; set; } = true;

    /// <summary>Gets or sets whether to also read the year before, for the comparison figures.</summary>
    /// <remarks>Roughly doubles the rows read per report, and only the headline numbers use it.</remarks>
    public bool CompareWithPreviousYear { get; set; } = true;

    /// <summary>
    /// Gets or sets hours added to every Jellystat timestamp before it is bucketed by day and hour.
    /// </summary>
    /// <remarks>
    /// Jellystat keeps its inserted-at column as a timestamp without a time zone, so what "19:00"
    /// means depends on how that container was configured. Zero is right when it stores UTC and the
    /// review time zone is applied afterwards; set this to your UTC offset when late-night watching
    /// lands on the following day.
    /// </remarks>
    public int TimestampCorrectionHours { get; set; }

    /// <summary>Whether the settings are complete enough to reach Jellystat.</summary>
    /// <returns>True when a URL and an API key are set.</returns>
    public bool IsJellystatConfigured()
        => !string.IsNullOrWhiteSpace(JellystatUrl) && !string.IsNullOrWhiteSpace(JellystatApiKey);

    /// <summary>Whether a user name is on the exclusion list.</summary>
    /// <param name="userName">Jellyfin user name.</param>
    /// <returns>True when that user never sees the tab.</returns>
    public bool IsUserExcluded(string userName)
    {
        if (string.IsNullOrWhiteSpace(ExcludedUserNames) || string.IsNullOrWhiteSpace(userName))
        {
            return false;
        }

        foreach (var entry in ExcludedUserNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(entry, userName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks the fields an administrator typed, before anything is written to disk.
    /// </summary>
    /// <remarks>
    /// Only the two settings that would fail later in a request, far from the form that caused it, are
    /// rejected here. Everything numeric is clamped by <see cref="Normalize"/> instead: a TopN of 900
    /// is a wish, not an error.
    /// </remarks>
    /// <param name="problem">What to tell the administrator, or null when the settings can be stored.</param>
    /// <returns>True when the settings are usable.</returns>
    public bool TryValidate(out string? problem)
    {
        problem = null;

        var url = (JellystatUrl ?? string.Empty).Trim();
        if (url.Length > 0)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                problem = "Jellystat URL needs to be a full address beginning with http:// or https://, "
                    + "for example https://jellystat.example.com:3000";
                return false;
            }
        }

        var zone = (TimeZoneId ?? string.Empty).Trim();
        if (zone.Length > 0 && !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            problem = $"\"{zone}\" is not a time zone this server knows. Use an IANA name such as "
                + "\"Europe/Berlin\", or leave it empty to follow the server.";
            return false;
        }

        return true;
    }

    /// <summary>Clamps the numeric settings into a usable range instead of throwing at request time.</summary>
    public void Normalize()
    {
        TopN = Math.Clamp(TopN, 1, 20);
        MinimumPlaySeconds = Math.Clamp(MinimumPlaySeconds, 0, 3600);
        RequestTimeoutSeconds = Math.Clamp(RequestTimeoutSeconds, 2, 300);
        ReportCacheMinutes = Math.Clamp(ReportCacheMinutes, 0, 10080);
        JellystatPageSize = Math.Clamp(JellystatPageSize, 10, 2000);
        MaxHistoryPages = Math.Clamp(MaxHistoryPages, 1, 400);
        PrebuildLeadDays = Math.Clamp(PrebuildLeadDays, 0, 30);
        TimestampCorrectionHours = Math.Clamp(TimestampCorrectionHours, -14, 14);
        ReleaseStartMonth = Math.Clamp(ReleaseStartMonth, 1, 12);
        ReleaseEndMonth = Math.Clamp(ReleaseEndMonth, 1, 12);
        ReleaseStartDay = Math.Clamp(ReleaseStartDay, 1, 28);
        ReleaseEndDay = Math.Clamp(ReleaseEndDay, 1, 28);
        JellystatUrl = (JellystatUrl ?? string.Empty).Trim().TrimEnd('/');
        ExcludedUserNames = ExcludedUserNames ?? string.Empty;
        TimeZoneId = (TimeZoneId ?? string.Empty).Trim();

        // A tab labelled "My Incredible 2026 Retrospective" would push the other tabs off screen.
        TabLabel = (TabLabel ?? string.Empty).Trim();
        if (TabLabel.Length > 18)
        {
            TabLabel = TabLabel[..18];
        }

        if (ReportYearOverride is < 2000 or > 2100)
        {
            ReportYearOverride = 0;
        }
    }
}
