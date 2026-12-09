using Codelaxy.Contracts;

namespace Codelaxy.Tests;

// The identity of a snapshot must not depend on the observer's configuration or local ignore
// rules (P1.2-D-005): only the .gitignore files of the project decide what is left out of W.
// core.excludesFile alone is covered by
// GitSnapshotBuilderTests.BuildAsync_FingerprintsDoNotDependOnCoreExcludesFile.
public sealed class GitSnapshotObserverConfigurationTests
{
    [Fact]
    public async Task BuildAsync_CountsFileIgnoredOnlyByInfoExclude()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "local.txt", "first\n");
        Assert.Equal(
            "?? local.txt\0",
            await area.GitAsync(repository, "status", "--porcelain", "-z")
        );
        var withoutRule = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, ".git/info/exclude", "local.txt\n");
        Assert.Equal("", await area.GitAsync(repository, "status", "--porcelain", "-z"));
        var withRule = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "local.txt", "second\n");
        var edited = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(withoutRule, withRule));
        Assert.Equal("W", GitSnapshotTestArea.Changed(withRule, edited));
    }

    [Fact]
    public async Task BuildAsync_SameContentHasSameIdentityUnderDifferentLocalIgnoreRules()
    {
        using var area = new GitSnapshotTestArea();
        var plain = await area.CreateRepositoryAsync("plain");
        var hiding = await area.CreateRepositoryAsync("hiding");
        var excludes = Path.Combine(area.Root, "excludes");

        foreach (var repository in (string[])[plain, hiding])
        {
            await GitSnapshotTestArea.WriteAsync(repository, "one.txt", "one\n");
            await GitSnapshotTestArea.WriteAsync(repository, "directory/two.txt", "two\n");
        }

        await GitSnapshotTestArea.WriteAsync(hiding, ".git/info/exclude", "one.txt\n");
        await File.WriteAllTextAsync(excludes, "two.txt\n");
        await area.GitAsync(hiding, "config", "--local", "core.excludesFile", excludes);

        Assert.Equal(
            "?? directory/\0?? one.txt\0",
            await area.GitAsync(plain, "status", "--porcelain", "-z")
        );
        Assert.Equal("", await area.GitAsync(hiding, "status", "--porcelain", "-z"));

        var first = await area.SnapshotAsync(plain);
        var second = await area.SnapshotAsync(hiding);

        Assert.Equal("", GitSnapshotTestArea.Changed(first, second));
    }

    // *.log is ignored everywhere and *.tmp under nested/; nested/.gitignore takes keep.log and
    // keep.tmp back.
    [Theory]
    [InlineData("a.log", false)]
    [InlineData("a.tmp", true)]
    [InlineData("nested/a.log", false)]
    [InlineData("nested/a.tmp", false)]
    [InlineData("nested/keep.log", true)]
    [InlineData("nested/keep.tmp", true)]
    public async Task BuildAsync_FollowsNestedGitignoreAndNegation(string path, bool counted)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "*.log\n");
        await GitSnapshotTestArea.WriteAsync(
            repository,
            "nested/.gitignore",
            "*.tmp\n!keep.tmp\n!keep.log\n"
        );
        await area.CommitAllAsync(repository, "ignore");
        await GitSnapshotTestArea.WriteAsync(repository, path, "first\n");
        Assert.Equal(
            counted ? $"?? {path}\0" : "",
            await area.GitAsync(repository, "status", "--porcelain", "-z")
        );
        var before = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, path, "second\n");
        var after = await area.SnapshotAsync(repository);

        Assert.Equal(counted ? "W" : "", GitSnapshotTestArea.Changed(before, after));
    }

    // The configuration is compared without being printed: it can hold private data.
    [Fact]
    public async Task BuildAsync_LeavesGitConfigurationUnchanged()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "local.txt", "local\n");
        await GitSnapshotTestArea.WriteAsync(repository, ".git/info/exclude", "local.txt\n");
        var before = await ReadConfigurationAsync();

        await area.SnapshotAsync(repository);

        Assert.True(await IsUnchangedAsync(), "BuildAsync changed the Git configuration.");

        await area.GitAsync(repository, "config", "--local", "codelaxy.probe", "1");
        Assert.False(await IsUnchangedAsync(), "CONTROL: a changed setting is not noticed.");

        Task<string> ReadConfigurationAsync() =>
            area.GitAsync(repository, "config", "--list", "--show-origin", "-z");

        async Task<bool> IsUnchangedAsync() =>
            string.Equals(before, await ReadConfigurationAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildAsync_FingerprintsDoNotDependOnCoreIgnoreCase()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "tracked.txt", "edited\n");
        await GitSnapshotTestArea.WriteAsync(repository, "Untracked.txt", "untracked\n");

        await area.GitAsync(repository, "config", "--local", "core.ignoreCase", "true");
        var ignoring = await area.SnapshotAsync(repository);

        await area.GitAsync(repository, "config", "--local", "core.ignoreCase", "false");
        var distinguishing = await area.SnapshotAsync(repository);

        Assert.Equal("", GitSnapshotTestArea.Changed(ignoring, distinguishing));
    }

    [Fact]
    public async Task BuildAsync_CountsCaseOnlyRenameWhenGitDistinguishesCase()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await area.GitAsync(repository, "config", "--local", "core.ignoreCase", "false");
        var before = await area.SnapshotAsync(repository);

        var temporary = Path.Combine(repository, "temporary");
        File.Move(Path.Combine(repository, "tracked.txt"), temporary);
        File.Move(temporary, Path.Combine(repository, "Tracked.txt"));
        Assert.Equal(
            "Tracked.txt\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        var renamed = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "Tracked.txt", "edited\n");
        var edited = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(before, renamed));
        Assert.Equal("W", GitSnapshotTestArea.Changed(renamed, edited));
    }

    [Fact]
    public async Task BuildAsync_FingerprintsDoNotDependOnCoreUntrackedCache()
    {
        using var area = new GitSnapshotTestArea();
        var cached = await area.CreateRepositoryAsync("cached");
        var plain = await area.CreateRepositoryAsync("plain");
        await area.GitAsync(cached, "config", "--local", "core.untrackedCache", "true");
        await area.GitAsync(cached, "update-index", "--force-untracked-cache");
        await area.GitAsync(plain, "config", "--local", "core.untrackedCache", "false");

        await WriteBothAsync("directory/a.txt", "a\n");
        await area.GitAsync(cached, "status", "--porcelain");
        await area.GitAsync(plain, "status", "--porcelain");
        Assert.True(await HasUntrackedCacheAsync(cached), "The index has no untracked cache.");
        Assert.False(await HasUntrackedCacheAsync(plain));
        var filled = await SnapshotOfBothAsync();

        // From here on the cache describes an older state.
        await WriteBothAsync("directory/a.txt", "edited\n");
        await WriteBothAsync("directory/b.txt", "b\n");
        var edited = await SnapshotOfBothAsync();

        File.Delete(Path.Combine(cached, "directory", "a.txt"));
        File.Delete(Path.Combine(plain, "directory", "a.txt"));
        var deleted = await SnapshotOfBothAsync();

        Assert.Equal("W", GitSnapshotTestArea.Changed(filled, edited));
        Assert.Equal("W", GitSnapshotTestArea.Changed(edited, deleted));

        async Task WriteBothAsync(string path, string content)
        {
            await GitSnapshotTestArea.WriteAsync(cached, path, content);
            await GitSnapshotTestArea.WriteAsync(plain, path, content);
        }

        async Task<Snapshot> SnapshotOfBothAsync()
        {
            var first = await area.SnapshotAsync(cached);
            var second = await area.SnapshotAsync(plain);

            Assert.Equal("", GitSnapshotTestArea.Changed(first, second));

            return first;
        }
    }

    // "UNTR" is the signature of the untracked-cache extension of the index.
    private static async Task<bool> HasUntrackedCacheAsync(string repository)
    {
        var index = await File.ReadAllBytesAsync(Path.Combine(repository, ".git", "index"));

        return index.AsSpan().IndexOf("UNTR"u8) >= 0;
    }
}
