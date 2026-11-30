namespace Owosd.Security;

/// <summary>
/// One fixed test token from appsettings.Development.json (section Owosd:DevGrants).
/// Only loaded when owosd runs in Development mode.
/// </summary>
public sealed class DevGrant
{
    public string Token { get; set; } = "";
    public string AppId { get; set; } = "";
    public List<string>? Permissions { get; set; }
}