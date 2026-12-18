using System.Diagnostics;
using System.Globalization;
using Codelaxy.Git;

namespace Codelaxy.Tests;

// A tracked file behind a junction or mount point on its path is in Git's index and on disk for
// Git, which follows the junction as a directory. Its content cannot be observed exactly, so it
// is refused with a diagnostic that names the tracked path and the junction; it is never reported
// as missing. A symbolic link on the path is not followed, as Git does not follow it. Untracked
// files behind a junction are listed by Git one by one and count in W.
public sealed class GitSnapshotJunctionPathTests
{
    // T1, T2, T3: a junction to a directory outside the tree, two levels up, deeper in the
    // tree, and to a directory inside the tree.
    [WindowsOnlyTheory]
    [InlineData("dir/file.txt", "dir", false)]
    [InlineData("a/b/file.txt", "a", false)]
    [InlineData("top/dir/file.txt", "top/dir", false)]
    [InlineData("dir/file.txt", "dir", true)]
    public async Task BuildAsync_RefusesTrackedPathBehindJunction(
        string trackedPath,
        string junctionPath,
        bool targetInsideTree
    )
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var target = await ReplaceWithJunctionAsync(
            area,
            repository,
            trackedPath,
            junctionPath,
            targetInsideTree
        );

        try
        {
            await AssertGitSeesEditBehindJunctionAsync(
                area,
                repository,
                trackedPath,
                junctionPath,
                target
            );
            Assert.Equal(
                JunctionDiagnostic(trackedPath, junctionPath),
                await area.RefusalAsync(repository)
            );
        }
        finally
        {
            Directory.Delete(Native(repository, junctionPath));
        }
    }

    // T4: the skip-worktree bit does not hide a junction on the path; the file is on disk.
    [WindowsOnlyFact]
    public async Task BuildAsync_RefusesSkipWorktreePathBehindJunction()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var target = await ReplaceWithJunctionAsync(
            area,
            repository,
            "dir/file.txt",
            "dir",
            targetInsideTree: false
        );

        try
        {
            await area.GitAsync(repository, "update-index", "--skip-worktree", "dir/file.txt");
            Assert.Contains(
                "S dir/file.txt\n",
                await area.GitAsync(repository, "ls-files", "-v"),
                StringComparison.Ordinal
            );
            Assert.True(File.Exists(Path.Combine(repository, "dir", "file.txt")));
            Assert.Equal(WindowsReparseTag.MountPoint, ReadTag(repository, "dir"));

            Assert.Equal(
                JunctionDiagnostic("dir/file.txt", "dir"),
                await area.RefusalAsync(repository)
            );
        }
        finally
        {
            Directory.Delete(Path.Combine(repository, "dir"));
        }

        Assert.True(Directory.Exists(target));
    }

    // T5: a junction whose target does not exist. Tracked paths are observed before Git lists
    // untracked files, so the junction is named; Git's warning on that listing, which refused
    // the case before, is not reached.
    [WindowsOnlyFact]
    public async Task BuildAsync_RefusesTrackedPathBehindJunctionWithoutTarget()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var target = await ReplaceWithJunctionAsync(
            area,
            repository,
            "dir/file.txt",
            "dir",
            targetInsideTree: false
        );
        RemoveDirectory(target);

        try
        {
            Assert.Equal(WindowsReparseTag.MountPoint, ReadTag(repository, "dir"));
            var listing = await area.RunAsync(repository, "ls-files", "--others", "-z");
            Assert.NotEqual("", listing.StandardError);

            Assert.Equal(
                JunctionDiagnostic("dir/file.txt", "dir"),
                await area.RefusalAsync(repository)
            );
        }
        finally
        {
            Directory.Delete(Path.Combine(repository, "dir"));
        }
    }

    // T6: a symbolic link on the path is not followed, as before.
    [WindowsSymbolicLinkFact]
    public async Task BuildAsync_ObservesTrackedPathBehindSymbolicLinkAsMissingOnWindows()
    {
        await AssertSymbolicLinkOnPathIsNotFollowedAsync(WindowsReparseTag.SymbolicLink);
    }

    // T7.
    [LinuxOnlyFact]
    public async Task BuildAsync_ObservesTrackedPathBehindSymbolicLinkAsMissingOnLinux()
    {
        await AssertSymbolicLinkOnPathIsNotFollowedAsync(expectedTag: null);
    }

    // T8: untracked files behind a junction are listed by Git one by one and count in W.
    [WindowsOnlyFact]
    public async Task BuildAsync_CountsUntrackedFileBehindJunction()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var target = Path.Combine(area.Root, "outside");
        await GitSnapshotTestArea.WriteAsync(target, "new.txt", "new\n");
        var junction = Path.Combine(repository, "link");
        CreateJunction(junction, target);

        try
        {
            Assert.Equal(WindowsReparseTag.MountPoint, ReadTag(repository, "link"));
            Assert.Equal(
                "link/new.txt\0",
                await area.GitAsync(repository, "ls-files", "--others", "-z")
            );

            var before = await area.SnapshotAsync(repository);
            await GitSnapshotTestArea.WriteAsync(target, "new.txt", "edited\n");
            var after = await area.SnapshotAsync(repository);

            Assert.Equal("W", GitSnapshotTestArea.Changed(before, after));
        }
        finally
        {
            Directory.Delete(junction);
        }
    }

    // T10: neither the repository, the junction nor its target changes.
    [WindowsOnlyFact]
    public async Task BuildAsync_LeavesRepositoryJunctionAndTargetUnchangedWhenRefusing()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var target = await ReplaceWithJunctionAsync(
            area,
            repository,
            "dir/file.txt",
            "dir",
            targetInsideTree: false
        );
        var junction = Path.Combine(repository, "dir");

        try
        {
            var before = await ReadStateAsync();
            Assert.Equal(
                JunctionDiagnostic("dir/file.txt", "dir"),
                await area.RefusalAsync(repository)
            );
            var after = await ReadStateAsync();

            Assert.Equal(before, after);
        }
        finally
        {
            Directory.Delete(junction);
        }

        async Task<string> ReadStateAsync() =>
            string.Join(
                "\n",
                await area.GitAsync(repository, "status", "--porcelain=v1", "-z"),
                await area.GitAsync(repository, "ls-files", "-s", "-z"),
                await area.GitAsync(repository, "rev-parse", "HEAD"),
                Convert.ToHexString(
                    await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"))
                ),
                ReadTag(repository, "dir")?.ToString("X8", CultureInfo.InvariantCulture)
                    ?? "no tag",
                new DirectoryInfo(junction).LinkTarget ?? "no target",
                await File.ReadAllTextAsync(Path.Combine(target, "file.txt"))
            );
    }

    private static string JunctionDiagnostic(string trackedPath, string junctionPath) =>
        $"Tracked path '{trackedPath}' lies behind the junction or mount point '{junctionPath}'; "
        + "the content behind it cannot be observed exactly, so no Snapshot was produced.";

    // Commits the tracked file, then moves the directory at junctionPath to a target and puts a
    // junction to it in its place. The content behind the junction is the committed content.
    private static async Task<string> ReplaceWithJunctionAsync(
        GitSnapshotTestArea area,
        string repository,
        string trackedPath,
        string junctionPath,
        bool targetInsideTree
    )
    {
        await GitSnapshotTestArea.WriteAsync(repository, trackedPath, "behind\n");
        await area.CommitAllAsync(repository, "tracked behind the junction");

        var directory = Native(repository, junctionPath);
        var target = targetInsideTree
            ? Path.Combine(repository, "real")
            : Path.Combine(area.Root, "outside");

        Directory.Move(directory, target);
        CreateJunction(directory, target);

        if (targetInsideTree)
        {
            await area.CommitAllAsync(repository, "the target inside the tree is tracked");
        }

        return target;
    }

    private static async Task AssertGitSeesEditBehindJunctionAsync(
        GitSnapshotTestArea area,
        string repository,
        string trackedPath,
        string junctionPath,
        string target
    )
    {
        Assert.Equal(WindowsReparseTag.MountPoint, ReadTag(repository, junctionPath));
        Assert.Equal("", await area.GitAsync(repository, "status", "--porcelain", "-z"));

        var behind = trackedPath[(junctionPath.Length + 1)..];
        await GitSnapshotTestArea.WriteAsync(target, behind, "edited behind\n");

        Assert.Contains(
            $" M {trackedPath}\0",
            await area.GitAsync(repository, "status", "--porcelain", "-z"),
            StringComparison.Ordinal
        );
    }

    // The tracked file behind the link is missing for Git and for BuildAsync, so an edit behind
    // the link changes no fingerprint.
    private static async Task AssertSymbolicLinkOnPathIsNotFollowedAsync(uint? expectedTag)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "dir/file.txt", "behind\n");
        await area.CommitAllAsync(repository, "tracked behind the link");

        var link = Path.Combine(repository, "dir");
        var target = Path.Combine(area.Root, "outside");
        Directory.Move(link, target);
        Directory.CreateSymbolicLink(link, target);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(expectedTag, ReadTag(repository, "dir"));
            }

            Assert.Contains(
                " D dir/file.txt\0",
                await area.GitAsync(repository, "status", "--porcelain", "-z"),
                StringComparison.Ordinal
            );

            var before = await area.SnapshotAsync(repository);
            await GitSnapshotTestArea.WriteAsync(target, "file.txt", "edited behind\n");
            var after = await area.SnapshotAsync(repository);

            Assert.Equal("", GitSnapshotTestArea.Changed(before, after));
        }
        finally
        {
            new DirectoryInfo(link).Delete();
        }
    }

    private static uint? ReadTag(string repository, string relativePath) =>
        WindowsReparseTag.TryRead(Native(repository, relativePath));

    // cmd.exe takes a "/" in a path for a switch.
    private static string Native(string repository, string relativePath) =>
        Path.Combine(repository, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static void RemoveDirectory(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, recursive: true);
    }

    internal static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(
            new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }
        )!;
        process.WaitForExit();

        Assert.Equal(0, process.ExitCode);
    }
}
