namespace Owosd.Security;

/// <summary>
/// What one running app is allowed to do. owosd creates one per launch and
/// files it under a random token. The token itself is kept out of this record
/// so it can never end up in a log line by accident.
/// </summary>
/// <param name="AppId">The app's id from its manifest, e.g. "owos.settings".</param>
/// <param name="User">The Linux user this owosd runs for.</param>
/// <param name="Permissions">The permissions granted for this launch.</param>
/// <param name="IssuedAt">When the token was created.</param>
public sealed record LaunchGrant(
    string AppId,
    string User,
    IReadOnlySet<string> Permissions,
    DateTimeOffset IssuedAt);