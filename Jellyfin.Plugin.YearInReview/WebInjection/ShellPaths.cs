using System;

namespace Jellyfin.Plugin.YearInReview.WebInjection;

/// <summary>
/// Decides which request paths are the web client's own document, and therefore worth a look for the
/// injection marker.
/// </summary>
/// <remarks>
/// <para>
/// Kept apart from the middleware so it can be answered with a table instead of a running server -
/// which is the only reason anyone found out it was wrong.
/// </para>
/// <para>
/// The obvious list, "/", "/index.html" and "/web/index.html", misses the one that matters. Jellyfin
/// serves the single-page app from <c>/web/</c>, and the fragment in an address like
/// <c>/web/#/home</c> never reaches the server, so the document a browser actually requests is
/// "/web/". Nobody types "/web/index.html"; it is what the server rewrites internally. A plugin that
/// matches only that spelling injects perfectly when a test asks for that exact URL and stays invisible
/// to every human being who opens the site - which is what happened here: the tab was never added for
/// anybody, on any server, while a check that requested the unused URL kept passing.
/// </para>
/// <para>
/// Jellyfin answers both spellings with the same file, so both are claimed. <c>HttpRequest.Path</c>
/// has the path base stripped, so a server mounted under "/jellyfin" arrives as these same paths and
/// needs no special case. Comparison is case insensitive because the static file handler it sits in
/// front is one too on Windows.
/// </para>
/// </remarks>
public static class ShellPaths
{
    /// <summary>Paths Jellyfin hands out as the page that boots the web client.</summary>
    private static readonly string[] Documents =
    {
        "/",
        "/index.html",
        "/web",
        "/web/",
        "/web/index.html",
    };

    /// <summary>
    /// Checks whether a request path is the web client's document.
    /// </summary>
    /// <param name="path">Request path without query string or path base. May be null.</param>
    /// <returns>True when the response could be the page to rewrite.</returns>
    public static bool IsShell(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        for (var i = 0; i < Documents.Length; i++)
        {
            if (string.Equals(path, Documents[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
