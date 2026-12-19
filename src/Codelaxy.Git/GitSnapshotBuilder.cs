using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Codelaxy.Contracts;

namespace Codelaxy.Git;

public sealed class GitSnapshotBuilder
{
    private const int SnapshotSchemaVersion = 1;

    private const string SparseIndexAdviceOff = "advice.sparseIndexExpanded=false";

    private static readonly TimeSpan GitCommandTimeout = TimeSpan.FromMinutes(2);

    // Throws on unpaired surrogates instead of encoding them as U+FFFD, so two
    // distinct strings can never produce the same bytes. Inputs are validated
    // before they get here; for well-formed text the bytes equal Encoding.UTF8.
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    private readonly GitProcessRunner _runner;
    private readonly GitRepositoryDiscovery _discovery;

    public GitSnapshotBuilder(GitProcessRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);

        _runner = runner;
        _discovery = new GitRepositoryDiscovery(runner);
    }

    public async Task<GitSnapshotBuildResult> BuildAsync(
        string startDirectory,
        CancellationToken cancellationToken = default
    )
    {
        var firstResult = await BuildSingleObservationAsync(startDirectory, cancellationToken);

        if (!firstResult.Succeeded)
        {
            return firstResult;
        }

        var secondResult = await BuildSingleObservationAsync(startDirectory, cancellationToken);

        if (!secondResult.Succeeded)
        {
            return secondResult;
        }

        var firstSnapshot = firstResult.Snapshot!;
        var secondSnapshot = secondResult.Snapshot!;

        if (
            firstSnapshot.SchemaVersion != secondSnapshot.SchemaVersion
            || !string.Equals(
                firstSnapshot.HeadFingerprint,
                secondSnapshot.HeadFingerprint,
                StringComparison.Ordinal
            )
            || !string.Equals(
                firstSnapshot.IndexFingerprint,
                secondSnapshot.IndexFingerprint,
                StringComparison.Ordinal
            )
            || !string.Equals(
                firstSnapshot.WorkingTreeFingerprint,
                secondSnapshot.WorkingTreeFingerprint,
                StringComparison.Ordinal
            )
            || !string.Equals(
                firstSnapshot.StagedFingerprint,
                secondSnapshot.StagedFingerprint,
                StringComparison.Ordinal
            )
        )
        {
            return Failure("Repository changed during snapshot capture.");
        }

        return secondResult;
    }

    private async Task<GitSnapshotBuildResult> BuildSingleObservationAsync(
        string startDirectory,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startDirectory);

        var discoveryResult = await _discovery.DiscoverAsync(startDirectory, cancellationToken);

        if (!discoveryResult.Succeeded)
        {
            return Failure(discoveryResult.Diagnostic);
        }

        var repository = discoveryResult.Repository!;

        var fileSystemTopLevelResult = await _runner.RunReadOnlyAsync(
            startDirectory,
            ["rev-parse", "--show-cdup"],
            GitCommandTimeout,
            cancellationToken
        );

        if (!fileSystemTopLevelResult.Succeeded)
        {
            return Failure(
                CreateGitDiagnostic(
                    "Unable to resolve host-native repository root",
                    fileSystemTopLevelResult
                )
            );
        }

        var fileSystemTopLevel = ResolveFileSystemTopLevel(
            startDirectory,
            fileSystemTopLevelResult.StandardOutput
        );

        var headResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["rev-parse", "--verify", "HEAD"],
            cancellationToken
        );

        if (!headResult.Succeeded)
        {
            return Failure(CreateGitDiagnostic("Unable to read HEAD", headResult));
        }

        var indexResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["ls-files", "--stage", "-t", "-z"],
            cancellationToken
        );

        if (!indexResult.Succeeded)
        {
            return Failure(CreateGitDiagnostic("Unable to read Git index", indexResult));
        }

        IReadOnlyList<GitIndexEntry> indexEntries;

        try
        {
            indexEntries = GitIndexEntryParser.Parse(indexResult.StandardOutput);
        }
        catch (FormatException exception)
        {
            return Failure($"Unable to parse Git index: {exception.Message}");
        }

        if (indexEntries.FirstOrDefault(entry => IsLossyDecoded(entry.Path)) is { } lossyEntry)
        {
            return Failure(UnsupportedPathDiagnostic(lossyEntry.Path));
        }

        var canonicalIndexParts = GitIndexEntryCanonicalizer.Canonicalize(indexEntries);

        IReadOnlyDictionary<string, string> stagedBaseModes = new Dictionary<string, string>(
            StringComparer.Ordinal
        );

        if (OperatingSystem.IsWindows())
        {
            var stagedDiffResult = await RunRepositoryReadOnlyAsync(
                startDirectory,
                repository.TopLevel,
                [
                    "diff-index",
                    "--cached",
                    "--raw",
                    "-z",
                    "--no-abbrev",
                    "--no-renames",
                    "HEAD",
                    "--",
                ],
                cancellationToken
            );

            if (!stagedDiffResult.Succeeded)
            {
                return Failure(
                    CreateGitDiagnostic(
                        "Unable to read staged working-tree metadata",
                        stagedDiffResult
                    )
                );
            }

            try
            {
                stagedBaseModes = ParseStagedBaseModes(stagedDiffResult.StandardOutput);
            }
            catch (FormatException exception)
            {
                return Failure(
                    $"Unable to parse staged working-tree metadata: {exception.Message}"
                );
            }
        }

        var coreSymlinksResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["config", "--type=bool", "--default=true", "--get", "core.symlinks"],
            cancellationToken
        );

        if (!coreSymlinksResult.Succeeded)
        {
            return Failure(CreateGitDiagnostic("Unable to read core.symlinks", coreSymlinksResult));
        }

        if (!bool.TryParse(coreSymlinksResult.StandardOutput.Trim(), out var coreSymlinksEnabled))
        {
            return Failure(
                "Git returned an invalid core.symlinks value: "
                    + $"'{coreSymlinksResult.StandardOutput.Trim()}'."
            );
        }

        var coreIgnoreCaseResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["config", "--type=bool", "--default=false", "--get", "core.ignoreCase"],
            cancellationToken
        );

        if (!coreIgnoreCaseResult.Succeeded)
        {
            return Failure(
                CreateGitDiagnostic("Unable to read core.ignoreCase", coreIgnoreCaseResult)
            );
        }

        if (!bool.TryParse(coreIgnoreCaseResult.StandardOutput.Trim(), out var coreIgnoreCase))
        {
            return Failure(
                "Git returned an invalid core.ignoreCase value: "
                    + $"'{coreIgnoreCaseResult.StandardOutput.Trim()}'."
            );
        }

        var trackedPaths = indexEntries
            .Select(entry => entry.Path)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var indexEntriesByPath = indexEntries
            .GroupBy(entry => entry.Path, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<GitIndexEntry>)group.ToArray(),
                StringComparer.Ordinal
            );

        var observer = new WorkingTreeEntryObserver(fileSystemTopLevel, coreIgnoreCase);

        var trackedStates = new Dictionary<string, string>(StringComparer.Ordinal);
        var trackedKinds = new Dictionary<string, string>(StringComparer.Ordinal);
        var trackedModes = new Dictionary<string, string>(StringComparer.Ordinal);
        var trackedObjectIds = new Dictionary<string, string>(StringComparer.Ordinal);

        var regularTrackedPaths = new List<string>();
        var symbolicLinkPaths = new List<string>();

        foreach (var trackedPath in trackedPaths)
        {
            var pathIndexEntries = indexEntriesByPath[trackedPath];

            if (pathIndexEntries.Any(entry => entry.Mode == "160000"))
            {
                return Failure(
                    $"Tracked gitlink '{trackedPath}' is not yet supported "
                        + "for exact working-tree observation."
                );
            }

            var observationResult = observer.Observe(trackedPath);

            if (!observationResult.Succeeded)
            {
                return Failure(observationResult.Diagnostic);
            }

            var observation = observationResult.Observation!;

            var skipWorktree = pathIndexEntries.Any(entry => entry.SkipWorktree);

            if (observation.Kind == WorkingTreeEntryKind.Missing)
            {
                trackedStates[trackedPath] = skipWorktree ? "unmaterialized" : "missing";

                continue;
            }

            if (observation.Kind == WorkingTreeEntryKind.ReparsePoint)
            {
                return Failure(
                    $"Tracked reparse point '{trackedPath}' is not yet supported "
                        + "for exact working-tree observation."
                );
            }

            if (observation.Kind == WorkingTreeEntryKind.Directory)
            {
                // P1.2-D-002: when this directory is a repository or worktree, Git does not
                // list it or its files as untracked, so its content would be left out. Any
                // entry named .git is refused, whether Git takes it for a repository or not. A
                // file system may take .GIT for .git whatever core.ignoreCase says, so a name
                // that differs only in case is refused too.
                var dotGitResult = new WorkingTreeEntryObserver(
                    fileSystemTopLevel,
                    gitIgnoresCase: true
                ).Observe(trackedPath + "/.git");

                if (!dotGitResult.Succeeded)
                {
                    return Failure(dotGitResult.Diagnostic);
                }

                if (dotGitResult.Observation!.Kind != WorkingTreeEntryKind.Missing)
                {
                    return Failure(ReplacedTrackedPathDiagnostic(trackedPath));
                }

                trackedStates[trackedPath] = "type-conflict";
                trackedKinds[trackedPath] = "directory";

                continue;
            }

            trackedStates[trackedPath] = "present";

            var stageZeroEntry = pathIndexEntries.SingleOrDefault(entry => entry.Stage == 0);

            if (observation.Kind == WorkingTreeEntryKind.SymbolicLink)
            {
                trackedKinds[trackedPath] = "symlink";
                trackedModes[trackedPath] = "120000";
                symbolicLinkPaths.Add(trackedPath);

                continue;
            }

            var materializedSymbolicLink = stageZeroEntry?.Mode == "120000" && !coreSymlinksEnabled;

            if (materializedSymbolicLink)
            {
                trackedKinds[trackedPath] = "symlink";
                trackedModes[trackedPath] = "120000";
            }
            else
            {
                trackedKinds[trackedPath] = "regular";

                var workingTreeMode =
                    observation.Mode
                    ?? GetWindowsWorkingTreeRegularFileMode(
                        trackedPath,
                        pathIndexEntries,
                        stagedBaseModes
                    );

                if (workingTreeMode is null)
                {
                    return Failure(
                        "Unable to determine working-tree mode "
                            + $"for tracked path '{trackedPath}'."
                    );
                }

                trackedModes[trackedPath] = workingTreeMode;
            }

            regularTrackedPaths.Add(trackedPath);
        }

        if (regularTrackedPaths.Count > 0)
        {
            if (
                !GitObjectHasher.TryEncodePaths(
                    regularTrackedPaths,
                    out var pathInput,
                    out var pathDiagnostic
                )
            )
            {
                return Failure(pathDiagnostic);
            }

            var trackedHashResult = await RunRepositoryReadOnlyAsync(
                startDirectory,
                repository.TopLevel,
                ["hash-object", "--no-filters", "--stdin-paths"],
                pathInput,
                cancellationToken
            );

            if (!trackedHashResult.Succeeded)
            {
                return Failure(
                    CreateGitDiagnostic(
                        "Unable to hash tracked working-tree files",
                        trackedHashResult
                    )
                );
            }

            if (
                !GitObjectHasher.TryParseObjectIds(
                    trackedHashResult.StandardOutput,
                    regularTrackedPaths.Count,
                    out var regularObjectIds
                )
            )
            {
                return Failure("Git returned invalid tracked working-tree object hashes.");
            }

            for (var index = 0; index < regularTrackedPaths.Count; ++index)
            {
                trackedObjectIds[regularTrackedPaths[index]] = regularObjectIds[index];
            }
        }

        foreach (var symbolicLinkPath in symbolicLinkPaths)
        {
            var fullPath = Path.Combine(fileSystemTopLevel, symbolicLinkPath);
            var linkTarget = new FileInfo(fullPath).LinkTarget;

            if (linkTarget is null)
            {
                return Failure($"Unable to read tracked symbolic link '{symbolicLinkPath}'.");
            }

            if (IsLossyDecoded(linkTarget))
            {
                return Failure(UnsupportedPathDiagnostic(symbolicLinkPath));
            }

            var symlinkHashResult = await RunRepositoryReadOnlyAsync(
                startDirectory,
                repository.TopLevel,
                ["hash-object", "--stdin"],
                StrictUtf8.GetBytes(linkTarget),
                cancellationToken
            );

            if (!symlinkHashResult.Succeeded)
            {
                return Failure(
                    CreateGitDiagnostic(
                        $"Unable to hash tracked symbolic link '{symbolicLinkPath}'",
                        symlinkHashResult
                    )
                );
            }

            if (
                !GitObjectHasher.TryParseObjectIds(
                    symlinkHashResult.StandardOutput,
                    1,
                    out var symlinkObjectIds
                )
            )
            {
                return Failure(
                    $"Git returned invalid tracked symbolic-link object hash for '{symbolicLinkPath}'."
                );
            }

            trackedObjectIds[symbolicLinkPath] = symlinkObjectIds[0];
        }

        var trackedParts = new List<string>();

        foreach (var trackedPath in trackedPaths)
        {
            trackedParts.Add("path");
            trackedParts.Add(trackedPath);

            var state = trackedStates[trackedPath];

            trackedParts.Add("state");
            trackedParts.Add(state);

            if (state == "missing" || state == "unmaterialized")
            {
                continue;
            }

            if (!trackedKinds.TryGetValue(trackedPath, out var kind))
            {
                return Failure(
                    "Unable to determine working-tree kind " + $"for tracked path '{trackedPath}'."
                );
            }

            trackedParts.Add("kind");
            trackedParts.Add(kind);

            if (state == "type-conflict")
            {
                continue;
            }

            if (!trackedModes.TryGetValue(trackedPath, out var mode))
            {
                return Failure(
                    "Unable to determine working-tree mode " + $"for tracked path '{trackedPath}'."
                );
            }

            trackedParts.Add("mode");
            trackedParts.Add(mode);

            if (!trackedObjectIds.TryGetValue(trackedPath, out var objectId))
            {
                return Failure(
                    "Git did not provide a working-tree object hash "
                        + $"for tracked path '{trackedPath}'."
                );
            }

            trackedParts.Add("oid");
            trackedParts.Add(objectId);
        }

        var trackedFingerprint = CreateFingerprint(
            "codelaxy.snapshot.tracked-worktree.v3",
            trackedParts.ToArray()
        );

        // Decision of the maintainer of 2026-12-07: Git's advice that it expanded a sparse
        // index is not a failure of the listing, and the observer's configuration decides
        // whether it is printed. It is turned off for this call only; the rule below
        // (P1.2-CR-003) stays as it is.
        var untrackedResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            [
                "-c",
                SparseIndexAdviceOff,
                "ls-files",
                "--others",
                "--exclude-per-directory=.gitignore",
                "-z",
            ],
            cancellationToken
        );

        if (!untrackedResult.Succeeded)
        {
            return Failure(
                CreateGitDiagnostic("Unable to enumerate untracked files", untrackedResult)
            );
        }

        // N-2: a directory Git cannot read is reported only as a warning, with exit code
        // 0 and its content missing from the listing. Any message on standard error
        // therefore makes the listing untrustworthy; Git's language is not set, so the
        // text itself is not inspected.
        if (!string.IsNullOrWhiteSpace(untrackedResult.StandardError))
        {
            return Failure(
                CreateGitDiagnostic("Unable to enumerate untracked files", untrackedResult)
            );
        }

        var untrackedPaths = untrackedResult.StandardOutput.Split(
            '\0',
            StringSplitOptions.RemoveEmptyEntries
        );

        if (untrackedPaths.FirstOrDefault(IsLossyDecoded) is { } lossyUntrackedPath)
        {
            return Failure(UnsupportedPathDiagnostic(lossyUntrackedPath));
        }

        Array.Sort(untrackedPaths, StringComparer.Ordinal);

        // P1.2-D-002: Git lists a nested repository or worktree as one entry that ends in '/',
        // not as its files. Its content cannot be observed, so it is refused before any entry
        // is read from disk or hashed; it is never left out. Naming the first such entry in
        // the order above keeps the result independent of the order of Git's output.
        if (untrackedPaths.FirstOrDefault(path => path.EndsWith('/')) is { } nestedPath)
        {
            return Failure(NestedRepositoryDiagnostic(nestedPath));
        }

        var untrackedParts = new List<string>(untrackedPaths.Length * 8);

        if (untrackedPaths.Length > 0)
        {
            var regularUntrackedPaths = new List<string>();
            var untrackedModes = new Dictionary<string, string>(StringComparer.Ordinal);
            var untrackedObjectIds = new Dictionary<string, string>(StringComparer.Ordinal);
            var untrackedKinds = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var untrackedPath in untrackedPaths)
            {
                var fullPath = Path.Combine(fileSystemTopLevel, untrackedPath);
                var linkTarget = new FileInfo(fullPath).LinkTarget;
                var regularMode = string.Empty;

                // F10: Git enumerated this path, but it may have vanished since.
                // F-2: any other failure to observe it fails closed (see the helper).
                string? observationFailure = null;

                if (linkTarget is null)
                {
                    observationFailure = ObserveUntrackedRegularFileMode(
                        fullPath,
                        untrackedPath,
                        out regularMode
                    );
                }

                if (observationFailure is not null)
                {
                    return Failure(observationFailure);
                }

                if (linkTarget is null)
                {
                    regularUntrackedPaths.Add(untrackedPath);
                    untrackedKinds[untrackedPath] = "regular";
                    untrackedModes[untrackedPath] = regularMode;

                    continue;
                }

                if (IsLossyDecoded(linkTarget))
                {
                    return Failure(UnsupportedPathDiagnostic(untrackedPath));
                }

                untrackedKinds[untrackedPath] = "symlink";
                untrackedModes[untrackedPath] = "120000";

                var symlinkHashResult = await RunRepositoryReadOnlyAsync(
                    startDirectory,
                    repository.TopLevel,
                    ["hash-object", "--stdin"],
                    StrictUtf8.GetBytes(linkTarget),
                    cancellationToken
                );

                if (!symlinkHashResult.Succeeded)
                {
                    return Failure(
                        CreateGitDiagnostic(
                            $"Unable to hash untracked symbolic link '{untrackedPath}'",
                            symlinkHashResult
                        )
                    );
                }

                if (
                    !GitObjectHasher.TryParseObjectIds(
                        symlinkHashResult.StandardOutput,
                        1,
                        out var symlinkObjectIds
                    )
                )
                {
                    return Failure(
                        $"Git returned invalid untracked symbolic-link object hash for '{untrackedPath}'."
                    );
                }

                untrackedObjectIds[untrackedPath] = symlinkObjectIds[0];
            }

            if (regularUntrackedPaths.Count > 0)
            {
                if (
                    !GitObjectHasher.TryEncodePaths(
                        regularUntrackedPaths,
                        out var pathInput,
                        out var pathDiagnostic
                    )
                )
                {
                    return Failure(pathDiagnostic);
                }

                var untrackedHashResult = await RunRepositoryReadOnlyAsync(
                    startDirectory,
                    repository.TopLevel,
                    ["hash-object", "--no-filters", "--stdin-paths"],
                    pathInput,
                    cancellationToken
                );

                if (!untrackedHashResult.Succeeded)
                {
                    return Failure(
                        CreateGitDiagnostic("Unable to hash untracked files", untrackedHashResult)
                    );
                }

                if (
                    !GitObjectHasher.TryParseObjectIds(
                        untrackedHashResult.StandardOutput,
                        regularUntrackedPaths.Count,
                        out var regularObjectIds
                    )
                )
                {
                    return Failure("Git returned invalid untracked object hashes.");
                }

                for (var index = 0; index < regularUntrackedPaths.Count; ++index)
                {
                    untrackedObjectIds[regularUntrackedPaths[index]] = regularObjectIds[index];
                }
            }

            foreach (var untrackedPath in untrackedPaths)
            {
                if (!untrackedKinds.TryGetValue(untrackedPath, out var untrackedKind))
                {
                    return Failure(
                        $"Unable to determine untracked entry kind for path '{untrackedPath}'."
                    );
                }

                if (!untrackedObjectIds.TryGetValue(untrackedPath, out var objectId))
                {
                    return Failure(
                        "Git did not provide a working-tree object hash "
                            + $"for untracked path '{untrackedPath}'."
                    );
                }

                if (!untrackedModes.TryGetValue(untrackedPath, out var untrackedMode))
                {
                    return Failure(
                        $"Unable to determine untracked entry mode for path '{untrackedPath}'."
                    );
                }

                untrackedParts.Add("path");
                untrackedParts.Add(untrackedPath);

                untrackedParts.Add("kind");
                untrackedParts.Add(untrackedKind);

                untrackedParts.Add("mode");
                untrackedParts.Add(untrackedMode);

                untrackedParts.Add("oid");
                untrackedParts.Add(objectId);
            }
        }

        var finalHeadResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["rev-parse", "--verify", "HEAD"],
            cancellationToken
        );

        if (!finalHeadResult.Succeeded)
        {
            return Failure(
                CreateGitDiagnostic(
                    "Unable to re-read HEAD after snapshot capture",
                    finalHeadResult
                )
            );
        }

        var finalIndexResult = await RunRepositoryReadOnlyAsync(
            startDirectory,
            repository.TopLevel,
            ["ls-files", "--stage", "-t", "-z"],
            cancellationToken
        );

        if (!finalIndexResult.Succeeded)
        {
            return Failure(
                CreateGitDiagnostic(
                    "Unable to re-read Git index after snapshot capture",
                    finalIndexResult
                )
            );
        }

        if (
            !string.Equals(
                headResult.StandardOutput,
                finalHeadResult.StandardOutput,
                StringComparison.Ordinal
            )
            || !string.Equals(
                indexResult.StandardOutput,
                finalIndexResult.StandardOutput,
                StringComparison.Ordinal
            )
        )
        {
            return Failure("Repository changed during snapshot capture.");
        }

        var untrackedFingerprint = CreateFingerprint(
            "codelaxy.snapshot.untracked.v3",
            untrackedParts.ToArray()
        );

        var headFingerprint = CreateFingerprint(
            "codelaxy.snapshot.head.v1",
            headResult.StandardOutput.Trim()
        );

        var indexFingerprint = CreateFingerprint(
            "codelaxy.snapshot.index.v2",
            canonicalIndexParts.ToArray()
        );

        var stagedFingerprint = CreateFingerprint(
            "codelaxy.snapshot.staged.v1",
            headFingerprint,
            indexFingerprint
        );

        var workingTreeFingerprint = CreateFingerprint(
            "codelaxy.snapshot.worktree.v1",
            trackedFingerprint,
            untrackedFingerprint
        );

        var snapshot = new Snapshot
        {
            SchemaVersion = SnapshotSchemaVersion,
            HeadFingerprint = headFingerprint,
            IndexFingerprint = indexFingerprint,
            WorkingTreeFingerprint = workingTreeFingerprint,
            StagedFingerprint = stagedFingerprint,
        };

        return new GitSnapshotBuildResult(snapshot, string.Empty);
    }

    private async Task<GitCommandResult> RunRepositoryReadOnlyAsync(
        string workingDirectory,
        string repositoryTopLevel,
        IEnumerable<string> commandArguments,
        CancellationToken cancellationToken
    )
    {
        var arguments = new List<string> { "-C", repositoryTopLevel };

        arguments.AddRange(commandArguments);

        return await _runner.RunReadOnlyAsync(
            workingDirectory,
            arguments,
            GitCommandTimeout,
            cancellationToken
        );
    }

    private async Task<GitCommandResult> RunRepositoryReadOnlyAsync(
        string workingDirectory,
        string repositoryTopLevel,
        IEnumerable<string> commandArguments,
        byte[] standardInput,
        CancellationToken cancellationToken
    )
    {
        var arguments = new List<string> { "-C", repositoryTopLevel };

        arguments.AddRange(commandArguments);

        return await _runner.RunReadOnlyAsync(
            workingDirectory,
            arguments,
            GitCommandTimeout,
            standardInput,
            cancellationToken
        );
    }

    // Thin delegates keep the BuildSingleObservationAsync call sites unchanged: calling
    // GitStagedBaseModes directly would add one coupled type to that method (CA1506).
    private static IReadOnlyDictionary<string, string> ParseStagedBaseModes(string rawDiff) =>
        GitStagedBaseModes.ParseStagedBaseModes(rawDiff);

    private static string? GetWindowsWorkingTreeRegularFileMode(
        string path,
        IReadOnlyList<GitIndexEntry> indexEntries,
        IReadOnlyDictionary<string, string> stagedBaseModes
    ) =>
        GitStagedBaseModes.GetWindowsWorkingTreeRegularFileMode(
            path,
            indexEntries,
            stagedBaseModes
        );

    private static string ResolveFileSystemTopLevel(string startDirectory, string rawCdup)
    {
        var relativeTopLevel = GitRepositoryDiscovery.RemoveGitLineTerminator(rawCdup);

        return Path.GetFullPath(Path.Combine(Path.GetFullPath(startDirectory), relativeTopLevel));
    }

    // Git output and .NET file names are decoded as UTF-8; invalid bytes become
    // U+FFFD, so distinct names can collapse into one string. Such a path (or
    // symlink target) cannot be observed faithfully, and neither can a genuine
    // U+FFFD, which is indistinguishable from it here.
    private static bool IsLossyDecoded(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value == '\uFFFD')
            {
                return true;
            }
        }

        return false;
    }

    private static string UnsupportedPathDiagnostic(string path) =>
        $"Path '{path}' is not valid UTF-8, contains invalid UTF-16, or contains U+FFFD; "
        + "such paths are not supported for exact observation.";

    private static string NestedRepositoryDiagnostic(string path) =>
        $"Git treats '{path.TrimEnd('/')}' as a nested repository or worktree inside the observed "
        + "working tree; its content cannot be observed, so no Snapshot was produced.";

    private static string ReplacedTrackedPathDiagnostic(string path) =>
        $"Tracked path '{path}' is a directory that contains '.git' in the observed working tree; "
        + "its content cannot be observed reliably, so no Snapshot was produced.";

    private static GitSnapshotBuildResult Failure(string diagnostic)
    {
        if (string.IsNullOrWhiteSpace(diagnostic))
        {
            diagnostic = "Git repository state could not be observed.";
        }

        return new GitSnapshotBuildResult(null, diagnostic);
    }

    private static string CreateGitDiagnostic(string prefix, GitCommandResult result)
    {
        var detail = result.StandardError.Trim();

        return string.IsNullOrWhiteSpace(detail) ? prefix : $"{prefix}: {detail}";
    }

    private static string CreateFingerprint(string domain, params string[] parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        AppendHashPart(hash, domain);

        foreach (var part in parts)
        {
            AppendHashPart(hash, part);
        }

        var digest = hash.GetHashAndReset();

        return $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    private static void AppendHashPart(IncrementalHash hash, string value)
    {
        var bytes = StrictUtf8.GetBytes(value);

        Span<byte> length = stackalloc byte[sizeof(int)];

        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);

        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    // Reads the mode of an untracked regular file that Git has just listed.
    // Returns null on success, otherwise the failure diagnostic: a path that no
    // longer exists is a repository change (F10); any other I/O failure, for example
    // a file named NUL on Windows (F-2), is reported with the path instead of
    // escaping BuildAsync.
    private static string? ObserveUntrackedRegularFileMode(
        string fullPath,
        string untrackedPath,
        out string mode
    )
    {
        mode = string.Empty;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Windows has no executable bit, but existence must still be proven.
                _ = File.GetAttributes(fullPath);
                mode = "100644";

                return null;
            }

            var unixMode = File.GetUnixFileMode(fullPath);
            mode = (unixMode & UnixFileMode.UserExecute) != UnixFileMode.None ? "100755" : "100644";

            return null;
        }
        catch (Exception exception)
            when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return "Repository changed during snapshot capture.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"Unable to observe untracked path '{untrackedPath}': {exception.Message}";
        }
    }
}
