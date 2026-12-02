using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Models;
using Jellyfin.Plugin.YearInReview.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YearInReview.Api;

/// <summary>
/// Endpoints behind the Year in Review tab.
///
/// Authentication is Jellyfin's, and the two rules that matter are enforced here rather than in the
/// browser: a report is only ever returned for the caller, and the administrative endpoints need an
/// administrator, not merely a request that asked nicely.
/// </summary>
[ApiController]
[Authorize]
[Route("YearInReview")]
public class YearInReviewController : ControllerBase
{
    private const string ScriptResource = "Jellyfin.Plugin.YearInReview.Client.wrapped.js";
    private const string StylesResource = "Jellyfin.Plugin.YearInReview.Client.wrapped.css";

    // Web defaults: camelCase, case-insensitive. This is the tab's contract with the JavaScript.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IReportService _reports;
    private readonly IUserAccess _access;
    private readonly Jellystat.IJellystatClient _jellystat;
    private readonly ILogger<YearInReviewController> _logger;

    /// <summary>Initializes a new instance of the <see cref="YearInReviewController"/> class.</summary>
    /// <param name="reports">Report service.</param>
    /// <param name="access">Identity and visibility rules.</param>
    /// <param name="jellystat">Jellystat client, for the connection test.</param>
    /// <param name="logger">Logger.</param>
    public YearInReviewController(
        IReportService reports,
        IUserAccess access,
        Jellystat.IJellystatClient jellystat,
        ILogger<YearInReviewController> logger)
    {
        _reports = reports;
        _access = access;
        _jellystat = jellystat;
        _logger = logger;
    }

    /// <summary>Asks what the tab should do for the current user right now.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The status.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(typeof(WrappedStatus), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
    {
        var caller = await ResolveCallerAsync(cancellationToken).ConfigureAwait(false);
        if (caller is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "Not a known Jellyfin user.");
        }

        var status = await _reports.GetStatusAsync(caller, cancellationToken).ConfigureAwait(false);
        return OkJson(status);
    }

    /// <summary>Gets the caller's report.</summary>
    /// <param name="year">Year to review. Omit for the year the release window points at.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The report.</returns>
    [HttpGet("Report")]
    [ProducesResponseType(typeof(WrappedReport), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReport([FromQuery] int? year, CancellationToken cancellationToken)
    {
        var caller = await ResolveCallerAsync(cancellationToken).ConfigureAwait(false);
        if (caller is null)
        {
            return Error(StatusCodes.Status401Unauthorized, "Not a known Jellyfin user.");
        }

        try
        {
            var report = await _reports.GetReportAsync(caller, year, cancellationToken).ConfigureAwait(false);
            return OkJson(report);
        }
        catch (WrappedRequestException ex)
        {
            // Expected: outside the window, another user's year, Jellystat not configured.
            _logger.LogInformation("Year in Review refused a report for {User}: {Reason}", caller.UserName, ex.Message);
            return Error(ex.StatusCode, ex.Message);
        }
        catch (Jellystat.JellystatException ex)
        {
            // The client already phrased this for an operator; it never contains the API key.
            _logger.LogWarning(ex, "Year in Review could not read playback history for {User}", caller.UserName);
            return Error(StatusCodes.Status502BadGateway, ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser navigated away. Nothing went wrong.
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Year in Review failed to build a report for {User}", caller.UserName);
            return Error(
                StatusCodes.Status500InternalServerError,
                "The report could not be built. The server log has the details.");
        }
    }

    /// <summary>Tests the configured Jellystat connection.</summary>
    /// <param name="cancellationToken">Cancels the probe.</param>
    /// <returns>Whether it answered.</returns>
    [HttpPost("Admin/TestConnection")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> TestConnection(CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken).ConfigureAwait(false))
        {
            return Forbidden();
        }

        if (SealedRefusal() is { } refusal)
        {
            return refusal;
        }

        var result = await _jellystat.ProbeAsync(cancellationToken).ConfigureAwait(false);
        return OkJson(new { ok = result.Success, message = result.Message, latencyMs = result.LatencyMs });
    }

    /// <summary>Rebuilds reports for every included user, now.</summary>
    /// <param name="year">Year to build. Omit for the release window's year.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>How many were built and which failed.</returns>
    [HttpPost("Admin/Rebuild")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [RequestSizeLimit(0)]
    public async Task<IActionResult> Rebuild([FromQuery] int? year, CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken).ConfigureAwait(false))
        {
            return Forbidden();
        }

        if (SealedRefusal() is { } refusal)
        {
            return refusal;
        }

        try
        {
            var result = await _reports.RebuildAllAsync(year, true, null, cancellationToken).ConfigureAwait(false);
            return OkJson(new { built = result.UsersBuilt, failures = result.Failures });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Year in Review rebuild failed");
            return Error(StatusCodes.Status500InternalServerError, ex.Message);
        }
    }

    /// <summary>Drops every cached report, so the next view rebuilds from Jellystat.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>Accepted.</returns>
    [HttpPost("Admin/ClearCache")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> ClearCache(CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken).ConfigureAwait(false))
        {
            return Forbidden();
        }

        if (SealedRefusal() is { } refusal)
        {
            return refusal;
        }

        _reports.ClearCache();
        _logger.LogInformation("Year in Review cache cleared by {User}", User.Identity?.Name);
        return OkJson(new { ok = true });
    }

    /// <summary>Reads the plugin settings, for the page in the dashboard.</summary>
    /// <returns>The current settings.</returns>
    [HttpGet("Admin/Configuration")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> GetConfiguration(CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken).ConfigureAwait(false))
        {
            return Forbidden();
        }

        if (SealedRefusal() is { } refusal)
        {
            return refusal;
        }

        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "The plugin is still starting up.");
        }

        return OkJson(plugin.Configuration);
    }

    /// <summary>Writes the plugin settings.</summary>
    /// <remarks>
    /// Takes the whole settings object, which is what the dashboard form sends back. It is worth
    /// knowing, because a body that omits a field stores that field's default. Two consequences:
    /// validation runs before anything is written, and the stored values are echoed back so the form
    /// can show what clamping did to them.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The settings as they were stored.</returns>
    [HttpPost("Admin/Configuration")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<IActionResult> SaveConfiguration(CancellationToken cancellationToken)
    {
        if (!await IsAdminAsync(cancellationToken).ConfigureAwait(false))
        {
            return Forbidden();
        }

        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, "The plugin is still starting up.");
        }

        if (SealedRefusal() is { } refusal)
        {
            return refusal;
        }

        PluginConfiguration? incoming;
        try
        {
            incoming = await JsonSerializer
                .DeserializeAsync<PluginConfiguration>(Request.Body, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "The settings did not arrive as JSON: " + ex.Message);
        }

        if (incoming is null)
        {
            return Error(StatusCodes.Status400BadRequest, "Expected the settings as a JSON body.");
        }

        if (!incoming.TryValidate(out var problem))
        {
            return Error(StatusCodes.Status400BadRequest, problem!);
        }

        incoming.Normalize();
        plugin.UpdateConfiguration(incoming);

        // Most of these settings change what a report says, so keeping stale JSON around would mean an
        // edit appears to do nothing until the cache expires on its own.
        _reports.ClearCache();

        // Never log the API key; the URL is enough to diagnose a misconfigured host.
        _logger.LogInformation(
            "Year in Review settings saved by {User}. Jellystat: {Url}, enabled: {Enabled}, release window: {Start}-{End}",
            User.Identity?.Name,
            string.IsNullOrEmpty(incoming.JellystatUrl) ? "(not set)" : incoming.JellystatUrl,
            incoming.Enabled,
            incoming.ReleaseStartMonth + "/" + incoming.ReleaseStartDay,
            incoming.ReleaseEndMonth + "/" + incoming.ReleaseEndDay);

        return OkJson(incoming);
    }

    /// <summary>Serves the tab's JavaScript.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The script.</returns>
    [HttpGet("Client/Script")]
    [AllowAnonymous]
    public IActionResult GetScript(CancellationToken cancellationToken) => ServeClientAsset(ScriptResource, "text/javascript; charset=utf-8", cancellationToken);

    /// <summary>Serves the tab's stylesheet.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The stylesheet.</returns>
    [HttpGet("Client/Styles")]
    [AllowAnonymous]
    public IActionResult GetStyles(CancellationToken cancellationToken) => ServeClientAsset(StylesResource, "text/css; charset=utf-8", cancellationToken);

    private IActionResult ServeClientAsset(string resourceName, string contentType, CancellationToken cancellationToken)
    {
        var assembly = typeof(Plugin).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            _logger.LogError("Embedded client asset {Resource} is missing from the plugin assembly", resourceName);
            return Error(StatusCodes.Status500InternalServerError, "The plugin package is incomplete.");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();

        // ETag from the content, so a redeploy invalidates without a version query string and a
        // browser that already has it gets a 304 instead of 30 KB of JavaScript.
        var etag = "\"" + Convert.ToHexString(SHA1.HashData(bytes).AsSpan(0, 10)) + "\"";
        if (string.Equals(Request.Headers.IfNoneMatch, etag, StringComparison.Ordinal))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "public, max-age=300, must-revalidate";
        cancellationToken.ThrowIfCancellationRequested();
        return Content(Encoding.UTF8.GetString(bytes), contentType);
    }

    private async Task<RequestUser?> ResolveCallerAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _access.ResolveAsync(User, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Year in Review could not resolve the caller {Name}", User.Identity?.Name);
            return null;
        }
    }

    private async Task<bool> IsAdminAsync(CancellationToken cancellationToken)
    {
        var caller = await ResolveCallerAsync(cancellationToken).ConfigureAwait(false);
        if (caller?.IsAdministrator != true)
        {
            _logger.LogWarning(
                "Year in Review admin endpoint called by {User}, who is not an administrator",
                User.Identity?.Name ?? "(anonymous)");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Serializes a response body with the tab's own options, rather than whatever JSON settings the
    /// host happens to have configured for its own controllers.
    /// </summary>
    /// <param name="value">Value to serialize.</param>
    /// <returns>A result.</returns>
    private JsonResult OkJson(object value)
        => new(value, JsonOptions) { StatusCode = StatusCodes.Status200OK };

    private IActionResult Forbidden()
        => Error(StatusCodes.Status403Forbidden, "Only administrators can do this.");

    /// <summary>
    /// Refuses the administrative endpoints while the closed release window has taken the dashboard away.
    /// </summary>
    /// <remarks>
    /// Without this the sealing would be decorative: the menu entry is gone, but every endpoint behind it
    /// still answers, so a scripted call could rebuild reports or rewrite settings for a plugin that
    /// claims not to be available. The page and its endpoints have to agree, which is why
    /// <c>KeepAdminDashboardLink</c> opens both rather than only the HTML.
    /// </remarks>
    /// <returns>A refusal when sealed, otherwise null.</returns>
    private IActionResult? SealedRefusal()
    {
        var config = Plugin.Settings;
        var window = ReleaseCalendar.Evaluate(config, DateTimeOffset.Now, ReleaseCalendar.ResolveTimeZone(config));
        return DashboardAccess.EndpointsOpen(config, window.IsOpen)
            ? null
            : Error(StatusCodes.Status403Forbidden, DashboardAccess.SealedMessage(window));
    }

    private ObjectResult Error(int statusCode, string message)
        => StatusCode(statusCode, new { message });
}
