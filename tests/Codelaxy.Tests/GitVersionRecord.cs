using System.Globalization;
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

    private static readonly Regex BasePattern = new(
        @"^\d+\.\d+\.\d+$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Regex CommitPattern = new(
        "^[0-9a-f]{40}$",
        RegexOptions.CultureInvariant,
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

    public static string DescribeFailure(int? exitCode, string failureKind, string standardError)
    {
        var code = exitCode?.ToString(CultureInfo.InvariantCulture) ?? "none";

        return $"git --version did not succeed (exit code: {code}, failure: {failureKind}): '{standardError.Trim()}'";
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

        return ParseCoveredBaseVersions(File.ReadAllText(path), path);
    }

    // Every entry is checked in full: an incomplete entry must never make a version "covered".
    public static IReadOnlySet<string> ParseCoveredBaseVersions(string json, string source)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (Required(root, "schema").GetInt32() != 1)
            {
                throw new InvalidOperationException("unknown schema");
            }

            var covered = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entry in Required(root, "covered").EnumerateArray())
            {
                var baseVersion = ReadEntry(entry);

                if (!covered.Add(baseVersion))
                {
                    throw new InvalidOperationException(
                        $"base version {baseVersion} is listed twice"
                    );
                }
            }

            return covered;
        }
        catch (Exception exception)
            when (exception is JsonException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException(
                $"The list of covered Git versions is unreadable: '{source}': {exception.Message}",
                exception
            );
        }
    }

    private static JsonElement Required(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value)
            ? value
            : throw new InvalidOperationException($"missing field '{name}'");
    }

    private static string ReadEntry(JsonElement entry)
    {
        var baseVersion = Required(entry, "base").GetString() ?? "";

        if (!BasePattern.IsMatch(baseVersion))
        {
            throw new InvalidOperationException($"base '{baseVersion}' is not major.minor.patch");
        }

        if (!Required(entry, "ciRun").TryGetInt64(out var ciRun) || ciRun <= 0)
        {
            throw new InvalidOperationException(
                $"ciRun of {baseVersion} is not a positive integer"
            );
        }

        var commit = Required(entry, "commit").GetString() ?? "";

        if (!CommitPattern.IsMatch(commit))
        {
            throw new InvalidOperationException(
                $"commit of {baseVersion} is not 40 hexadecimal characters"
            );
        }

        foreach (var system in (string[])["windows", "linux"])
        {
            var full = Required(entry, system).GetString() ?? "";

            if (ParseBaseVersion(full) != baseVersion)
            {
                throw new InvalidOperationException(
                    $"{system} '{full}' does not have the base version {baseVersion}"
                );
            }
        }

        return baseVersion;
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
