using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.YearInReview.Configuration;
using Microsoft.Extensions.Logging;
using JellyfinUser = Jellyfin.Database.Implementations.Entities.User;

namespace Jellyfin.Plugin.YearInReview.Services;

/// <summary>Who is making the request.</summary>
/// <param name="Id">Jellyfin user id.</param>
/// <param name="UserName">User name, used for the exclusion list and the report heading.</param>
/// <param name="IsAdministrator">Whether that user is an administrator.</param>
public sealed record RequestUser(Guid Id, string UserName, bool IsAdministrator);

/// <summary>Maps request identity onto Jellyfin users and the plugin's own rules.</summary>
public interface IUserAccess
{
    /// <summary>Resolves the authenticated caller.</summary>
    /// <param name="principal">Principal from the endpoint.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The caller, or null when the account no longer exists.</returns>
    Task<RequestUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken);

    /// <summary>Whether the user may see the tab, combining the release window and the exclusion list.</summary>
    /// <param name="user">The caller.</param>
    /// <param name="config">Plugin configuration.</param>
    /// <param name="window">The evaluated release window.</param>
    /// <param name="reason">Why the tab should stay hidden, when it should.</param>
    /// <returns>True when the tab should appear.</returns>
    bool IsVisible(RequestUser user, PluginConfiguration config, ReleaseWindow window, out string? reason);
}

/// <summary>Default access rules.</summary>
public sealed class UserAccess : IUserAccess
{
    private readonly IUserManagerBridge _users;
    private readonly ILogger<UserAccess> _logger;


    /// <summary>Initializes a new instance of the <see cref="UserAccess"/> class.</summary>
    /// <param name="users">User lookup.</param>
    /// <param name="logger">Logger.</param>
    public UserAccess(IUserManagerBridge users, ILogger<UserAccess> logger)
    {
        _users = users;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RequestUser?> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        var name = principal.Identity?.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var user = await _users.FindByNameAsync(name, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            _logger.LogDebug("Authenticated as {Name}, but no such Jellyfin user exists", name);
            return null;
        }

        return new RequestUser(user.Id, user.UserName, user.IsAdministrator);
    }

    /// <inheritdoc />
    public bool IsVisible(RequestUser user, PluginConfiguration config, ReleaseWindow window, out string? reason)
    {
        if (!config.Enabled)
        {
            reason = "The plugin is disabled.";
            return false;
        }

        if (!config.IsJellystatConfigured())
        {
            reason = "Jellystat is not configured.";
            return false;
        }

        if (config.AdminOnly && !user.IsAdministrator)
        {
            // Development mode: the plugin is live and building real reports, but nobody who is not an
            // administrator learns that it exists. Reports are still built for everyone, so turning this
            // off is instant rather than a wait for the scheduled task.
            reason = "Year in Review is being prepared: it is set to administrators only.";
            return false;
        }

        if (config.IsUserExcluded(user.UserName))
        {
            reason = "The user is on the exclusion list.";
            return false;
        }

        // Development mode implies the administrator's out-of-season preview: whoever decides that only
        // they should see the tab has already decided they want to see it, whatever the calendar says.
        // Without this, turning on development mode in February would hide it from the one person it is
        // meant for. What stays locked is the report inside, not the tab.
        var preview = user.IsAdministrator && (config.ShowToAdministratorsOutsideWindow || config.AdminOnly);
        if (!window.IsOpen && !preview)
        {
            reason = $"Outside the release window; opens {window.OpensLocal:yyyy-MM-dd}.";
            return false;
        }

        reason = null;
        return true;
    }
}

/// <summary>
/// Narrow view of the user store. The real implementation adapts <c>IUserManager</c>, whose policy
/// access in Jellyfin 12 goes through <c>GetUserDto</c> rather than a property on the user entity.
/// </summary>
public interface IUserManagerBridge
{
    /// <summary>Finds a user by name, with the administrator flag.</summary>
    /// <param name="name">User name.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The user, or null when absent.</returns>
    Task<JellyfinAccount?> FindByNameAsync(string name, CancellationToken cancellationToken);

    /// <summary>Lists every user, for the pre-build task.</summary>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>All users.</returns>
    Task<IReadOnlyList<JellyfinAccount>> ListAllAsync(CancellationToken cancellationToken);
}

/// <summary>A user as the plugin needs it.</summary>
/// <param name="Id">User id.</param>
/// <param name="UserName">User name.</param>
/// <param name="IsAdministrator">Whether the user is an administrator.</param>
public sealed record JellyfinAccount(Guid Id, string UserName, bool IsAdministrator);

/// <summary>Bridge over Jellyfin's <c>IUserManager</c>.</summary>
public sealed class UserManagerBridge : IUserManagerBridge
{
    private readonly MediaBrowser.Controller.Library.IUserManager _userManager;
    private readonly ILogger<UserManagerBridge> _logger;

    /// <summary>Initializes a new instance of the <see cref="UserManagerBridge"/> class.</summary>
    /// <param name="userManager">Jellyfin user manager.</param>
    /// <param name="logger">Logger.</param>
    public UserManagerBridge(MediaBrowser.Controller.Library.IUserManager userManager, ILogger<UserManagerBridge> logger)
    {
        _userManager = userManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<JellyfinAccount?> FindByNameAsync(string name, CancellationToken cancellationToken)
        => Task.FromResult<JellyfinAccount?>(Map(_userManager.GetUserByName(name)));

    /// <inheritdoc />
    public Task<IReadOnlyList<JellyfinAccount>> ListAllAsync(CancellationToken cancellationToken)
    {
        var accounts = new List<JellyfinAccount>();
        foreach (var user in _userManager.GetUsers())
        {
            var account = Map(user);
            if (account is not null)
            {
                accounts.Add(account);
            }
        }

        return Task.FromResult<IReadOnlyList<JellyfinAccount>>(accounts);
    }

    private JellyfinAccount? Map(JellyfinUser? user)
    {
        if (user is null)
        {
            return null;
        }

        // In Jellyfin 12 the policy is not on the user entity; the DTO carries it. The remote end
        // point is only used for the policy's location rules, and an empty value means "unknown",
        // which leaves IsAdministrator accurate.
        try
        {
            var dto = _userManager.GetUserDto(user, string.Empty);
            return new JellyfinAccount(user.Id, user.Username, dto.Policy?.IsAdministrator == true);
        }
        catch (Exception ex)
        {
            // Never let a policy lookup break the tab: worst case an admin is treated as a normal
            // user and the tab hides itself outside the window.
            _logger.LogWarning(ex, "Could not read the policy of user {User}", user.Username);
            return new JellyfinAccount(user.Id, user.Username, false);
        }
    }
}
