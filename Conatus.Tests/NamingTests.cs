using System.Diagnostics;

namespace Conatus.Tests;

/// <summary>
/// Makes the naming check part of every test run. <c>tools/Check-Naming.ps1</c> is the one
/// implementation: it searches every file git tracks, or would add, for the names this project
/// never publishes. Its word list is private and stays outside the tracked files, so on a clone
/// without it the script has nothing to check and passes. This test only turns the script's exit
/// code into a test result, so a slip is caught by <c>dotnet test</c> rather than at release time.
/// </summary>
public class NamingTests
{
    [Fact]
    public async Task No_Tracked_File_Uses_A_Denied_Name()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = FindRepositoryRoot();
        if (root is null)
            return;

        var script = Path.Combine(root, "tools", "Check-Naming.ps1");
        Assert.True(File.Exists(script), $"{script} is missing.");

        var start = new ProcessStartInfo("powershell.exe")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var errors = process.StandardError.ReadToEndAsync(limit.Token);
        var output = await process.StandardOutput.ReadToEndAsync(limit.Token);
        await process.WaitForExitAsync(limit.Token);

        Assert.True(process.ExitCode == 0, $"Check-Naming.ps1 exited with {process.ExitCode}:{Environment.NewLine}{output}{await errors}");
    }

    /// <summary>The folder holding the solution file, found by walking up from the test binaries; null when the tests run from a copy outside the repository.</summary>
    private static string? FindRepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Conatus.slnx")))
                return folder.FullName;
        }

        return null;
    }
}
