using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.YearInReview.Jellystat;

/// <summary>Reads playback history out of a self-hosted Jellystat instance.</summary>
public interface IJellystatClient
{
    /// <summary>Whether a Jellystat URL and API key are configured.</summary>
    /// <returns>True when the client can be called at all.</returns>
    bool IsConfigured();

    /// <summary>Fetches every playback row for a user inside a period.</summary>
    /// <param name="jellyfinUserId">Jellyfin user id; Jellystat keys its activity by the same id.</param>
    /// <param name="fromUtc">Inclusive period start.</param>
    /// <param name="toUtc">Inclusive period end.</param>
    /// <param name="cancellationToken">Cancels the paged fetch.</param>
    /// <returns>All rows found, oldest first.</returns>
    Task<IReadOnlyList<JellystatActivityRow>> GetUserActivityAsync(
        string jellyfinUserId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken);

    /// <summary>Checks that the configured Jellystat instance answers and the key is accepted.</summary>
    /// <param name="cancellationToken">Cancels the probe.</param>
    /// <returns>The probe result.</returns>
    Task<JellystatProbeResult> ProbeAsync(CancellationToken cancellationToken);
}

/// <summary>Jellystat REST client, talking to the <c>/api</c> router with the server API key.</summary>
public sealed class JellystatClient : IJellystatClient, IDisposable
{
    // One user's history filter, sent as the JSON body of getUserHistory.
    private const string HistoryPath = "/api/getUserHistory";
    private const string ProbePath = "/api/getLibraries";

    // How much of an unreadable response to quote in the log. Enough to see the field that broke it.
    private const int SnippetChars = 400;

    private static readonly JsonSerializerOptions JsonOptions = TolerantJson.Options;

    private readonly ILogger<JellystatClient> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private HttpClient? _http;
    private bool _untrustedTls;

    /// <summary>Initializes a new instance of the <see cref="JellystatClient"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public JellystatClient(ILogger<JellystatClient> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool IsConfigured()
    {
        var config = ReadConfiguration();
        return config is not null
            && !string.IsNullOrWhiteSpace(config.JellystatUrl)
            && !string.IsNullOrWhiteSpace(config.JellystatApiKey);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<JellystatActivityRow>> GetUserActivityAsync(
        string jellyfinUserId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken)
    {
        var config = ReadConfiguration()
            ?? throw new InvalidOperationException("Year in Review is not loaded yet.");

        if (!IsConfigured())
        {
            throw new InvalidOperationException("Jellystat URL or API key is not configured.");
        }

        var pageSize = config.JellystatPageSize;
        var maxPages = config.MaxHistoryPages;
        var rows = new List<JellystatActivityRow>();
        var unreadable = 0;

        for (var page = 1; page <= maxPages; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var url = BuildHistoryUrl(config, page, pageSize, fromUtc, toUtc);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { userid = jellyfinUserId }, JsonOptions),
                    Encoding.UTF8,
                    "application/json")
            };

            using var response = await SendAsync(request, config, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var body = await ReadLimitedAsync(response, cancellationToken).ConfigureAwait(false);
                throw new JellystatException(response.StatusCode,
                    $"Jellystat returned {(int)response.StatusCode} for user history: {body}");
            }

            // Buffered, so that a response this build cannot read gets quoted in the log instead of
            // leaving a byte position as the only clue about someone's missing year.
            var payload = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            JellystatHistoryPage? result;
            try
            {
                result = JsonSerializer.Deserialize<JellystatHistoryPage>(payload, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new JellystatException(
                    response.StatusCode,
                    $"Jellystat returned a history page this build could not read ({ex.Message}). It began with: {Snippet(payload)}");
            }

            if (result is null || result.Results.Length == 0)
            {
                break;
            }

            // One row at a time. A single row that makes no sense is worth a warning, not a lost year.
            foreach (var element in result.Results)
            {
                JellystatActivityRow? row;
                try
                {
                    row = element.Deserialize<JellystatActivityRow>(JsonOptions);
                }
                catch (JsonException ex)
                {
                    unreadable++;
                    if (unreadable <= 5)
                    {
                        _logger.LogWarning(
                            "Ignoring a Jellystat activity row that could not be read ({Reason}): {Row}",
                            ex.Message,
                            Truncate(element.GetRawText(), 300));
                    }

                    continue;
                }

                if (row is not null)
                {
                    rows.Add(row);
                }
            }

            if (result.Pages <= 0 || page >= result.Pages)
            {
                break;
            }
        }

        if (unreadable > 0)
        {
            _logger.LogWarning(
                "Ignored {Unreadable} Jellystat row(s) for this user out of {Considered} fetched. The report was built from what could be read.",
                unreadable,
                rows.Count + unreadable);
        }

        // Jellystat sorts newest first; chronological order makes the binge and first/last-watch math obvious.
        rows.Sort(static (a, b) =>
        {
            var left = a.Timestamp(0) ?? DateTimeOffset.MinValue;
            var right = b.Timestamp(0) ?? DateTimeOffset.MinValue;
            return left.CompareTo(right);
        });

        return rows;
    }

    /// <inheritdoc />
    public async Task<JellystatProbeResult> ProbeAsync(CancellationToken cancellationToken)
    {
        var config = ReadConfiguration();
        if (config is null || string.IsNullOrWhiteSpace(config.JellystatUrl))
        {
            return new JellystatProbeResult(false, "No Jellystat URL set.", 0);
        }

        if (string.IsNullOrWhiteSpace(config.JellystatApiKey))
        {
            return new JellystatProbeResult(false, "No Jellystat API key set.", 0);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, config.JellystatUrl + ProbePath);
            using var response = await SendAsync(request, config, cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();

            return response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => new JellystatProbeResult(false, $"API key rejected (401) by {config.JellystatUrl}.", stopwatch.ElapsedMilliseconds),
                HttpStatusCode.Forbidden => new JellystatProbeResult(false, $"Access denied (403) by {config.JellystatUrl}.", stopwatch.ElapsedMilliseconds),
                >= HttpStatusCode.BadRequest => new JellystatProbeResult(false, $"HTTP {(int)response.StatusCode} from {config.JellystatUrl}.", stopwatch.ElapsedMilliseconds),
                _ => new JellystatProbeResult(true, $"Connected to {config.JellystatUrl} in {stopwatch.ElapsedMilliseconds} ms.", stopwatch.ElapsedMilliseconds)
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            stopwatch.Stop();
            _logger.LogWarning(ex, "Year in Review: Jellystat probe failed for {Url}", config.JellystatUrl);
            return new JellystatProbeResult(false, $"Cannot reach {config.JellystatUrl}: {ex.Message}", stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>Builds the paged, date-filtered history URL.</summary>
    /// <remarks>
    /// Jellystat's filter contract is <c>filters=[{"field":"ActivityDateInserted","min":...,"max":...}]</c>
    /// applied as <c>&gt;=</c> and <c>&lt;=</c> against a <c>timestamp without time zone</c> column that holds
    /// UTC wall clock, so the bounds are sent as UTC and deliberately without an offset suffix.
    /// </remarks>
    /// <summary>Quotable beginning of a response body, for a log line that has to explain itself.</summary>
    private static string Snippet(byte[] payload)
        => Truncate(
            Encoding.UTF8.GetString(payload, 0, Math.Min(payload.Length, SnippetChars * 4)),
            SnippetChars);

    private static string Truncate(string value, int maxChars)
        => value.Length <= maxChars ? value : value[..maxChars] + "...";

    private static string BuildHistoryUrl(
        PluginConfiguration config,
        int page,
        int pageSize,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        var filters = JsonSerializer.Serialize(
            new[]
            {
                new
                {
                    field = "ActivityDateInserted",
                    min = fromUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    max = toUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                }
            },
            JsonOptions);

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1}?page={2}&size={3}&sort=ActivityDateInserted&desc=false&filters={4}",
            config.JellystatUrl,
            HistoryPath,
            page,
            pageSize,
            Uri.EscapeDataString(filters));
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return body.Length > 300 ? body[..300] : body;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        request.Headers.Add("x-api-token", config.JellystatApiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.RequestTimeoutSeconds, 2, 300)));

        try
        {
            return await GetHttpClient(config).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new JellystatException(null, $"Jellystat did not answer within {config.RequestTimeoutSeconds}s.");
        }
    }

    /// <summary>
    /// Gets the shared client, rebuilt only when the untrusted-TLS setting flips.
    /// </summary>
    /// <remarks>
    /// A single long-lived <see cref="HttpClient"/> is the point: creating one per request exhausts
    /// sockets. Jellystat is usually a container on the same host, so the certificate is often
    /// self-signed and the admin has to opt out of validation.
    /// </remarks>
    private HttpClient GetHttpClient(PluginConfiguration config)
    {
        var untrusted = config.AllowUntrustedTls;

        if (_http is not null && _untrustedTls == untrusted)
        {
            return _http;
        }

        _gate.Wait();
        try
        {
            if (_http is null || _untrustedTls != untrusted)
            {
                var handler = new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                    AutomaticDecompression = DecompressionMethods.All
                };

                if (untrusted)
                {
                    handler.SslOptions = new SslClientAuthenticationOptions
                    {
                        RemoteCertificateValidationCallback = static (_, _, _, _) => true
                    };
                    _logger.LogWarning("Year in Review: TLS certificate validation for Jellystat is disabled by configuration.");
                }

                _http?.Dispose();
                _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
                _untrustedTls = untrusted;
            }

            return _http;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PluginConfiguration? ReadConfiguration()
        => Plugin.Instance?.Configuration;

    /// <inheritdoc />
    public void Dispose()
    {
        _http?.Dispose();
        _gate.Dispose();
    }
}

/// <summary>A Jellystat call that failed. Carries no secrets.</summary>
public sealed class JellystatException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="JellystatException"/> class.</summary>
    /// <param name="statusCode">HTTP status, when the failure came from a response.</param>
    /// <param name="message">Message for the log and the admin.</param>
    public JellystatException(HttpStatusCode? statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>Gets the HTTP status, if any.</summary>
    public HttpStatusCode? StatusCode { get; }
}
