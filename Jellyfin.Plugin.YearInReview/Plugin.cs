using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.YearInReview.Configuration;
using Jellyfin.Plugin.YearInReview.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.YearInReview;

/// <summary>
/// Year in Review: a Spotify-Wrapped-style, per-user playback report driven by Jellystat.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="paths">Jellyfin application paths.</param>
    /// <param name="serializer">Jellyfin configuration serializer.</param>
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer)
        : base(paths, serializer)
    {
        Instance = this;
        Paths = paths;
    }

    /// <summary>Gets the live plugin instance, or null before the plugin is constructed.</summary>
    public static Plugin? Instance { get; private set; }

    /// <summary>Gets application paths, for plugin-local data files.</summary>
    public IApplicationPaths Paths { get; }

    /// <summary>
    /// Gets the live configuration.
    /// </summary>
    /// <remarks>
    /// Throws rather than passing null along when the plugin has not finished starting. Every caller is a
    /// controller, a scheduled task or the injection middleware, all of which the host only wires up once
    /// plugins are loaded, so a missing instance is a bug and not a state to handle quietly.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The plugin is not initialized.</exception>
    public static PluginConfiguration Settings
        => Instance?.Configuration
            ?? throw new InvalidOperationException("The Year in Review plugin is not initialized.");

    /// <inheritdoc />
    public override string Name => "Year in Review";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("4d8b0b04-9e5c-477d-ae86-3c11ba93e217");

    /// <inheritdoc />
    public override string Description =>
        "Per-user year in review (minutes watched, top movies and shows, genres) computed from a self-hosted Jellystat instance.";

    /// <inheritdoc />
    /// <remarks>
    /// Jellyfin calls this on every request to <c>/web/ConfigurationPages</c> and <c>/web/ConfigurationPage</c>
    /// rather than once at startup, which is what makes a seasonal settings page possible at all: while the
    /// release window is shut this returns nothing, so the entry is not merely greyed out - it is absent
    /// from the menu and its address 404s. See <see cref="DashboardAccess"/> for what keeps that from
    /// shutting an administrator out of their own server, and note that an unanswerable question here
    /// fails towards showing the page: a dashboard that lists one plugin page it should not have is a
    /// smaller problem than a dashboard whose whole plugin list throws over one bad time zone.
    /// </remarks>
    public IEnumerable<PluginPageInfo> GetPages()
    {
        if (DashboardIsHidden())
        {
            return Array.Empty<PluginPageInfo>();
        }

        return
        [
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "Year in Review",
                EnableInMainMenu = true,
                MenuIcon = "insights",
                EmbeddedResourcePath = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.Configuration.configPage.html",
                    GetType().Namespace)
            }
        ];
    }

    private bool DashboardIsHidden()
    {
        try
        {
            var config = Configuration;
            var window = ReleaseCalendar.Evaluate(config, DateTimeOffset.Now, ReleaseCalendar.ResolveTimeZone(config));
            return !DashboardAccess.PageVisible(config, window.IsOpen, DashboardCallScope.Now);
        }
        catch (Exception)
        {
            // A plugin that cannot place itself in the calendar still shows its page, so the dates can be
            // fixed there.
            return false;
        }
    }
}
