using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Owosd.Security;

/// <summary>
/// Holds the launch token of every running app. A token is created at launch
/// and discarded when the app stops (M5 does the launching).
/// Tokens live only in memory, so an owosd restart cancels all of them.
/// </summary>
public sealed class TokenRegistry
{
    private readonly ConcurrentDictionary<string, LaunchGrant> _grants = new(StringComparer.Ordinal);

    /// <summary>How many tokens are live right now.</summary>
    public int Count => _grants.Count;

    /// <summary>
    /// Creates a new random token for one app launch and returns it.
    /// </summary>
    public string Issue(string appId, IEnumerable<string> permissions)
    {
        // 32 random bytes = 64 hex characters. Not guessable.
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        _grants[token] = NewGrant(appId, permissions);
        return token;
    }

    /// <summary>
    /// Development only: files a grant under a fixed, known token so the
    /// test client can use it. Program.cs only calls this in Development mode.
    /// </summary>
    public void AddFixed(string token, string appId, IEnumerable<string> permissions)
    {
        _grants[token] = NewGrant(appId, permissions);
    }

    /// <summary>Looks up the grant for a token.</summary>
    public bool TryGet(string token, [NotNullWhen(true)] out LaunchGrant? grant) =>
        _grants.TryGetValue(token, out grant);

    /// <summary>Discards a token. Returns false if it was not live.</summary>
    public bool Revoke(string token) => _grants.TryRemove(token, out _);

    private static LaunchGrant NewGrant(string appId, IEnumerable<string> permissions) =>
        new(
            AppId: appId,
            User: Environment.UserName,
            Permissions: permissions.ToFrozenSet(StringComparer.Ordinal),
            IssuedAt: DateTimeOffset.UtcNow);
}