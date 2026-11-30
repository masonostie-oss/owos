namespace Owosd.Security;

// Every owosd call must carry exactly one of these two attributes.
// A call with neither is refused, so a new call can never be left open by mistake.

/// <summary>
/// The caller needs this permission in its grant.
/// Example: [RequiresPermission(OwosPermissions.SettingsRead)]
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Any app with a valid launch token may make this call. No permission needed.
/// Example: GetSystemInfo.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AnyAppAttribute : Attribute
{
}