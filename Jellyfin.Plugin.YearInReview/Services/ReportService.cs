using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Jellystat;
using Jellyfin.Plugin.YearInReview.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>Result of an explicit rebuild.</summary>
/// <param name="UsersBuilt">Reports written.</param>
/// <param name="Failures">Users whose report failed, with the reason.</param>
public readonly record struct RebuildResult(int UsersBuilt, IReadOnlyList<string> Failures);

/// <summary>Builds and serves reports.</summary>
public interface IReportService
{
    /// <summary>Gets what the browser should show right now.</summary>
    /// <param name="user">The caller.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The status.</returns>
    Task<WrappedStatus> GetStatusAsync(RequestUser user, CancellationToken cancellationToken);

    /// <summary>Gets one user's report, building it when the cache is cold.</summary>
    /// <param name="user">The caller.</param>
    /// <param name="requestedYear">Year asked for, or null for the year the release window points at.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The report.</returns>
    /// <exception cref="ForbiddenException">The caller may not see that year.</exception>
    /// <exception cref="ReportUnavailableException">Jellystat could not be reached.</exception>
    Task<WrappedReport> GetReportAsync(RequestUser user, int? requestedYear, CancellationToken cancellationToken);

    /// <summary>Rebuilds reports for every user not on the exclusion list.</summary>
    /// <param name="year">Year to build, or null for the year the release window points at.</param>
    /// <param name="force">Whether to rebuild users whose cached report is still fresh.</param>
    /// <param name="progress">Progress reporter for the scheduled task.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>How many were built, and which failed.</returns>
    Task<RebuildResult> RebuildAllAsync(int? year, bool force, IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>Drops every cached report, so the next request rebuilds from Jellystat.</summary>
    void ClearCache();
}

/// <summary>
/// Orchestrates one report: pull rows from Jellystat, resolve the ids against the library, aggregate,
/// cache, rank. Two rules shape it.
///
/// First, the slow path is never in the way of a page load: the scheduled task and the admin page do
/// the building, and a request that finds a cold cache builds once and then serves from disk.
///
/// Second, a per-user build is serialized on a semaphore. The tab issues one request per load, but a
/// impatient refresh while a build is running would otherwise start a second identical pull.
/// </summary>
public sealed class ReportService : IReportService
{
    private readonly IJellystatClient _jellystat;
    private readonly IItemResolver _resolver;
    private readonly IReportStore _store;
    private readonly IUserManagerBridge _users;
    private readonly IUserAccess _access;
    private readonly ILogger<ReportService> _logger;

    // Keyed by "user:year"; disposed entries are left in place rather than raced over.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _buildGates = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="ReportService"/> class.</summary>
    /// <param name="jellystat">Jellystat client.</param>
    /// <param name="resolver">Library resolver.</param>
    /// <param name="store">Report cache.</param>
    /// <param name="users">User lookup.</param>
    /// <param name="access">Visibility rules.</param>
    /// <param name="logger">Logger.</param>
    public ReportService(
        IJellystatClient jellystat,
        IItemResolver resolver,
        IReportStore store,
        IUserManagerBridge users,
        IUserAccess access,
        ILogger<ReportService> logger)
    {
        _jellystat = jellystat;
        _resolver = resolver;
        _store = store;
        _users = users;
        _access = access;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<WrappedStatus> GetStatusAsync(RequestUser user, CancellationToken cancellationToken)
    {
        var config = Plugin.Settings;
        var timeZone = ReleaseCalendar.ResolveTimeZone(config);
        var window = ReleaseCalendar.Evaluate(config, DateTimeOffset.Now, timeZone);

        var visible = _access.IsVisible(user, config, window, out var reason);

        var years = new List<int>();
        if (visible && (config.AllowBrowsingPreviousYears || user.IsAdministrator))
        {
            years = _store.ListYears(user.Id).ToList();
            if (!years.Contains(window.ReportYear))
            {
                years.Insert(0, window.ReportYear);
            }
        }
        else if (visible)
        {
            years.Add(window.ReportYear);
        }

        return Task.FromResult(new WrappedStatus
        {
            Enabled = config.Enabled,
            Visible = visible,
            Unlocked = window.IsOpen,
            Year = window.ReportYear,
            Years = years,
            // A blank setting means the default, not an empty tab: the client would have to invent a
            // word of its own, and then the settings page and the header would disagree about which.
            TabLabel = string.IsNullOrWhiteSpace(config.TabLabel) ? WrappedStatus.DefaultTabLabel : config.TabLabel,
            OpensUtc = ToUtc(window.OpensLocal),
            ClosesUtc = window.ClosesLocal is { } closes ? ToUtc(closes) : null,
            IsAdmin = user.IsAdministrator,
            Reason = reason
        });
    }

    /// <inheritdoc />
    public async Task<WrappedReport> GetReportAsync(RequestUser user, int? requestedYear, CancellationToken cancellationToken)
    {
        var config = Plugin.Settings;
        if (!config.Enabled)
        {
            throw new ForbiddenException("Year in Review is disabled.");
        }

        if (!config.IsJellystatConfigured())
        {
            throw new ReportUnavailableException("Jellystat is not configured, so there is no playback history to read.");
        }

        // The tab hides itself for excluded users already. Refusing here as well keeps the exclusion
        // list a rule rather than a suggestion that only holds until someone forms the request by hand.
        if (config.IsUserExcluded(user.UserName))
        {
            throw new ForbiddenException("This account is excluded from Year in Review.");
        }

        var timeZone = ReleaseCalendar.ResolveTimeZone(config);
        var window = ReleaseCalendar.Evaluate(config, DateTimeOffset.Now, timeZone);
        var year = requestedYear ?? window.ReportYear;

        // The window's own year is always available; older ones are a deliberate opt-in, because
        // browsing history years back is a different feature from a once-a-year retrospective.
        if (requestedYear.HasValue && requestedYear.Value != window.ReportYear
            && !config.AllowBrowsingPreviousYears && !user.IsAdministrator)
        {
            throw new ForbiddenException("Only the current review year is available.");
        }

        var maxAge = config.ReportCacheMinutes > 0 ? TimeSpan.FromMinutes(config.ReportCacheMinutes) : (TimeSpan?)null;
        var cached = _store.Load(year, user.Id, maxAge);
        if (cached is not null)
        {
            AttachRank(cached);
            return cached;
        }

        var gate = _buildGates.GetOrAdd($"{user.Id:N}:{year}", static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another request may have finished the build while this one queued.
            cached = _store.Load(year, user.Id, maxAge);
            if (cached is not null)
            {
                AttachRank(cached);
                return cached;
            }

            var report = await BuildAsync(user.Id, user.UserName, year, config, timeZone, cancellationToken)
                .ConfigureAwait(false);

            _store.Save(report);
            AttachRank(report);
            return report;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<RebuildResult> RebuildAllAsync(
        int? year,
        bool force,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var config = Plugin.Settings;
        if (!config.IsJellystatConfigured())
        {
            return new RebuildResult(0, ["Jellystat is not configured."]);
        }

        var timeZone = ReleaseCalendar.ResolveTimeZone(config);
        var targetYear = year ?? ReleaseCalendar.Evaluate(config, DateTimeOffset.Now, timeZone).ReportYear;

        var accounts = await _users.ListAllAsync(cancellationToken).ConfigureAwait(false);
        var candidates = accounts
            .Where(account => !account.IsAdministrator || config.IncludeAdministrators)
            .Where(account => !config.IsUserExcluded(account.UserName))
            .ToList();

        var built = 0;
        var skipped = 0;
        var failures = new List<string>();

        // A scheduled run leaves fresh reports alone; an explicit rebuild re-reads everyone.
        var maxAge = force || config.ReportCacheMinutes <= 0
            ? (TimeSpan?)null
            : TimeSpan.FromMinutes(config.ReportCacheMinutes);

        for (var i = 0; i < candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var account = candidates[i];

            if (maxAge is not null && _store.Load(targetYear, account.Id, maxAge) is not null)
            {
                skipped++;
                progress?.Report((i + 1) * 100d / candidates.Count);
                continue;
            }

            try
            {
                // The per-user gate still applies: a request already building this report is awaited
                // rather than duplicated.
                var gate = _buildGates.GetOrAdd($"{account.Id:N}:{targetYear}", static _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var report = await BuildAsync(account.Id, account.UserName, targetYear, config, timeZone, cancellationToken)
                        .ConfigureAwait(false);
                    _store.Save(report);
                    built++;
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One user with a broken history row must not abort the run for everyone else.
                failures.Add(account.UserName + ": " + ex.Message);
                _logger.LogWarning(ex, "Year in Review could not build the {Year} report for {User}", targetYear, account.UserName);
            }

            progress?.Report((i + 1) * 100d / candidates.Count);
        }

        _logger.LogInformation(
            "Year in Review {Year}: {Built} report(s) built, {Skipped} already fresh, {Failed} failed",
            targetYear,
            built,
            skipped,
            failures.Count);

        return new RebuildResult(built, failures);
    }

    /// <summary>Clears every cached report.</summary>
    public void ClearCache() => _store.Clear();

    private async Task<WrappedReport> BuildAsync(
        Guid userId,
        string userName,
        int year,
        PluginConfiguration config,
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken)
    {
        var (periodStart, periodEnd) = ReleaseCalendar.PeriodForYear(year, DateTimeOffset.Now, config.ShowLiveProgressBeforeWindowEnd);

        _logger.LogInformation(
            "Building Year in Review {Year} for {User} from {Start:yyyy-MM-dd} to {End:yyyy-MM-dd}",
            year,
            userName,
            periodStart,
            periodEnd);

        var rows = await _jellystat.GetUserActivityAsync(
            userId.ToString("N", CultureInfo.InvariantCulture),
            periodStart.ToUniversalTime(),
            periodEnd.ToUniversalTime(),
            cancellationToken).ConfigureAwait(false);

        // Jellystat's filter is doing the period clipping, but its date column is a plain timestamp
        // and its format contract is a string. Clipping again here costs microseconds and means a
        // server-side change shows up as a shorter report rather than a wrong one.
        var inPeriod = rows
            .Where(row => IsInPeriod(row, config.TimestampCorrectionHours, periodStart, periodEnd))
            .ToList();

        var itemIds = inPeriod
            .Select(row => row.ItemId())
            .Where(id => id.HasValue)
            .Select(static id => id!.Value)
            .Distinct()
            .ToList();

        var resolved = await _resolver.ResolveAsync(itemIds, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<JellystatActivityRow>? previousRows = null;
        if (config.CompareWithPreviousYear)
        {
            var (previousStart, previousEnd) = ReleaseCalendar.PeriodForYear(year - 1, DateTimeOffset.Now, false);
            try
            {
                var fetched = await _jellystat.GetUserActivityAsync(
                    userId.ToString("N", CultureInfo.InvariantCulture),
                    previousStart.ToUniversalTime(),
                    previousEnd.ToUniversalTime(),
                    cancellationToken).ConfigureAwait(false);

                previousRows = fetched
                    .Where(row => IsInPeriod(row, config.TimestampCorrectionHours, previousStart, previousEnd))
                    .ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The comparison is decoration. A missing prior year must not hide this year's report.
                _logger.LogWarning(ex, "Could not read {Year} history for the comparison", year - 1);
            }
        }

        var report = ReportAggregator.Build(new WrappedBuildContext
        {
            Config = config,
            // The window is only used for the year and the period, which the caller already decided.
            Window = new ReleaseWindow(year, true, DateTimeOffset.Now, DateTimeOffset.Now, null, periodStart, periodEnd),
            UserId = userId.ToString("N", CultureInfo.InvariantCulture),
            UserName = userName,
            Rows = inPeriod,
            Items = resolved,
            TimeZone = timeZone,
            PreviousYearRows = previousRows
        });

        return report;
    }

    private static bool IsInPeriod(JellystatActivityRow row, int correctionHours, DateTimeOffset start, DateTimeOffset end)
    {
        var instant = row.Timestamp(correctionHours);
        if (instant is null)
        {
            // Keep unparseable rows: the aggregator counts them as a note instead of silently dropping hours.
            return true;
        }

        var utc = instant.Value.ToUniversalTime();
        return utc >= start.ToUniversalTime() && utc <= end.ToUniversalTime();
    }

    private void AttachRank(WrappedReport report)
    {
        if (!Guid.TryParse(report.UserId, out var userId))
        {
            return;
        }

        var totals = _store.ListTotalsForYear(report.Year);
        if (totals.Count == 0)
        {
            return;
        }

        var ahead = totals.Count(entry => entry.TotalSeconds > report.Totals.TotalSeconds);
        report.Rank = ahead + 1;
        report.RankedUserCount = totals.Count;
    }

    // The calendar already resolved the wall-clock dates against the configured zone and carried the
    // offset on the value, so this is a plain offset conversion.
    private static DateTimeOffset ToUtc(DateTimeOffset local)
        => local.ToUniversalTime();
}
