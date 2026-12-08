namespace Codelaxy.Tests;

// Kinds of repository of docs/snapshot-test-matrix.md that have the same identity as an ordinary
// repository in the same state.
public sealed class GitSnapshotRepositoryKindTests
{
    [Fact]
    public async Task BuildAsync_DetachedHeadHasSameIdentityAsBranch()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var branch = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "checkout", "-q", "--detach");
        Assert.False((await area.RunAsync(repository, "symbolic-ref", "-q", "HEAD")).Succeeded);
        var detached = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(branch, detached));
    }

    [Fact]
    public async Task BuildAsync_ShallowCloneHasSameIdentityAsFullClone()
    {
        using var area = new GitSnapshotTestArea();
        var source = await area.CreateRepositoryAsync("source");
        await GitSnapshotTestArea.WriteAsync(source, "second.txt", "second\n");
        await area.CommitAllAsync(source, "second");

        // Git ignores --depth for a plain path, so both clones use a URL.
        var url = new Uri(source).AbsoluteUri;
        string[] options = ["-c", "core.autocrlf=false"];
        var full = await area.CloneAsync(url, "full", options);
        var shallow = await area.CloneAsync(url, "shallow", [.. options, "--depth", "1"]);
        Assert.Equal("2\n", await area.GitAsync(full, "rev-list", "--count", "HEAD"));
        Assert.Equal("1\n", await area.GitAsync(shallow, "rev-list", "--count", "HEAD"));

        var first = await area.SnapshotAsync(full);
        var second = await area.SnapshotAsync(shallow);

        Assert.Equal("", GitSnapshotTestArea.Changed(first, second));
    }

    // The linked worktree is the root of the observation, not a directory inside another one.
    [Fact]
    public async Task BuildAsync_LinkedWorktreeHasSameIdentityAsMainWorktreeInSameState()
    {
        using var area = new GitSnapshotTestArea();
        var main = await area.CreateRepositoryAsync("main");
        var linked = Path.Combine(area.Root, "linked");
        await area.GitAsync(main, "worktree", "add", "-q", "-b", "linked", linked);
        Assert.True(Directory.Exists(Path.Combine(main, ".git")));
        Assert.True(File.Exists(Path.Combine(linked, ".git")), "Not a linked worktree.");

        var clean = await area.SnapshotAsync(main);
        Assert.Equal("", GitSnapshotTestArea.Changed(clean, await area.SnapshotAsync(linked)));

        // Only the linked worktree changes: its own index and files are observed.
        await ChangeAsync(linked);
        var changed = await area.SnapshotAsync(linked);
        Assert.Equal("ISW", GitSnapshotTestArea.Changed(clean, changed));
        Assert.Equal("", GitSnapshotTestArea.Changed(clean, await area.SnapshotAsync(main)));

        await ChangeAsync(main);
        Assert.Equal("", GitSnapshotTestArea.Changed(changed, await area.SnapshotAsync(main)));

        async Task ChangeAsync(string worktree)
        {
            await GitSnapshotTestArea.WriteAsync(worktree, "tracked.txt", "staged\n");
            await area.GitAsync(worktree, "add", "tracked.txt");
            await GitSnapshotTestArea.WriteAsync(worktree, "tracked.txt", "unstaged\n");
            await GitSnapshotTestArea.WriteAsync(worktree, "untracked.txt", "untracked\n");
        }
    }
}
