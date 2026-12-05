using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codelaxy.Tests;

// P1.2-CR-004: base version of the Git that the tests use, and the list of covered base versions.
internal static class GitVersionRecord
{
    // Base version = major.minor.patch; a platform suffix .windows.N is not a different version
    // (owner's decision of 2026-12-05). Any other shape is an error, never a silent pass.
    private static readonly Regex VersionPattern = new(
        @"^git version (?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:\.windows\.\d+)?$",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1)
    );

    public static string OperatingSystemName
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return "windows";
            }

            return OperatingSystem.IsLinux() ? "linux" : "other";
        }
    }

    public static string ParseBaseVersion(string full)
    {
        var match = VersionPattern.Match(full);

        if (!match.Success)
        {
            throw new InvalidOperationException($"Unexpected output of git --version: '{full}'.");
        }

        return $"{match.Groups["major"].Value}.{match.Groups["minor"].Value}.{match.Groups["patch"].Value}";
    }

    public static IReadOnlySet<string> ReadCoveredBaseVersions()
    {
        var path = Path.Combine(FindRepositoryRoot(), "docs", "git-version-coverage.json");

        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"The list of covered Git versions is missing: '{path}'."
            );
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;

            if (root.GetProperty("schema").GetInt32() != 1)
            {
                throw new InvalidOperationException($"Unknown schema of '{path}'.");
            }

            return root.GetProperty("covered")
                .EnumerateArray()
                .Select(entry => entry.GetProperty("base").GetString() ?? "")
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception exception)
            when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The list of covered Git versions is unreadable: '{path}': {exception.Message}",
                exception
            );
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Codelaxy.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the Codelaxy repository root.");
    }
}
