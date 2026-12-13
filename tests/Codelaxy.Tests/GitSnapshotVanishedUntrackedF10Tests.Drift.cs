using System.Text;
using Codelaxy.Contracts;
using Codelaxy.Git;

namespace Codelaxy.Tests;

// P1.2 R-003: the repository changes between the two observations of BuildAsync.
// The proxy (drift modes, tests/Codelaxy.F10GitProxy/DriftProxy.cs) changes it once,
// right before the second observation starts, after a complete first observation.
// Each observation on its own is consistent, so only the comparison of the two
// observations can notice the change; the test runs on every system.
//   drift-worktree: content of a tracked file                  -> working tree (W)
//   drift-index:    `git add` of a file changed before the run -> index, staged (I, S)
//   drift-head:     `git commit --allow-empty`                 -> HEAD, staged (H, S)
public sealed partial class GitSnapshotVanishedUntrackedF10Tests
{
    private const string DriftVictimName = "victim.txt";

    [Theory]
    [InlineData("drift-worktree")]
    [InlineData("drift-index")]
    [InlineData("drift-head")]
    public async Task BuildAsync_ReturnsDiagnosticWhenRepositoryChangesBetweenObservations(
        string mode
    )
    {
        var root = CreateTestRoot();
        var repositoryPath = Path.Combine(root, "repository");
        var proxyDirectory = Path.Combine(root, "proxy");

        try
        {
            var realGit = new GitProcessRunner();
            await InitializeRepositoryAsync(realGit, repositoryPath);

            var victimPath = await CreateTrackedVictimAsync(
                realGit,
                repositoryPath,
                DriftVictimName,
                symlink: false
            );

            if (mode == "drift-index")
            {
                // Changed before the first observation, so `git add` changes only the index.
                await File.WriteAllTextAsync(victimPath, "R-003 staged later\n");
            }

            var before = await new GitSnapshotBuilder(realGit).BuildAsync(repositoryPath);
            Assert.True(before.Succeeded, before.Diagnostic);

            await DeployProxyAsync(realGit, proxyDirectory, DriftVictimName);
            var proxyExecutable = await ArmProxyModeAsync(proxyDirectory, mode);
            var builder = new GitSnapshotBuilder(new GitProcessRunner(proxyExecutable));

            GitSnapshotBuildResult? observed = null;
            var exception = await Record.ExceptionAsync(async () =>
            {
                observed = await builder.BuildAsync(repositoryPath);
            });

            // Prove the proxy changed the repository, and only the intended parts.
            var hitPath = Path.Combine(proxyDirectory, "f10-hit.bin");
            Assert.True(
                File.Exists(hitPath),
                "The proxy did not change the repository. " + observed?.Diagnostic
            );
            Assert.Equal(
                mode + "\n",
                Encoding.UTF8.GetString(await File.ReadAllBytesAsync(hitPath))
            );

            var after = await new GitSnapshotBuilder(realGit).BuildAsync(repositoryPath);
            Assert.True(after.Succeeded, after.Diagnostic);
            AssertDriftChangedOnly(mode, before.Snapshot!, after.Snapshot!);

            Assert.Null(exception);
            Assert.NotNull(observed);
            Assert.False(observed.Succeeded);
            Assert.Null(observed.Snapshot);
            Assert.Equal("Repository changed during snapshot capture.", observed.Diagnostic);
        }
        finally
        {
            DeleteTestDirectory(root);
        }
    }

    [Theory]
    [InlineData("drift-worktree")]
    [InlineData("drift-index")]
    [InlineData("drift-head")]
    public async Task Proxy_RefusesToTouchForeignRepositoryInDriftModes(string mode)
    {
        var root = CreateTestRoot();
        var proxyDirectory = Path.Combine(root, "proxy");
        var foreignRepository = Path.Combine(root, "foreign-repository");

        try
        {
            var realGit = new GitProcessRunner();
            await InitializeRepositoryAsync(realGit, foreignRepository);

            var foreignVictim = await CreateTrackedVictimAsync(
                realGit,
                foreignRepository,
                DriftVictimName,
                symlink: false
            );
            await File.WriteAllTextAsync(foreignVictim, "must stay unstaged\n");

            var before = await new GitSnapshotBuilder(realGit).BuildAsync(foreignRepository);
            Assert.True(before.Succeeded, before.Diagnostic);

            await DeployProxyAsync(realGit, proxyDirectory, DriftVictimName);
            var proxyExecutable = await ArmProxyModeAsync(proxyDirectory, mode);

            // As if the first observation had already passed: the next probe would act.
            await File.WriteAllBytesAsync(Path.Combine(proxyDirectory, "f10-drift-seen.bin"), []);

            var result = await new GitProcessRunner(proxyExecutable).RunReadOnlyAsync(
                foreignRepository,
                ["rev-parse", "--is-inside-work-tree"],
                TimeSpan.FromMinutes(2),
                CancellationToken.None
            );

            Assert.False(result.Succeeded);
            Assert.Contains(
                "F10 repository mismatch",
                result.StandardError,
                StringComparison.Ordinal
            );
            Assert.False(File.Exists(Path.Combine(proxyDirectory, "f10-hit.bin")));

            var after = await new GitSnapshotBuilder(realGit).BuildAsync(foreignRepository);
            Assert.True(after.Succeeded, after.Diagnostic);
            Assert.Equal(before.Snapshot!.HeadFingerprint, after.Snapshot!.HeadFingerprint);
            Assert.Equal(before.Snapshot.IndexFingerprint, after.Snapshot.IndexFingerprint);
            Assert.Equal(
                before.Snapshot.WorkingTreeFingerprint,
                after.Snapshot.WorkingTreeFingerprint
            );
        }
        finally
        {
            DeleteTestDirectory(root);
        }
    }

    [Theory]
    [InlineData("victim-outside")]
    [InlineData("victim-in-directory")]
    [InlineData("relative-git")]
    [InlineData("extra-line")]
    public async Task Proxy_RejectsInvalidDriftConfiguration(string defect)
    {
        var root = CreateTestRoot();
        var proxyDirectory = Path.Combine(root, "proxy");
        var repositoryPath = Path.Combine(root, "repository");

        try
        {
            var realGit = new GitProcessRunner();
            await InitializeRepositoryAsync(realGit, repositoryPath);

            await DeployProxyAsync(realGit, proxyDirectory, DriftVictimName);
            var configurationPath = Path.Combine(proxyDirectory, "f10-git-proxy.conf");
            var realGitPath = (await File.ReadAllLinesAsync(configurationPath))[0];

            string[] configuration = defect switch
            {
                "victim-outside" => [realGitPath, "../victim.txt", "drift-worktree"],
                "victim-in-directory" => [realGitPath, "sub/victim.txt", "drift-worktree"],
                "relative-git" => ["git", DriftVictimName, "drift-head"],
                _ => [realGitPath, DriftVictimName, "drift-index", "drift-index"],
            };
            await File.WriteAllLinesAsync(configurationPath, configuration);

            var proxyExecutable = Path.Combine(
                proxyDirectory,
                OperatingSystem.IsWindows() ? "Codelaxy.F10GitProxy.exe" : "Codelaxy.F10GitProxy"
            );

            var result = await new GitProcessRunner(proxyExecutable).RunReadOnlyAsync(
                repositoryPath,
                ["rev-parse", "--is-inside-work-tree"],
                TimeSpan.FromMinutes(2),
                CancellationToken.None
            );

            Assert.False(result.Succeeded);
            Assert.Contains(
                "Invalid F10 Git proxy configuration",
                result.StandardError,
                StringComparison.Ordinal
            );
            Assert.False(File.Exists(Path.Combine(proxyDirectory, "f10-drift-seen.bin")));
            Assert.False(File.Exists(Path.Combine(proxyDirectory, "f10-hit.bin")));
        }
        finally
        {
            DeleteTestDirectory(root);
        }
    }

    // The proxy's change must reach exactly the fingerprints its case names, so each
    // case is caught only by its own comparisons (B-D4).
    private static void AssertDriftChangedOnly(string mode, Snapshot before, Snapshot after)
    {
        var head = mode == "drift-head";
        var index = mode == "drift-index";
        var workTree = mode == "drift-worktree";

        Assert.Equal(head, before.HeadFingerprint != after.HeadFingerprint);
        Assert.Equal(index, before.IndexFingerprint != after.IndexFingerprint);
        Assert.Equal(workTree, before.WorkingTreeFingerprint != after.WorkingTreeFingerprint);
        Assert.Equal(head || index, before.StagedFingerprint != after.StagedFingerprint);
    }
}
