using System;
using System.Globalization;
using System.Threading;
using Jellyfin.Plugin.YearInReview.Configuration;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>
/// Which of Jellyfin's two calls into <c>Plugin.GetPages()</c> is being answered.
/// </summary>
public enum DashboardCall
{
    /// <summary>The dashboard asking what to list, from <c>GET /web/ConfigurationPages</c>.</summary>
    MenuListing = 0,

    /// <summary>The page's own HTML, from <c>GET /web/ConfigurationPage?name=...</c>.</summary>
    PageFetch
}

/// <summary>
/// Decides whether the plugin's settings page exists at this moment.
/// </summary>
/// <remarks>
/// Jellyfin builds the dashboard menu from <c>GET /web/ConfigurationPages</c>, which calls
/// <c>IHasWebPages.GetPages()</c> on every request - nothing is cached at startup - and serves the page
/// itself from <c>GET /web/ConfigurationPage?name=</c> through the same method. Returning no pages is
/// therefore a real gate: the entry leaves the menu and the address starts answering 404, with no
/// restart and nothing for the browser to cooperate with.
///
/// Three things keep that from becoming a way to lock yourself out of your own server:
///
/// A plugin with no Jellystat configured stays visible. Sealing a plugin that has never been
/// configured would hide the only page that can configure it, and installing the plugin would look
/// like it did nothing.
///
/// Development mode (<see cref="PluginConfiguration.AdminOnly"/>) keeps the page. The point of that
/// mode is to keep working on the report off-season, which is exactly when the window is shut.
///
/// <see cref="PluginConfiguration.KeepAdminDashboardLink"/> hides the entry but keeps the address
/// working, for an administrator who bookmarked it and wants the menu empty. It is the middle setting,
/// and the one to turn on before a window closes if you would rather not be editing XML in January.
/// </remarks>
public static class DashboardAccess
{
    /// <summary>Whether the release window has sealed the dashboard away.</summary>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="windowIsOpen">Whether the release window contains now.</param>
    /// <returns>True when the menu entry should be gone.</returns>
    public static bool IsSealed(PluginConfiguration config, bool windowIsOpen)
        => config.HideDashboardPageOutsideWindow
            && !windowIsOpen
            && !config.AdminOnly
            && config.IsJellystatConfigured();

    /// <summary>Whether <c>GetPages()</c> should name the page for this call.</summary>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="windowIsOpen">Whether the release window contains now.</param>
    /// <param name="call">Which Jellyfin endpoint is asking.</param>
    /// <returns>True when the page should be handed over.</returns>
    public static bool PageVisible(PluginConfiguration config, bool windowIsOpen, DashboardCall call)
        => !IsSealed(config, windowIsOpen)
            || (config.KeepAdminDashboardLink && call == DashboardCall.PageFetch);

    /// <summary>
    /// Whether the plugin's own administrative endpoints should answer.
    /// </summary>
    /// <remarks>
    /// The page and the endpoints have to agree. A page fetched by direct link is useless if every call
    /// it makes is refused, so the link setting opens both; with it off, sealed means sealed and the
    /// only way back in is the settings file.
    /// </remarks>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="windowIsOpen">Whether the release window contains now.</param>
    /// <returns>True when an administrator may still use the settings and rebuild endpoints.</returns>
    public static bool EndpointsOpen(PluginConfiguration config, bool windowIsOpen)
        => !IsSealed(config, windowIsOpen) || config.KeepAdminDashboardLink;

    /// <summary>The sentence to show an administrator who is kept out.</summary>
    /// <remarks>
    /// Two details in this sentence were learned the hard way, from a server that had to be unlocked.
    /// The file is named after the assembly, not the plugin, and sits under <c>plugins/configurations</c>
    /// rather than beside the plugin's own folder. And the edit has to be made with the server stopped,
    /// changing the element that is already there: the settings object is written back in full whenever
    /// anything in it is saved, so an appended second element loses to the first, and the reader keeps
    /// the first. A sentence naming the wrong file or the wrong procedure is worse than no sentence, so
    /// the smoke test performs this recovery rather than trusting the wording.
    /// </remarks>
    /// <param name="window">The evaluated release window.</param>
    /// <returns>A message naming the way back in.</returns>
    public static string SealedMessage(ReleaseWindow window)
        => "Year in Review is closed and its settings page is hidden with it. It opens "
            + window.OpensLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            + ". To change that now: stop Jellyfin, set KeepAdminDashboardLink to true (or move"
            + " ReleaseStartMonth) in <jellyfin data>/plugins/configurations/Jellyfin.Plugin.YearInReview.xml,"
            + " editing the element already in that file, then start Jellyfin again.";
}

/// <summary>
/// Remembers which dashboard call the current request is, so <c>Plugin.GetPages()</c> can tell the two
/// apart.
/// </summary>
/// <remarks>
/// <c>GetPages()</c> is handed nothing: no request, no caller. The injection middleware already sits in
/// front of every request, so it marks this on the way past, and the mark travels with the request down
/// the pipeline in an <see cref="AsyncLocal{T}"/> rather than in a field two requests could race on.
///
/// The default is <see cref="DashboardCall.MenuListing"/>, the conservative answer: if the mark was
/// never set, or something unusual asked, a sealed page stays sealed instead of leaking through a
/// code path nobody tested.
/// </remarks>
public static class DashboardCallScope
{
    private static readonly AsyncLocal<DashboardCall> Current = new();

    /// <summary>The call the current request is making, or <see cref="DashboardCall.MenuListing"/>.</summary>
    public static DashboardCall Now => Current.Value;

    /// <summary>Records the call for the request being handled.</summary>
    /// <param name="path">Requested path, without the query.</param>
    public static void Mark(string? path)
        => Current.Value = IsPageFetchPath(path) ? DashboardCall.PageFetch : DashboardCall.MenuListing;

    /// <summary>Whether a path is the dashboard asking for one page's HTML.</summary>
    /// <param name="path">Requested path, without the query.</param>
    /// <returns>True for <c>/web/ConfigurationPage</c>, false for its plural and everything else.</returns>
    public static bool IsPageFetchPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        const string pagePath = "/web/configurationpage";
        var trimmed = path.TrimEnd('/');

        // The plural ends in 's', so it cannot match this and does not need to be tested for first.
        return trimmed.EndsWith(pagePath, StringComparison.OrdinalIgnoreCase);
    }
}
