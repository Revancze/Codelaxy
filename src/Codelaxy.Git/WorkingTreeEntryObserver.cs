using System.Security;

namespace Codelaxy.Git;

internal sealed class WorkingTreeEntryObserver
{
    private readonly string _repositoryTopLevel;

    // With core.ignoreCase=true Git matches untracked names to tracked paths
    // case-insensitively, so a case-only rename is invisible to its untracked
    // enumeration. That, not the operating system, is what loses the entry.
    private readonly bool _gitIgnoresCase;

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _directoryEntries =
        new(StringComparer.Ordinal);

    // Reads the reparse tag of a link itself on Windows; null when it cannot be read.
    private readonly Func<string, uint?> _readReparseTag;

    public WorkingTreeEntryObserver(string repositoryTopLevel, bool gitIgnoresCase)
        : this(repositoryTopLevel, gitIgnoresCase, WindowsReparseTag.TryRead) { }

    internal WorkingTreeEntryObserver(
        string repositoryTopLevel,
        bool gitIgnoresCase,
        Func<string, uint?> readReparseTag
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryTopLevel);
        ArgumentNullException.ThrowIfNull(readReparseTag);

        _repositoryTopLevel = Path.GetFullPath(repositoryTopLevel);
        _gitIgnoresCase = gitIgnoresCase;
        _readReparseTag = readReparseTag;
    }

    public WorkingTreeEntryObservationResult Observe(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        try
        {
            return ObserveCore(relativePath);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return WorkingTreeEntryObservationResult.Failure(
                "Unable to observe working-tree path " + $"'{relativePath}': {exception.Message}"
            );
        }
    }

    private WorkingTreeEntryObservationResult ObserveCore(string relativePath)
    {
        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        var currentDirectory = _repositoryTopLevel;

        for (var index = 0; index < segments.Length; ++index)
        {
            var segment = segments[index];

            var exactPath = FindExactEntryOrRejectCaseMismatch(
                currentDirectory,
                segment,
                relativePath
            );

            if (exactPath is null)
            {
                return WorkingTreeEntryObservationResult.Success(Missing(relativePath));
            }

            var isFinalSegment = index == segments.Length - 1;

            var (linkTarget, isReparsePoint, isDirectory) = ReadEntry(exactPath);

            if (!isFinalSegment)
            {
                var stop = StopAtDirectoryOnPath(
                    relativePath,
                    segments,
                    index,
                    exactPath,
                    linkTarget is not null,
                    isReparsePoint,
                    isDirectory
                );

                if (stop is not null)
                {
                    return stop;
                }

                currentDirectory = exactPath;

                continue;
            }

            return WorkingTreeEntryObservationResult.Success(
                CreateFinalEntryObservation(
                    relativePath,
                    exactPath,
                    linkTarget,
                    isReparsePoint,
                    isDirectory
                )
            );
        }

        return WorkingTreeEntryObservationResult.Success(Missing(relativePath));
    }

    private static (string? LinkTarget, bool IsReparsePoint, bool IsDirectory) ReadEntry(
        string exactPath
    )
    {
        var fileInfo = new FileInfo(exactPath);
        var linkTarget = fileInfo.LinkTarget;
        var attributes = File.GetAttributes(exactPath);

        var isReparsePoint =
            (attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;

        var isDirectory = (attributes & FileAttributes.Directory) == FileAttributes.Directory;

        return (linkTarget, isReparsePoint, isDirectory);
    }

    // Null when the path goes on through this directory. Git follows a junction or mount point
    // on the path as a directory, so the tracked file behind it is in its index and on disk
    // while its content is reached through the link. Such a path, and one through any reparse
    // point other than a symbolic link, is refused instead of being reported as missing.
    private WorkingTreeEntryObservationResult? StopAtDirectoryOnPath(
        string relativePath,
        string[] segments,
        int index,
        string exactPath,
        bool isLink,
        bool isReparsePoint,
        bool isDirectory
    )
    {
        if (
            OperatingSystem.IsWindows()
            && isReparsePoint
            && RefuseReparsePointOnPath(relativePath, segments, index, exactPath) is { } refusal
        )
        {
            return WorkingTreeEntryObservationResult.Failure(refusal);
        }

        if (isLink || isReparsePoint || !isDirectory)
        {
            return WorkingTreeEntryObservationResult.Success(Missing(relativePath));
        }

        return null;
    }

    // A symbolic link on the path is not followed, as Git does not follow it: null, and the
    // tracked path is missing as before. Anything else is a refusal that names both paths.
    private string? RefuseReparsePointOnPath(
        string relativePath,
        string[] segments,
        int index,
        string exactPath
    )
    {
        var tag = _readReparseTag(exactPath);

        if (tag == WindowsReparseTag.SymbolicLink)
        {
            return null;
        }

        var directory = string.Join('/', segments, 0, index + 1);

        var kind = tag switch
        {
            WindowsReparseTag.MountPoint => $"the junction or mount point '{directory}'",
            null => $"the reparse point '{directory}', whose kind could not be read",
            _ => $"the reparse point '{directory}' (tag 0x{tag.Value:X8})",
        };

        return $"Tracked path '{relativePath}' lies behind {kind}; the content behind it "
            + "cannot be observed exactly, so no Snapshot was produced.";
    }

    private string? FindExactEntryOrRejectCaseMismatch(
        string currentDirectory,
        string segment,
        string relativePath
    )
    {
        var entries = GetDirectoryEntries(currentDirectory);

        if (entries.TryGetValue(segment, out var exactPath))
        {
            return exactPath;
        }

        if (
            _gitIgnoresCase
            && entries.Keys.Any(name =>
                string.Equals(name, segment, StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            throw new IOException($"Case-only path mismatch while observing '{relativePath}'.");
        }

        return null;
    }

    private static WorkingTreeEntryObservation CreateFinalEntryObservation(
        string relativePath,
        string exactPath,
        string? linkTarget,
        bool isReparsePoint,
        bool isDirectory
    )
    {
        if (OperatingSystem.IsWindows() && isReparsePoint)
        {
            if (!isDirectory && linkTarget is not null)
            {
                return new WorkingTreeEntryObservation(
                    relativePath,
                    WorkingTreeEntryKind.SymbolicLink,
                    "120000"
                );
            }

            return new WorkingTreeEntryObservation(
                relativePath,
                WorkingTreeEntryKind.ReparsePoint,
                null
            );
        }

        if (linkTarget is not null)
        {
            return new WorkingTreeEntryObservation(
                relativePath,
                WorkingTreeEntryKind.SymbolicLink,
                "120000"
            );
        }

        if (isReparsePoint)
        {
            return new WorkingTreeEntryObservation(
                relativePath,
                WorkingTreeEntryKind.ReparsePoint,
                null
            );
        }

        if (isDirectory)
        {
            return new WorkingTreeEntryObservation(
                relativePath,
                WorkingTreeEntryKind.Directory,
                null
            );
        }

        return new WorkingTreeEntryObservation(
            relativePath,
            WorkingTreeEntryKind.RegularFile,
            GetRegularFileMode(exactPath)
        );
    }

    private IReadOnlyDictionary<string, string> GetDirectoryEntries(string directoryPath)
    {
        if (_directoryEntries.TryGetValue(directoryPath, out var cachedEntries))
        {
            return cachedEntries;
        }

        var entries = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var entry in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            var name = Path.GetFileName(entry);

            entries[name] = entry;
        }

        _directoryEntries.Add(directoryPath, entries);

        return entries;
    }

    private static WorkingTreeEntryObservation Missing(string relativePath)
    {
        return new WorkingTreeEntryObservation(relativePath, WorkingTreeEntryKind.Missing, null);
    }

    private static string? GetRegularFileMode(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        var mode = File.GetUnixFileMode(path);

        return (mode & UnixFileMode.UserExecute) != UnixFileMode.None ? "100755" : "100644";
    }
}
