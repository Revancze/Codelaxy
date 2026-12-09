namespace Codelaxy.Tests;

// What BuildAsync refuses, and what lies outside the observed scope (P1.2-D-002, P1.2-D-005).
public sealed class GitSnapshotObservedScopeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_RefusesTrackedGitlink(bool initialized)
    {
        using var area = new GitSnapshotTestArea();
        var source = await area.CreateRepositoryAsync("source");
        var repository = await area.CreateRepositoryAsync("repository");

        await area.GitAsync(
            repository,
            "-c",
            "protocol.file.allow=always",
            "submodule",
            "--quiet",
            "add",
            "--",
            source.Replace('\\', '/'),
            "sub"
        );
        await area.CommitAllAsync(repository, "submodule");

        if (!initialized)
        {
            await area.GitAsync(repository, "submodule", "--quiet", "deinit", "-f", "sub");
        }

        Assert.StartsWith(
            "160000 ",
            await area.GitAsync(repository, "ls-files", "--stage", "sub"),
            StringComparison.Ordinal
        );
        Assert.Equal(initialized, File.Exists(Path.Combine(repository, "sub", "tracked.txt")));

        Assert.Equal(
            "Tracked gitlink 'sub' is not yet supported for exact working-tree observation.",
            await area.RefusalAsync(repository)
        );
    }

    [LinuxOnlyFact]
    public async Task BuildAsync_RefusesTrackedSymbolicLinkWithInvalidUtf8TargetOnLinux()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");

        // Git itself writes the link, so its target is exactly these bytes.
        var target = await area.WriteObjectAsync(repository, "blob", [(byte)'t', 0xFF]);
        await area.GitAsync(
            repository,
            "update-index",
            "--add",
            "--cacheinfo",
            $"120000,{target},link"
        );
        await area.GitAsync(repository, "checkout-index", "-u", "link");
        Assert.Equal("t�", new FileInfo(Path.Combine(repository, "link")).LinkTarget);
        Assert.Equal("", await area.GitAsync(repository, "diff-files", "--name-only"));

        Assert.Equal(
            "Path 'link' is not valid UTF-8, contains invalid UTF-16, or contains U+FFFD; "
                + "such paths are not supported for exact observation.",
            await area.RefusalAsync(repository)
        );
    }

    [Fact]
    public async Task BuildAsync_LeavesOutNestedRepositoryIgnoredByGitignore()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryIgnoringNestedAsync(area);
        var before = await area.SnapshotAsync(repository);

        await area.CreateRepositoryAsync(Path.Combine("repository", "nested"));
        Assert.True(Directory.Exists(Path.Combine(repository, "nested", ".git")));
        await AssertHiddenOnlyByIgnoreRulesAsync(area, repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(before, await area.SnapshotAsync(repository)));
    }

    [Fact]
    public async Task BuildAsync_LeavesOutNestedWorktreeIgnoredByGitignore()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryIgnoringNestedAsync(area);
        var before = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "worktree", "add", "-q", "-b", "linked", "nested");
        Assert.True(File.Exists(Path.Combine(repository, "nested", ".git")));
        await AssertHiddenOnlyByIgnoreRulesAsync(area, repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(before, await area.SnapshotAsync(repository)));
    }

    private static async Task<string> CreateRepositoryIgnoringNestedAsync(GitSnapshotTestArea area)
    {
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "/nested/\n");
        await area.CommitAllAsync(repository, "ignore");

        return repository;
    }

    // Without the .gitignore of the project Git would list the nested directory.
    private static async Task AssertHiddenOnlyByIgnoreRulesAsync(
        GitSnapshotTestArea area,
        string repository
    )
    {
        Assert.Equal("nested/\0", await area.GitAsync(repository, "ls-files", "--others", "-z"));
        Assert.Equal("", await area.GitAsync(repository, "status", "--porcelain"));
    }
}
