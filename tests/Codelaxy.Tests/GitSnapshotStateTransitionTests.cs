namespace Codelaxy.Tests;

// Transitions of docs/snapshot-test-matrix.md: which of the fingerprints H, I, S and W a change
// moves. Every test first proves that the change it names really happened.
public sealed class GitSnapshotStateTransitionTests
{
    private static readonly DateTime Touched = new(2017, 7, 14, 2, 40, 0, DateTimeKind.Utc);

    [Fact]
    public async Task BuildAsync_CountsEmptyUntrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var none = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "empty.txt", "");
        Assert.Equal(
            "?? empty.txt\0",
            await area.GitAsync(repository, "status", "--porcelain", "-z")
        );
        var empty = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "empty.txt", "x");
        var content = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(none, empty));
        Assert.Equal("W", GitSnapshotTestArea.Changed(empty, content));
    }

    [Fact]
    public async Task BuildAsync_IgnoresEmptyDirectories()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var before = await area.SnapshotAsync(repository);

        var directory = Path.Combine(repository, "empty", "deep");
        Directory.CreateDirectory(directory);
        var after = await area.SnapshotAsync(repository);

        Assert.True(Directory.Exists(directory));
        Assert.Equal("", GitSnapshotTestArea.Changed(before, after));
    }

    [Fact]
    public async Task BuildAsync_ChangesHeadAndStagedIdentityForNewCommitWithSameTree()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var before = await area.SnapshotAsync(repository);
        var commit = await area.GitAsync(repository, "rev-parse", "HEAD");
        var tree = await area.GitAsync(repository, "rev-parse", "HEAD^{tree}");

        await area.CommitAsync(repository, "same tree");
        Assert.NotEqual(commit, await area.GitAsync(repository, "rev-parse", "HEAD"));
        Assert.Equal(tree, await area.GitAsync(repository, "rev-parse", "HEAD^{tree}"));
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("HS", GitSnapshotTestArea.Changed(before, after));
    }

    [Fact]
    public async Task BuildAsync_DoesNotDependOnBranchName()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        Assert.Equal("refs/heads/main\n", await area.GitAsync(repository, "symbolic-ref", "HEAD"));
        var main = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "branch", "-m", "renamed");
        Assert.Equal(
            "refs/heads/renamed\n",
            await area.GitAsync(repository, "symbolic-ref", "HEAD")
        );
        var renamed = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "checkout", "-q", "-b", "other");
        Assert.Equal("refs/heads/other\n", await area.GitAsync(repository, "symbolic-ref", "HEAD"));
        var other = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(main, renamed));
        Assert.Equal("", GitSnapshotTestArea.Changed(main, other));
    }

    [Theory]
    [InlineData("tracked.txt")]
    [InlineData("untracked.txt")]
    public async Task BuildAsync_DoesNotDependOnModificationTime(string name)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "untracked.txt", "untracked\n");
        var before = await area.SnapshotAsync(repository);

        var path = Path.Combine(repository, name);
        Assert.NotEqual(Touched, File.GetLastWriteTimeUtc(path));
        File.SetLastWriteTimeUtc(path, Touched);
        Assert.Equal(Touched, File.GetLastWriteTimeUtc(path));
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(before, after));
    }

    // `git status` without the optional-locks guard rewrites the stat data of the index.
    [Fact]
    public async Task BuildAsync_DoesNotDependOnIndexStatData()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var indexPath = Path.Combine(repository, ".git", "index");
        File.SetLastWriteTimeUtc(Path.Combine(repository, "tracked.txt"), Touched);
        var staleIndex = await File.ReadAllBytesAsync(indexPath);

        var before = await area.SnapshotAsync(repository);
        Assert.Equal(staleIndex, await File.ReadAllBytesAsync(indexPath));

        await area.GitAsync(repository, "status", "--porcelain");
        Assert.NotEqual(staleIndex, await File.ReadAllBytesAsync(indexPath));
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(before, after));
    }

    [Fact]
    public async Task BuildAsync_IgnoresFileIgnoredByGitignore()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "*.ignored\n");
        await area.CommitAllAsync(repository, "ignore");
        var none = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "file.ignored", "first\n");
        Assert.Equal("", await area.GitAsync(repository, "status", "--porcelain"));
        var created = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "file.ignored", "second\n");
        var edited = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(none, created));
        Assert.Equal("", GitSnapshotTestArea.Changed(created, edited));
    }
}
