using System;
using System.IO;
using Jellyfin.Plugin.YearInReview.Jellystat;
using Jellyfin.Plugin.YearInReview.Services;
using Jellyfin.Plugin.YearInReview.WebInjection;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.YearInReview;

/// <summary>Registers the plugin's services with the Jellyfin container.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddSingleton<IJellystatClient, JellystatClient>();
        services.AddSingleton<IItemResolver, ItemResolver>();
        services.AddSingleton<IUserManagerBridge, UserManagerBridge>();
        services.AddSingleton<IUserAccess, UserAccess>();

        // The report folder lives in the plugin's data directory, which Jellyfin only knows once the
        // plugin is loaded, so the path is resolved on first use rather than at registration.
        services.AddSingleton<IReportStore>(services => new ReportStore(ReportPath(services)));

        services.AddSingleton<IReportService, ReportService>();

        // Rewrites the served web shell so the tab's script loads before the web client boots.
        services.AddSingleton<IStartupFilter, ScriptInjectionStartupFilter>();
    }

    private static string ReportPath(IServiceProvider services)
    {
        var dataFolder = Plugin.Instance?.DataFolderPath;

        if (string.IsNullOrWhiteSpace(dataFolder))
        {
            var paths = services.GetRequiredService<IApplicationPaths>();
            dataFolder = Path.Combine(paths.DataPath, "plugins", "year-in-review");
        }

        return dataFolder;
    }
}
