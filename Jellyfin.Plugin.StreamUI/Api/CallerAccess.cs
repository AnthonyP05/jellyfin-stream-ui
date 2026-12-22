using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Net;

namespace Jellyfin.Plugin.StreamUI.Api;

/// <summary>
/// What the caller of a Stream UI route may do. Jellyfin treats an API key as an administrator that has no user,
/// and so do these rules.
/// </summary>
internal static class CallerAccess
{
    /// <summary>
    /// Whether the caller may read or change data that belongs to <paramref name="userId"/>:
    /// their own, or anyone's for administrators and API keys.
    /// </summary>
    public static bool MayActFor(AuthorizationInfo caller, Guid userId) =>
        caller.IsAuthenticated
        && (caller.IsApiKey
            || (caller.User is { } user && (user.Id.Equals(userId) || user.HasPermission(PermissionKind.IsAdministrator))));

    /// <summary>
    /// Finds whose library access applies to a request that names an item but no user.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="scope">The user whose access applies, or null when nothing is restricted (API keys only).</param>
    /// <returns>False when the caller has neither a user nor an API key, and so may not see any item.</returns>
    public static bool TryGetItemScope(AuthorizationInfo caller, out User? scope)
    {
        scope = caller.IsApiKey ? null : caller.User;
        return caller.IsAuthenticated && (caller.IsApiKey || scope is not null);
    }
}
