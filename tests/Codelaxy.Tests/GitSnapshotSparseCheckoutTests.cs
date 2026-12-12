using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Codelaxy.Git;

namespace Codelaxy.Tests;

// Decision of the maintainer of 2026-12-07: a sparse checkout, with or without a sparse index, is
// observed like paths that carry the skip-worktree flag. A tracked file that is not on disk is
// "unmaterialized" when its path carries the flag and "missing" when it does not.
//
// Every repository holds tracked.txt, in/a.txt, out/b.txt and out/deep/c.txt; "out" is what the
// sparse states leave out. With a sparse index on disk, a file under "out" makes Git expand the
// index and print an advice on standard error (Git 2.46 and later). BuildAsync turns that advice
// off for its listing, so the observer's configuration does not decide whether a Snapshot exists.
public sealed class GitSnapshotSparseCheckoutTests
{
    private const string Manual = "manual";
    private const string Cone = "cone";
    private const string NonCone = "non-cone";
    private const string SparseIndex = "sparse index";
    private const string Leftover = "leftover sparse index";

    private const string AdviceKey = "advice.sparseIndexExpanded";

    private static readonly string[] AdviceOn = ["-c", AdviceKey + "=true"];

    [Fact]
    public async Task BuildAsync_SkipWorktreeFlagOfFileOnDiskDoesNotChangeIdentity()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var before = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "update-index", "--skip-worktree", "out/b.txt");
        Assert.Equal(
            "S out/b.txt\n",
            await area.GitAsync(repository, "ls-files", "-t", "out/b.txt")
        );
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(before, after));
    }

    [Fact]
    public async Task BuildAsync_DistinguishesUnmaterializedFromMissingFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var present = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "update-index", "--skip-worktree", "out/b.txt");
        File.Delete(Path.Combine(repository, "out", "b.txt"));
        Assert.Equal(
            "S out/b.txt\n",
            await area.GitAsync(repository, "ls-files", "-t", "out/b.txt")
        );
        var unmaterialized = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "update-index", "--no-skip-worktree", "out/b.txt");
        Assert.Equal(
            "H out/b.txt\n",
            await area.GitAsync(repository, "ls-files", "-t", "out/b.txt")
        );
        var missing = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(present, unmaterialized));
        Assert.Equal("W", GitSnapshotTestArea.Changed(present, missing));
        Assert.Equal("W", GitSnapshotTestArea.Changed(unmaterialized, missing));
    }

    [Fact]
    public async Task BuildAsync_SeveralSkipWorktreePathsChangeOnlyWorkingTreeIdentity()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var full = await area.SnapshotAsync(repository);

        await LeaveOutAsync(area, repository, Manual);
        var leftOut = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(full, leftOut));
    }

    [Theory]
    [InlineData(Cone)]
    [InlineData(NonCone)]
    [InlineData(SparseIndex)]
    public async Task BuildAsync_SparseCheckoutHasSameIdentityAsSkipWorktreePaths(string kind)
    {
        using var area = new GitSnapshotTestArea();
        var sparse = await CreateRepositoryAsync(area, "sparse");
        var manual = await CreateRepositoryAsync(area, "manual");
        await LeaveOutAsync(area, sparse, kind);
        await LeaveOutAsync(area, manual, Manual);

        var first = await area.SnapshotAsync(sparse);
        var second = await area.SnapshotAsync(manual);

        Assert.Equal("", GitSnapshotTestArea.Changed(first, second));
    }

    // The states in which Git prints the advice. The same state without a sparse index gives the
    // expected identity; the advice is left at its default, turned on and turned off in turn.
    [Theory]
    [InlineData(SparseIndex, Cone, "out/new.txt", "new\n")]
    [InlineData(SparseIndex, Cone, "out/b.txt", "out/b.txt\n")]
    [InlineData(SparseIndex, Cone, "out/b.txt", "different\n")]
    [InlineData(Leftover, Manual, null, null)]
    [InlineData(Leftover, Manual, "out/new.txt", "new\n")]
    public async Task BuildAsync_AdviceAboutSparseIndexDoesNotPreventSnapshot(
        string kind,
        string sameStateWithFullIndex,
        string? path,
        string? content
    )
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var reference = await CreateRepositoryAsync(area, "reference");
        await LeaveOutAsync(area, repository, kind);
        await LeaveOutAsync(area, reference, sameStateWithFullIndex);

        if (path is not null)
        {
            await GitSnapshotTestArea.WriteAsync(repository, path, content!);
            await GitSnapshotTestArea.WriteAsync(reference, path, content!);
        }

        // Positive control: with the advice turned on explicitly, so that the user's own Git
        // configuration cannot hide it, Git's listing writes to standard error.
        var listing = await ListUntrackedAsync(area, repository, AdviceOn);
        Assert.True(listing.Succeeded, listing.StandardError);
        Assert.NotEqual("", listing.StandardError);
        Assert.Equal("", (await ListUntrackedAsync(area, reference, AdviceOn)).StandardError);

        var expected = await area.SnapshotAsync(reference);
        var byDefault = await area.SnapshotAsync(repository);
        await area.GitAsync(repository, "config", "--local", AdviceKey, "true");
        var turnedOn = await area.SnapshotAsync(repository);
        await area.GitAsync(repository, "config", "--local", AdviceKey, "false");
        var turnedOff = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(expected, byDefault));
        Assert.Equal("", GitSnapshotTestArea.Changed(expected, turnedOn));
        Assert.Equal("", GitSnapshotTestArea.Changed(expected, turnedOff));
    }

    [Fact]
    public async Task BuildAsync_LeavesSparseIndexAndConfigurationUnchanged()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        await LeaveOutAsync(area, repository, SparseIndex);
        await GitSnapshotTestArea.WriteAsync(repository, "out/new.txt", "new\n");
        var index = await ReadIndexAsync(repository);
        var configuration = await ReadConfigurationAsync();

        await area.SnapshotAsync(repository);

        Assert.Equal(index, await ReadIndexAsync(repository));
        Assert.True(IsSparse(index));

        // Compared without being printed: the configuration can hold private data.
        Assert.True(
            string.Equals(configuration, await ReadConfigurationAsync(), StringComparison.Ordinal),
            "BuildAsync changed the Git configuration."
        );

        Task<string> ReadConfigurationAsync() =>
            area.GitAsync(repository, "config", "--list", "--show-origin", "-z");
    }

    // The advice is silent, a real failure of the listing is not (P1.2-CR-003).
    [LinuxUnprivilegedTheory]
    [InlineData(UnixFileMode.None)]
    [SupportedOSPlatform("linux")]
    public async Task BuildAsync_RefusesUnreadableDirectoryUnderSparseIndexOnLinux(
        UnixFileMode mode
    )
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var locked = await CreateLockedDirectoryStateAsync(area, repository);
        File.SetUnixFileMode(locked, mode);

        try
        {
            await AssertRefusedForDirectoryAloneAsync(area, repository);
        }
        finally
        {
            // Restore the permissions, or the directory cannot be deleted.
            File.SetUnixFileMode(
                locked,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            );
        }
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public async Task BuildAsync_RefusesUnreadableDirectoryUnderSparseIndexOnWindows()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryAsync(area, "repository");
        var locked = new DirectoryInfo(await CreateLockedDirectoryStateAsync(area, repository));
        var denyListing = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.ListDirectory,
            AccessControlType.Deny
        );
        var security = locked.GetAccessControl();
        security.AddAccessRule(denyListing);
        locked.SetAccessControl(security);

        try
        {
            await AssertRefusedForDirectoryAloneAsync(area, repository);
        }
        finally
        {
            // Remove the deny entry, or the directory cannot be deleted.
            security.RemoveAccessRule(denyListing);
            locked.SetAccessControl(security);
        }
    }

    private static async Task<string> CreateRepositoryAsync(GitSnapshotTestArea area, string name)
    {
        var repository = await area.CreateRepositoryAsync(name);

        foreach (var path in (string[])["in/a.txt", "out/b.txt", "out/deep/c.txt"])
        {
            await GitSnapshotTestArea.WriteAsync(repository, path, path + "\n");
        }

        await area.CommitAllAsync(repository, "files");

        return repository;
    }

    // Takes "out" off the disk and proves the state: both paths carry the flag, and the index on
    // disk is sparse exactly for the two kinds that say so.
    private static async Task LeaveOutAsync(
        GitSnapshotTestArea area,
        string repository,
        string kind
    )
    {
        switch (kind)
        {
            case Manual:
                await area.GitAsync(
                    repository,
                    "update-index",
                    "--skip-worktree",
                    "out/b.txt",
                    "out/deep/c.txt"
                );
                Directory.Delete(Path.Combine(repository, "out"), recursive: true);
                break;
            case Cone:
                await area.GitAsync(
                    repository,
                    "sparse-checkout",
                    "set",
                    "--cone",
                    "--no-sparse-index",
                    "in"
                );
                break;
            case NonCone:
                await area.GitAsync(
                    repository,
                    "sparse-checkout",
                    "set",
                    "--no-cone",
                    "--no-sparse-index",
                    "/*",
                    "!/out/"
                );
                break;
            default:
                await area.GitAsync(
                    repository,
                    "sparse-checkout",
                    "set",
                    "--cone",
                    "--sparse-index",
                    "in"
                );
                break;
        }

        Assert.False(Directory.Exists(Path.Combine(repository, "out")));
        Assert.Equal(
            "S out/b.txt\nS out/deep/c.txt\n",
            await area.GitAsync(repository, "ls-files", "-t", "out")
        );

        if (kind == Leftover)
        {
            // `git sparse-checkout disable` would expand the index; changing the key by hand
            // leaves it sparse.
            await area.GitAsync(repository, "config", "--worktree", "core.sparseCheckout", "false");
            Assert.Equal(
                "false\n",
                await area.GitAsync(repository, "config", "--get", "core.sparseCheckout")
            );
        }

        Assert.Equal(kind is SparseIndex or Leftover, IsSparse(await ReadIndexAsync(repository)));
    }

    private static Task<byte[]> ReadIndexAsync(string repository) =>
        File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"));

    // "sdir" is the signature of the index extension that allows entries for whole directories.
    private static bool IsSparse(byte[] index) => index.AsSpan().IndexOf("sdir"u8) >= 0;

    // The listing as BuildAsync asks for it, with more options of Git in front if given.
    private static Task<GitCommandResult> ListUntrackedAsync(
        GitSnapshotTestArea area,
        string repository,
        params string[] options
    ) =>
        area.RunAsync(
            repository,
            [.. options, "ls-files", "--others", "--exclude-per-directory=.gitignore", "-z"]
        );

    // A sparse index, a file that makes Git expand it, and the directory the test then locks.
    private static async Task<string> CreateLockedDirectoryStateAsync(
        GitSnapshotTestArea area,
        string repository
    )
    {
        await LeaveOutAsync(area, repository, SparseIndex);
        await GitSnapshotTestArea.WriteAsync(repository, "out/new.txt", "new\n");
        await GitSnapshotTestArea.WriteAsync(repository, "in/locked/entry.txt", "entry\n");

        return Path.Combine(repository, "in", "locked");
    }

    // Git's own text is not pinned, it can be localized: the diagnostic must hold exactly what Git
    // writes about the directory when only the advice is turned off.
    private static async Task AssertRefusedForDirectoryAloneAsync(
        GitSnapshotTestArea area,
        string repository
    )
    {
        var both = await ListUntrackedAsync(area, repository, AdviceOn);
        var warning = await ListUntrackedAsync(area, repository, "-c", AdviceKey + "=false");
        Assert.True(both.Succeeded);
        Assert.True(warning.Succeeded);
        Assert.Contains("in/locked", warning.StandardError, StringComparison.Ordinal);
        Assert.True(
            both.StandardError.Length > warning.StandardError.Length,
            "Precondition failed: Git did not print the advice."
        );

        Assert.Equal(
            "Unable to enumerate untracked files: " + warning.StandardError.Trim(),
            await area.RefusalAsync(repository)
        );
    }
}
