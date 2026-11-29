using Microsoft.Win32;

namespace Conatus.Engine.Presets;

/// <summary>
/// Where the factory content lives: the <c>content</c> folder that holds the factory preset bank
/// (<c>presets</c>, one subfolder per family).
///
/// <para>
/// It is looked for in this order. First up the tree from the folders a host names and from
/// where this assembly was loaded, so a build output finds the repository's content and a
/// portable plugin folder the copy it carries. Then where the installer put it, which it records
/// in the registry (<see cref="RegistryKey"/>, value <see cref="RegistryValue"/>; the current
/// user's first, so a per-user or a test install wins over a machine-wide one). Only then up the
/// tree from the application's base directory and the working directory: those two belong to
/// whoever runs the code - for a plugin, the host and its project - so an unrelated
/// <c>content\presets</c> above them must not stand in front of the installed bank. One installed
/// copy serves the standalone and both plugin formats, because the plugins sit in the shared
/// plugin folders, far from it.
/// </para>
/// </summary>
public static class FactoryContent
{
    public const string RegistryKey = @"SOFTWARE\Conatus";
    public const string RegistryValue = "ContentFolder";
    public const string PresetsFolder = "presets";

    private const int SearchDepth = 8;

    /// <summary>The first <c>content</c> folder holding a <c>presets</c> folder, in the order the class describes; null when there is none.</summary>
    public static string? Locate(params string?[] startFolders)
    {
        var assemblyFolder = Path.GetDirectoryName(typeof(FactoryContent).Assembly.Location);

        return SearchUp([..startFolders, assemblyFolder]) ?? Installed() ?? SearchUp([AppContext.BaseDirectory, Directory.GetCurrentDirectory()]);
    }

    /// <summary>The content folder an installer recorded, if it is still there.</summary>
    public static string? Installed()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(RegistryKey);
                if (key?.GetValue(RegistryValue) is string folder && Directory.Exists(Path.Combine(folder, PresetsFolder)))
                    return folder;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // A hive that cannot be read holds no answer; the next place is asked.
            }
        }

        return null;
    }

    private static string? SearchUp(string?[] folders)
    {
        foreach (var start in folders)
        {
            if (string.IsNullOrEmpty(start))
                continue;

            var folder = new DirectoryInfo(start);
            for (var depth = 0; depth < SearchDepth && folder is not null; depth++, folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, "content");
                if (Directory.Exists(Path.Combine(candidate, PresetsFolder)))
                    return candidate;
            }
        }

        return null;
    }
}
