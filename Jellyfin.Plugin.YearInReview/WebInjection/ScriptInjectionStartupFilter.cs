using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Jellyfin.Plugin.YearInReview.WebInjection;

/// <summary>
/// Puts the tab's script and stylesheet tags into <c>index.html</c>.
/// </summary>
/// <remarks>
/// A Jellyfin plugin cannot add a page to the prebuilt web client, so the client has to be told to
/// load plugin-owned code. The only hook that runs before the single-page app boots is the HTML
/// document itself, which the server hands out as a static file: this middleware sits in front of
/// it and rewrites one marker.
///
/// Two details make this safe to leave switched on. It only claims <c>index.html</c> and nothing
/// else, so no other response is ever buffered; and if the marker is missing, changed upstream, or
/// the page is not HTML, it passes the response through untouched. A plugin that cannot inject is
/// invisible, not a broken dashboard.
/// </remarks>
public sealed class ScriptInjectionStartupFilter : IStartupFilter
{
    private readonly ILogger<ScriptInjectionMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="ScriptInjectionStartupFilter"/> class.</summary>
    /// <param name="logger">Logger for the middleware it installs.</param>
    public ScriptInjectionStartupFilter(ILogger<ScriptInjectionMiddleware> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.UseMiddleware<ScriptInjectionMiddleware>();
            next(app);
        };
    }

    /// <summary>The rewriting middleware.</summary>
    public sealed class ScriptInjectionMiddleware
    {
        private const string HeadCloseMarker = "</head>";

        /// <summary>
        /// Builds the tags for one request, anchored on that request's path base.
        /// </summary>
        /// <remarks>
        /// Absolute paths, not relative ones, and this is the part that decides whether the tab works at
        /// all behind a proxy. The document is served from /web/index.html while this plugin's routes sit
        /// at the root of whatever path base the server is mounted under, so a URL resolved against the
        /// document would go looking for the script inside /web and get the SPA's 404 page instead.
        /// Prefixing the request's own path base covers a plain server and one behind "/jellyfin" without
        /// the plugin having to be told about either. Assets are served by this plugin rather than
        /// StaticFiles, so no cache-busting query is needed: the browser revalidates the HTML that
        /// references them, and those carry an ETag.
        /// </remarks>
        /// <param name="pathBase">Path base of the current request.</param>
        /// <returns>Markup to insert.</returns>
        private static string BuildTags(PathString pathBase)
        {
            var prefix = WebUtility.HtmlEncode(pathBase.HasValue ? pathBase.Value! : string.Empty);
            return string.Concat(
                "<link rel=\"stylesheet\" href=\"", prefix, "/YearInReview/Client/Styles\" />",
                "<script src=\"", prefix, "/YearInReview/Client/Script\" defer></script>");
        }

        private readonly RequestDelegate _next;
        private readonly ILogger<ScriptInjectionMiddleware> _logger;

        /// <summary>Initializes a new instance of the <see cref="ScriptInjectionMiddleware"/> class.</summary>
        /// <param name="next">Next middleware.</param>
        /// <param name="logger">Logger.</param>
        public ScriptInjectionMiddleware(RequestDelegate next, ILogger<ScriptInjectionMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        /// <summary>Handles a request.</summary>
        /// <param name="context">Request context.</param>
        /// <returns>Awaitable task.</returns>
        public async Task InvokeAsync(HttpContext context)
        {
            // Labels the request for Plugin.GetPages(), which is handed no request of its own: the
            // dashboard asking what to list and the dashboard fetching one page's HTML are different
            // questions, and a seasonal settings page has to tell them apart. Not a separate middleware -
            // this one already sees every request before anything answers it.
            DashboardCallScope.Mark(context.Request.Path.Value);

            if (!ShouldInspect(context.Request) || Plugin.Instance?.Configuration is not { Enabled: true })
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            var originalBody = context.Response.Body;

            // In-memory only, and only for one small document per request.
            await using var buffer = new MemoryStream();
            context.Response.Body = buffer;

            try
            {
                await _next(context).ConfigureAwait(false);
            }
            finally
            {
                context.Response.Body = originalBody;
            }

            // HEAD gets the untouched document; only real page loads are rewritten.
            if (HttpMethods.IsHead(context.Request.Method)
                || !await CanRewriteAsync(context.Response, buffer).ConfigureAwait(false))
            {
                buffer.Position = 0;
                await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
                return;
            }

            var html = await ReadAsync(buffer, context.Response.Headers.ContentEncoding.ToString()).ConfigureAwait(false);
            var injected = Inject(html, BuildTags(context.Request.PathBase));
            if (injected is null)
            {
                buffer.Position = 0;
                await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
                return;
            }

            var bytes = Encoding.UTF8.GetBytes(injected);

            // The body changed length and is no longer compressed, so both headers are reset before
            // anything reaches the wire. Compression middleware ran inside this one, and re-compressing
            // by hand would only duplicate its work while risking a mismatched header.
            context.Response.Headers.Remove("Content-Encoding");
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength = bytes.Length;
            await originalBody.WriteAsync(bytes).ConfigureAwait(false);
        }

        private static bool ShouldInspect(HttpRequest request)
        {
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
            {
                return false;
            }

            var path = request.Path.Value;
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            // The client routes by hash, so every screen of the web UI is one of these documents plus a
            // fragment. Extensionless paths belong to the API ("/System/Info", "/Items") and must not be
            // buffered or rewritten, however they were requested.
            return path.Equals("/", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/index.html", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/web/index.html", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<bool> CanRewriteAsync(HttpResponse response, MemoryStream buffer)
        {
            if (response.StatusCode != StatusCodes.Status200OK || buffer.Length == 0)
            {
                return false;
            }

            var contentType = response.ContentType;
            if (contentType is null || !contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Only encodings this middleware can undo. Anything else goes back byte for byte.
            var encoding = response.Headers.ContentEncoding.ToString();
            if (!string.IsNullOrEmpty(encoding)
                && !encoding.Contains("identity", StringComparison.OrdinalIgnoreCase)
                && !encoding.Contains("gzip", StringComparison.OrdinalIgnoreCase)
                && !encoding.Contains("br", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            await Task.CompletedTask.ConfigureAwait(false);

            // No document anyone serves as a page should be near this.
            return buffer.Length <= 2 * 1024 * 1024;
        }

        private static async Task<string> ReadAsync(MemoryStream buffer, string? contentEncoding)
        {
            buffer.Position = 0;

            Stream source = buffer;
            if (contentEncoding is not null && contentEncoding.Contains("gzip", StringComparison.OrdinalIgnoreCase))
            {
                source = new GZipStream(buffer, CompressionMode.Decompress);
            }
            else if (contentEncoding is not null && contentEncoding.Contains("br", StringComparison.OrdinalIgnoreCase))
            {
                source = new BrotliStream(buffer, CompressionMode.Decompress);
            }

            using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }

        private static string? Inject(string html, string tags)
        {
            var index = html.IndexOf(HeadCloseMarker, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                // Upstream changed the document, or this is not the page we think it is. Leave it alone.
                return null;
            }

            if (html.Contains("YearInReview/Client/Script", StringComparison.OrdinalIgnoreCase))
            {
                // Already injected, e.g. a cached response. Do not stack duplicate tags.
                return null;
            }

            var builder = new StringBuilder(html.Length + 160);
            builder.Append(html, 0, index);
            builder.Append("\n    <!-- Jellyfin Year in Review -->\n    ")
                .Append(tags)
                .Append('\n');
            builder.Append(html, index, html.Length - index);
            return builder.ToString();
        }
    }
}
