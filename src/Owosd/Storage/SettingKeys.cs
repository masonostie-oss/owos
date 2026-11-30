using System.Text.RegularExpressions;

namespace Owosd.Storage;

/// <summary>
/// Where one setting lives: its owner ("owos" for system keys, or an app id)
/// and its name inside that owner.
/// </summary>
public readonly record struct SettingAddress(string Owner, string Name)
{
    public const string SystemOwner = "owos";

    public bool IsSystem => Owner == SystemOwner;

    /// <summary>The key as apps see it: "owos.display.theme" or "sort_order".</summary>
    public string PublicKey => IsSystem ? $"owos.{Name}" : Name;

    /// <summary>The full name, for logs: "owos.display.theme" or "app.owos.spaces.sort_order".</summary>
    public string FullKey => IsSystem ? $"owos.{Name}" : $"app.{Owner}.{Name}";
}

/// <summary>
/// Checks key names and works out which owner a key belongs to.
/// </summary>
public static partial class SettingKeys
{
    public const int MaxLength = 128;

    private const string SystemPrefix = "owos.";

    // Lowercase letters, digits, _ and -, in parts split by single dots.
    [GeneratedRegex("^[a-z0-9_-]+(\\.[a-z0-9_-]+)*$")]
    private static partial Regex NamePattern();

    /// <summary>True if this is a usable key.</summary>
    public static bool IsValidKey(string key) =>
        key.Length is > 0 and <= MaxLength
        && key != SettingAddress.SystemOwner
        && NamePattern().IsMatch(key);

    /// <summary>
    /// True if this is a usable Watch prefix: "", "owos.", or a key with or without a trailing dot.
    /// </summary>
    public static bool IsValidPrefix(string prefix)
    {
        if (prefix.Length == 0 || prefix == "owos" || prefix == SystemPrefix)
        {
            return true;
        }

        var trimmed = prefix.EndsWith('.') ? prefix[..^1] : prefix;
        return IsValidKey(trimmed);
    }

    /// <summary>"owos.x" belongs to the system; anything else belongs to the calling app.</summary>
    public static SettingAddress Resolve(string key, string callerAppId) =>
        key.StartsWith(SystemPrefix, StringComparison.Ordinal)
            ? new SettingAddress(SettingAddress.SystemOwner, key[SystemPrefix.Length..])
            : new SettingAddress(callerAppId, key);

    /// <summary>Works out the owner and name prefix a Watch covers.</summary>
    public static (string Owner, string NamePrefix) ResolvePrefix(string prefix, string callerAppId)
    {
        if (prefix == "owos" || prefix == SystemPrefix)
        {
            return (SettingAddress.SystemOwner, "");
        }

        if (prefix.StartsWith(SystemPrefix, StringComparison.Ordinal))
        {
            return (SettingAddress.SystemOwner, prefix[SystemPrefix.Length..]);
        }

        return (callerAppId, prefix);
    }
}