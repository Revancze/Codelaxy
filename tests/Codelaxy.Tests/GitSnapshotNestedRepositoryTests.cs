using System.Diagnostics;
using System.Runtime.Versioning;

namespace Codelaxy.Tests;

// P1.2-D-002 with P1.2-D-005: a nested repository or worktree inside the observed scope is refused
// with a diagnostic that names it; only the .gitignore files of the project take it out of the
// scope (see GitSnapshotObservedScopeTests). Git lists such a directory as one entry that ends in
// '/'. A directory that Git does not take for a repository (a broken .git file, a bare
// repository) is observed file by file.
public sealed class GitSnapshotNestedRepositoryTests
{
    [Theory]
    [InlineData("nested", true)]
    [InlineData("nested", false)]
    [InlineData("dir/deeper/nested", true)]
    public async Task BuildAsync_RefusesNestedRepository(string path, bool withCommit)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "plain.txt", "plain\n");
        await CreateNestedAsync(area, Path.Combine("repository", path), withCommit);

        await AssertRefusedAsync(area, repository, path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_RefusesNestedWorktree(bool ofObservedRepository)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var owner = ofObservedRepository ? repository : await area.CreateRepositoryAsync("other");
        var nested = Path.Combine(repository, "nested");
        await area.GitAsync(owner, "worktree", "add", "-q", "-b", "linked", nested);
        Assert.True(File.Exists(Path.Combine(nested, ".git")), "Not a linked worktree.");

        await AssertRefusedAsync(area, repository, "nested");
    }

    // Local ignore rules do not take a nested repository out of the scope, although `git status`
    // no longer shows it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_RefusesNestedRepositoryIgnoredOnlyByLocalRules(bool infoExclude)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await CreateNestedAsync(area, Path.Combine("repository", "nested"), withCommit: true);

        if (infoExclude)
        {
            await GitSnapshotTestArea.WriteAsync(repository, ".git/info/exclude", "/nested/\n");
        }
        else
        {
            var excludes = Path.Combine(area.Root, "excludes");
            await File.WriteAllTextAsync(excludes, "/nested/\n");
            await area.GitAsync(repository, "config", "--local", "core.excludesFile", excludes);
        }

        Assert.Equal("", await area.GitAsync(repository, "status", "--porcelain", "-z"));

        await AssertRefusedAsync(area, repository, "nested");
    }

    // U+E000 sorts before U+1F600 in Git's byte order and after it in the ordinal order that
    // BuildAsync uses, so the named entry shows which order decided.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_NamesFirstNestedRepositoryInOrdinalOrder(bool emojiFirst)
    {
        const string Emoji = "\U0001F600-nested";
        const string PrivateUse = "\uE000-nested";
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");

        string[] names = emojiFirst ? [Emoji, PrivateUse] : [PrivateUse, Emoji];

        foreach (var name in names)
        {
            await CreateNestedAsync(area, Path.Combine("repository", name), withCommit: true);
        }

        Assert.Equal(
            $"{PrivateUse}/\0{Emoji}/\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        Assert.Equal(NestedDiagnostic(Emoji), await area.RefusalAsync(repository));
    }

    [Fact]
    public async Task BuildAsync_SameTreeWithoutNestedRepositoryGivesSnapshot()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "a/plain.txt", "plain\n");
        await GitSnapshotTestArea.WriteAsync(repository, "z.txt", "z\n");
        await CreateNestedAsync(area, Path.Combine("repository", "m"), withCommit: true);
        await AssertRefusedAsync(area, repository, "m");

        // The same files without the repository of m.
        RemoveDirectory(Path.Combine(repository, "m", ".git"));
        Assert.Equal(
            "a/plain.txt\0m/tracked.txt\0z.txt\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        await area.SnapshotAsync(repository);
    }

    [Theory]
    [InlineData("broken .git file")]
    [InlineData("bare repository")]
    public async Task BuildAsync_ObservesDirectoryThatGitDoesNotTakeForRepository(string kind)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var directory = Path.Combine(repository, "directory");
        string edited;

        if (kind == "bare repository")
        {
            Directory.CreateDirectory(directory);
            await area.GitAsync(directory, "init", "-q", "--bare");
            edited = "directory/description";
        }
        else
        {
            await GitSnapshotTestArea.WriteAsync(directory, ".git", "gitdir: does-not-exist\n");
            await GitSnapshotTestArea.WriteAsync(directory, "file.txt", "file\n");
            edited = "directory/file.txt";
        }

        var listed = await area.GitAsync(repository, "ls-files", "--others", "-z");
        Assert.Contains(edited + "\0", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("directory/\0", listed, StringComparison.Ordinal);
        var before = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, edited, "edited\n");
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(before, after));
    }

    // While the outer repository tracks a file inside the nested one, Git lists the other files of
    // the nested repository one by one, and each counts in W.
    [Fact]
    public async Task BuildAsync_CountsFilesOfNestedRepositoryWhenOuterRepositoryTracksOneOfThem()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "nested/a.txt", "a\n");
        await area.CommitAllAsync(repository, "tracked inside");
        var nested = Path.Combine(repository, "nested");
        await GoldenGitFixture.InitializeSha1Async(new Codelaxy.Git.GitProcessRunner(), nested);
        await GitSnapshotTestArea.WriteAsync(nested, "b.txt", "b\n");
        await GitSnapshotTestArea.WriteAsync(nested, "deep/c.txt", "c\n");
        await area.CommitAllAsync(nested, "inner");

        Assert.Equal(
            "nested/b.txt\0nested/deep/c.txt\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        var before = await area.SnapshotAsync(repository);

        foreach (var path in (string[])["nested/a.txt", "nested/b.txt", "nested/deep/c.txt"])
        {
            await GitSnapshotTestArea.WriteAsync(repository, path, "edited\n");
            var edited = await area.SnapshotAsync(repository);
            Assert.Equal("W", GitSnapshotTestArea.Changed(before, edited));
            await GitSnapshotTestArea.WriteAsync(repository, path, path[^5..^4] + "\n");
        }
    }

    // Entries named .git are outside the observed scope at every level: Git never lists them.
    [Theory]
    [InlineData("directory/.git")]
    [InlineData("directory/.git/file.txt")]
    public async Task BuildAsync_LeavesOutEntriesNamedDotGit(string path)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, path, "gitdir: does-not-exist\n");
        await GitSnapshotTestArea.WriteAsync(repository, "directory/file.txt", "file\n");
        Assert.Equal(
            "directory/file.txt\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        var before = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, path, "gitdir: neither-does-this\n");

        Assert.Equal("", GitSnapshotTestArea.Changed(before, await area.SnapshotAsync(repository)));
    }

    // Only a rule for the directory itself takes a nested repository out of the scope.
    [Fact]
    public async Task BuildAsync_RefusesNestedRepositoryWhenGitignoreNamesOnlyItsFiles()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "/nested/*\n");
        await area.CommitAllAsync(repository, "ignore");
        await CreateNestedAsync(area, Path.Combine("repository", "nested"), withCommit: true);

        await AssertRefusedAsync(area, repository, "nested");
    }

    [Fact]
    public async Task BuildAsync_LeavesOutFileIgnoredInsideNestedRepositoryWithTrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "nested/a.txt", "a\n");
        await area.CommitAllAsync(repository, "tracked inside");
        await CreateNestedAsync(area, Path.Combine("repository", "nested"), withCommit: false);
        await GitSnapshotTestArea.WriteAsync(repository, "nested/.gitignore", "ignored.txt\n");
        await GitSnapshotTestArea.WriteAsync(repository, "nested/ignored.txt", "ignored\n");
        Assert.Contains(
            "nested/ignored.txt\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z"),
            StringComparison.Ordinal
        );
        var before = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "nested/ignored.txt", "edited\n");
        var ignoredEdited = await area.SnapshotAsync(repository);
        Assert.Equal("", GitSnapshotTestArea.Changed(before, ignoredEdited));

        await GitSnapshotTestArea.WriteAsync(repository, "nested/file.txt", "edited\n");
        var listedEdited = await area.SnapshotAsync(repository);
        Assert.Equal("W", GitSnapshotTestArea.Changed(before, listedEdited));
    }

    [Fact]
    public async Task BuildAsync_LeavesBothRepositoriesUnchangedWhenRefusing()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        var nested = await CreateNestedAsync(area, Path.Combine("repository", "nested"), true);
        var before = await ReadStateAsync();

        await AssertRefusedAsync(area, repository, "nested");
        var after = await ReadStateAsync();

        Assert.True(before.SequenceEqual(after), "A repository changed.");

        async Task<string[]> ReadStateAsync()
        {
            var state = new List<string>();

            foreach (var directory in (string[])[repository, nested])
            {
                state.Add(await area.GitAsync(directory, "rev-parse", "HEAD"));
                state.Add(
                    await area.GitAsync(directory, "config", "--list", "--show-origin", "-z")
                );
                state.Add(
                    Convert.ToHexString(
                        await File.ReadAllBytesAsync(Path.Combine(directory, ".git", "index"))
                    )
                );
            }

            return [.. state];
        }
    }

    // A junction is a directory to Git on Windows. To a repository it is listed with '/', and
    // must be refused before BuildAsync asks whether it is a link.
    [WindowsOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    [SupportedOSPlatform("windows")]
    public async Task BuildAsync_RefusesJunctionToRepositoryOnWindows(bool targetInsideIgnored)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        string target;

        if (targetInsideIgnored)
        {
            await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "/real/\n");
            await area.CommitAllAsync(repository, "ignore");
            target = await CreateNestedAsync(area, Path.Combine("repository", "real"), true);
        }
        else
        {
            target = await area.CreateRepositoryAsync("outside");
        }

        var junction = Path.Combine(repository, "link");
        CreateJunction(junction, target);

        try
        {
            Assert.NotNull(new DirectoryInfo(junction).LinkTarget);
            await AssertRefusedAsync(area, repository, "link");
        }
        finally
        {
            // A junction is removed on its own; a recursive delete refuses it.
            Directory.Delete(junction);
        }
    }

    private static string NestedDiagnostic(string path) =>
        $"Git treats '{path}' as a nested repository or worktree inside the observed working tree; "
        + "its content cannot be observed, so no Snapshot was produced.";

    // Git lists the directory as one entry, and BuildAsync refuses it by name.
    private static async Task AssertRefusedAsync(
        GitSnapshotTestArea area,
        string repository,
        string path
    )
    {
        Assert.Contains(
            path + "/\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z"),
            StringComparison.Ordinal
        );
        Assert.Equal(NestedDiagnostic(path), await area.RefusalAsync(repository));
    }

    private static async Task<string> CreateNestedAsync(
        GitSnapshotTestArea area,
        string relativePath,
        bool withCommit
    )
    {
        if (withCommit)
        {
            return await area.CreateRepositoryAsync(relativePath);
        }

        var directory = Path.Combine(area.Root, relativePath);
        Directory.CreateDirectory(directory);
        await GoldenGitFixture.InitializeSha1Async(new Codelaxy.Git.GitProcessRunner(), directory);
        await GitSnapshotTestArea.WriteAsync(directory, "file.txt", "file\n");

        return directory;
    }

    private static void RemoveDirectory(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, recursive: true);
    }

    [SupportedOSPlatform("windows")]
    private static void CreateJunction(string link, string target)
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
