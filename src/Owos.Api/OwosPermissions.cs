using System.Collections.Frozen;

namespace Owos.Api;

/// <summary>
/// Every permission an app can ask for in its manifest, API level 1.
/// Names are service.verb. New services add their permissions in the same level they ship.
/// Level 1 rule: only add names. Never rename or remove one.
/// </summary>
public static class OwosPermissions
{
    // Settings
    public const string SettingsRead = "settings.read";
    public const string SettingsWrite = "settings.write";

    // Notifications
    public const string NotificationsPost = "notifications.post";

    /// <summary>
    /// See every app's notifications and dismiss any of them. For the OWL shell.
    /// Apps don't need it: they can always dismiss their own.
    /// </summary>
    public const string NotificationsManage = "notifications.manage";

    // Users
    public const string UsersRead = "users.read";

    /// <summary>
    /// Lock and unlock the device, and switch user. For the OWL shell and the Users app.
    /// </summary>
    public const string UsersManage = "users.manage";

    // Apps
    public const string AppsLaunch = "apps.launch";

    // Status (battery and Wi-Fi for the status glyph)
    public const string StatusRead = "status.read";

    // User folders (handed out by the SDK; enforced by the sandbox from gen 2)
    public const string FilesDocuments = "files.documents";
    public const string FilesPictures = "files.pictures";
    public const string FilesMusic = "files.music";
    public const string FilesVideos = "files.videos";
    public const string FilesDownloads = "files.downloads";

    /// <summary>All level 1 permission names.</summary>
    public static readonly FrozenSet<string> All = new[]
    {
        SettingsRead,
        SettingsWrite,
        NotificationsPost,
        NotificationsManage,
        UsersRead,
        UsersManage,
        AppsLaunch,
        StatusRead,
        FilesDocuments,
        FilesPictures,
        FilesMusic,
        FilesVideos,
        FilesDownloads,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>True if this is a real level 1 permission name.</summary>
    public static bool IsKnown(string permission) => All.Contains(permission);
}