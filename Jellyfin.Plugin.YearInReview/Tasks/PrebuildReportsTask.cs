using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YearInReview.Tasks;

/// <summary>
/// Builds reports ahead of time, so the first user to open the tab on release day is not waiting on
/// a full year of history.
/// </summary>
/// <remarks>
/// The triggers are deliberately boring: a nightly run while the pre-build window is open, plus one
/// run shortly after the window opens. Building is per-user and cheap once cached, so the schedule
/// only has to be right about <em>when there is something new to build</em> - see
/// <see cref="ReleaseCalendar.ShouldPrebuild"/>.
/// </remarks>
public sealed class PrebuildReportsTask : IScheduledTask
{
    private readonly IReportService _reports;
    private readonly ILogger<PrebuildReportsTask> _logger;

    /// <summary>Initializes a new instance of the <see cref="PrebuildReportsTask"/> class.</summary>
    /// <param name="reports">Report service.</param>
    /// <param name="logger">Logger.</param>
    public PrebuildReportsTask(IReportService reports, ILogger<PrebuildReportsTask> logger)
    {
        _reports = reports;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Build Year in Review reports";

    /// <inheritdoc />
    public string Key => "YearInReviewPrebuildReports";

    /// <inheritdoc />
    public string Description =>
        "Generates the annual playback reports from Jellystat history shortly before and during the release window, "
        + "so the tab opens instantly for everyone. Outside that window it does nothing; use the plugin page's "
        + "Rebuild button to force a build.";

    /// <inheritdoc />
    public string Category => "Year in Review";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.Enabled)
        {
            _logger.LogInformation("Year in Review pre-build skipped: the plugin is disabled");
            return;
        }

        var timeZone = ReleaseCalendar.ResolveTimeZone(config);
        var now = DateTimeOffset.Now;

        // Outside the pre-build window this is a no-op, which is what makes an hourly trigger harmless
        // for the rest of the year. A task instance cannot tell a scheduler run from a dashboard
        // "Run Now", so the deliberate escape hatch from the calendar is the plugin page's Rebuild
        // button, which calls the service directly.
        if (!ReleaseCalendar.ShouldPrebuild(config, now, timeZone))
        {
            _logger.LogInformation("Year in Review pre-build skipped: outside the pre-build window");
            progress.Report(100);
            return;
        }

        var window = ReleaseCalendar.Evaluate(config, now, timeZone);
        _logger.LogInformation("Year in Review pre-build starting for {Year}", window.ReportYear);

        // Not forced: a user whose report is still within its cache window is left alone, so a
        // server restart in the middle of the window does not re-read everyone's year.
        var result = await _reports.RebuildAllAsync(window.ReportYear, false, progress, cancellationToken)
            .ConfigureAwait(false);

        if (result.Failures.Count > 0)
        {
            _logger.LogWarning(
                "Year in Review pre-build finished with {Built} report(s) and {Failed} failure(s): {Details}",
                result.UsersBuilt,
                result.Failures.Count,
                string.Join("; ", result.Failures.Take(5)));
        }
        else
        {
            _logger.LogInformation("Year in Review pre-build finished with {Built} report(s)", result.UsersBuilt);
        }

        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // Hourly. An interval rather than one nightly run means the report keeps up with the last
        // hours of the year as they land, and with the task's own window check the trigger costs
        // nothing for the rest of the year.
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(1).Ticks
            }
        ];
    }
}
