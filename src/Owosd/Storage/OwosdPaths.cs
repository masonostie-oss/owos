namespace Owosd.Storage;

/// <summary>
/// Where owosd keeps its own files.
/// </summary>
public static class OwosdPaths
{
    /// <summary>
    /// Linux: $XDG_DATA_HOME/owos (usually ~/.local/share/owos).
    /// Windows: %LOCALAPPDATA%\owos\data (development only).
    /// Created if it doesn't exist yet.
    /// </summary>
    public static string DataDir()
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var windowsDir = Path.Combine(local, "owos", "data");
            Directory.CreateDirectory(windowsDir);
            return windowsDir;
        }

        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dataHome = Path.Combine(home, ".local", "share");
        }

        var dir = Path.Combine(dataHome, "owos");

        // Only this user can open the folder.
        Directory.CreateDirectory(dir,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dir;
    }
}