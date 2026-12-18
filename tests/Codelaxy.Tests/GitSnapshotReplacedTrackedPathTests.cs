namespace Codelaxy.Tests;

// P1.2-D-002: a directory in place of a tracked path. Git does not list such a directory when it
// takes it for a repository or worktree, not even as an entry that ends in '/', so a Snapshot
// would leave its content out. Any entry named .git in the directory is therefore refused;
// without one, Git lists the files of the directory and they count in W.
public sealed class GitSnapshotReplacedTrackedPathTests
{
    [Theory]
    [InlineData("repository", "x")]
    [InlineData("repository", "d/x")]
    [InlineData("repository without a commit", "x")]
    [InlineData("linked worktree", "x")]
    public async Task BuildAsync_RefusesRepositoryInPlaceOfTrackedFile(string kind, string path)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, path);
        var directory = Path.Combine(repository, path);
        File.Delete(directory);

        if (kind == "linked worktree")
        {
            await area.GitAsync(repository, "worktree", "add", "-q", "-b", "linked", directory);
            Assert.True(File.Exists(Path.Combine(directory, ".git")), "Not a linked worktree.");
        }
        else
        {
            await CreateInnerAsync(area, directory, withCommit: kind == "repository");
            Assert.True(Directory.Exists(Path.Combine(directory, ".git")), "Not a repository.");
        }

        await AssertNotListedAsync(area, repository);
        Assert.Equal(ReplacedDiagnostic(path), await area.RefusalAsync(repository));
    }

    // The same directory for the other states that an index entry can have. The listing of the
    // index is the positive control of each state.
    [Theory]
    [InlineData("staged only", "H 100644 0")]
    [InlineData("symbolic link", "H 120000 0")]
    [InlineData("skip-worktree", "S 100644 0")]
    [InlineData("conflict", "M 100644 1|M 100644 2|M 100644 3")]
    public async Task BuildAsync_RefusesRepositoryInPlaceOfTrackedPath(string state, string index)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "x", "x\n");
        await area.GitAsync(repository, "add", "x");

        if (state == "symbolic link")
        {
            var target = (await area.GitAsync(repository, "rev-parse", ":x")).Trim();
            await area.GitAsync(repository, "update-index", "--cacheinfo", $"120000,{target},x");
        }

        if (state != "staged only")
        {
            await area.CommitAsync(repository, "x");
        }

        if (state == "skip-worktree")
        {
            await area.GitAsync(repository, "update-index", "--skip-worktree", "x");
        }

        if (state == "conflict")
        {
            await CreateConflictAsync(area, repository);
        }

        File.Delete(Path.Combine(repository, "x"));
        await CreateInnerAsync(area, Path.Combine(repository, "x"), withCommit: true);

        var entries = (await area.GitAsync(repository, "ls-files", "--stage", "-t", "-z", "x"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split('\t')[0].Split(' '))
            .Select(fields => $"{fields[0]} {fields[1]} {fields[3]}");
        Assert.Equal(index, string.Join('|', entries));
        await AssertNotListedAsync(area, repository);
        Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
    }

    // Git does not say here that .gitignore takes the content out of the scope, so it is refused.
    [Fact]
    public async Task BuildAsync_RefusesRepositoryInPlaceOfTrackedFileIgnoredByGitignore()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitignore", "x/\n");
        await area.CommitAllAsync(repository, "ignore");
        File.Delete(Path.Combine(repository, "x"));
        await CreateInnerAsync(area, Path.Combine(repository, "x"), withCommit: true);

        Assert.Equal("x\n", await area.GitAsync(repository, "check-ignore", "--no-index", "x"));
        await AssertNotListedAsync(area, repository);
        Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
    }

    // Git does not take these for a repository and lists the file next to .git. They are refused
    // all the same: the check asks only whether an entry named .git exists.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_RefusesBrokenDotGitInPlaceOfTrackedFile(bool directory)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        File.Delete(Path.Combine(repository, "x"));
        await GitSnapshotTestArea.WriteAsync(
            repository,
            directory ? "x/.git/file.txt" : "x/.git",
            "gitdir: does-not-exist\n"
        );
        await GitSnapshotTestArea.WriteAsync(repository, "x/file.txt", "file\n");

        Assert.Equal("x/file.txt\0", await area.GitAsync(repository, "ls-files", "--others", "-z"));
        Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
    }

    // A .git that is a link is refused like any other. With a target Git follows it, takes x for a
    // repository and lists nothing; without one Git lists the file next to it.
    [LinuxOnlyTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_RefusesSymbolicLinkNamedDotGitInPlaceOfTrackedFileOnLinux(
        bool targetExists
    )
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        var (dotGit, target) = await MoveDotGitOutsideAsync(area, repository);
        File.CreateSymbolicLink(dotGit, targetExists ? target : target + "-missing");

        Assert.NotNull(new FileInfo(dotGit).LinkTarget);

        if (targetExists)
        {
            await AssertNotListedAsync(area, repository);
        }
        else
        {
            Assert.Equal(
                "x/tracked.txt\0",
                await area.GitAsync(repository, "ls-files", "--others", "-z")
            );
        }

        Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
    }

    [WindowsOnlyFact]
    public async Task BuildAsync_RefusesJunctionNamedDotGitInPlaceOfTrackedFileOnWindows()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        var (dotGit, target) = await MoveDotGitOutsideAsync(area, repository);
        GitSnapshotJunctionPathTests.CreateJunction(dotGit, target);

        try
        {
            Assert.Equal(
                Codelaxy.Git.WindowsReparseTag.MountPoint,
                Codelaxy.Git.WindowsReparseTag.TryRead(dotGit)
            );
            await AssertNotListedAsync(area, repository);
            Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
        }
        finally
        {
            // A junction is removed on its own; a recursive delete refuses it.
            Directory.Delete(dotGit);
        }
    }

    // Only the name .git itself is refused: the files next to it count in W like any other.
    [Fact]
    public async Task BuildAsync_ObservesNamesThatStartWithDotGitInPlaceOfTrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        File.Delete(Path.Combine(repository, "x"));
        string[] paths = ["x/.gitattributes", "x/.github/file.txt", "x/.gitignore"];

        foreach (var path in paths)
        {
            await GitSnapshotTestArea.WriteAsync(repository, path, "# similar\n");
        }

        Assert.Equal(
            string.Join('\0', paths) + "\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z")
        );
        var before = await area.SnapshotAsync(repository);

        foreach (var path in paths)
        {
            await GitSnapshotTestArea.WriteAsync(repository, path, "# edited\n");
            var after = await area.SnapshotAsync(repository);
            Assert.Equal("W", GitSnapshotTestArea.Changed(before, after));
            before = after;
        }
    }

    // Where the file system takes .GIT for .git, Git takes x for a repository and lists nothing,
    // whatever core.ignoreCase says. The engine does not know the file system, so .GIT is refused
    // everywhere. A failed observation is a refusal; it must not pass for an absent .git.
    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public async Task BuildAsync_RefusesDotGitInOtherCaseInPlaceOfTrackedFile(string ignoreCase)
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        await area.GitAsync(repository, "config", "--local", "core.ignoreCase", ignoreCase);
        var inner = Path.Combine(repository, "x");
        File.Delete(inner);
        await CreateInnerAsync(area, inner, withCommit: true);
        Directory.Move(Path.Combine(inner, ".git"), Path.Combine(inner, "moved"));
        Directory.Move(Path.Combine(inner, "moved"), Path.Combine(inner, ".GIT"));

        Assert.Equal(
            [".GIT", "tracked.txt"],
            Directory
                .EnumerateFileSystemEntries(inner)
                .Select(Path.GetFileName)
                .Order(StringComparer.Ordinal)
        );

        if (Directory.Exists(Path.Combine(inner, ".git")))
        {
            await AssertNotListedAsync(area, repository);
        }
        else
        {
            Assert.Contains(
                "x/tracked.txt\0",
                await area.GitAsync(repository, "ls-files", "--others", "-z"),
                StringComparison.Ordinal
            );
        }

        Assert.Equal(
            "Unable to observe working-tree path 'x/.git': "
                + "Case-only path mismatch while observing 'x/.git'.",
            await area.RefusalAsync(repository)
        );
    }

    // A bare repository has no entry named .git: Git lists its files, and they count in W.
    [Fact]
    public async Task BuildAsync_ObservesBareRepositoryInPlaceOfTrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        var directory = Path.Combine(repository, "x");
        File.Delete(directory);
        Directory.CreateDirectory(directory);
        await area.GitAsync(directory, "init", "-q", "--bare");

        Assert.Equal("true\n", await area.GitAsync(directory, "rev-parse", "--is-bare-repository"));
        Assert.Contains(
            "x/description\0",
            await area.GitAsync(repository, "ls-files", "--others", "-z"),
            StringComparison.Ordinal
        );
        var before = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "x/description", "edited\n");
        var after = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(before, after));
    }

    // An empty directory and a repository in the same place must not share an identity: the
    // first gives a Snapshot, the second none. The files of a plain directory count in W.
    [Fact]
    public async Task BuildAsync_ObservesPlainDirectoryInPlaceOfTrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await CreateRepositoryWithAsync(area, "x");
        var committed = await area.SnapshotAsync(repository);
        var directory = Path.Combine(repository, "x");

        File.Delete(directory);
        Directory.CreateDirectory(directory);
        var empty = await area.SnapshotAsync(repository);
        Assert.Equal("W", GitSnapshotTestArea.Changed(committed, empty));

        await GitSnapshotTestArea.WriteAsync(repository, "x/file.txt", "file\n");
        var withFile = await area.SnapshotAsync(repository);
        Assert.Equal("W", GitSnapshotTestArea.Changed(empty, withFile));

        await GitSnapshotTestArea.WriteAsync(repository, "x/file.txt", "edited\n");
        var edited = await area.SnapshotAsync(repository);
        Assert.Equal("W", GitSnapshotTestArea.Changed(withFile, edited));

        File.Delete(Path.Combine(directory, "file.txt"));
        await CreateInnerAsync(area, directory, withCommit: true);
        await AssertNotListedAsync(area, repository);
        Assert.Equal(ReplacedDiagnostic("x"), await area.RefusalAsync(repository));
    }

    // Tracked paths are observed in ordinal order, before untracked files are listed and before
    // anything is hashed: a comes before b, before the gitlink z and before the untracked 0.
    [Fact]
    public async Task BuildAsync_NamesFirstReplacedTrackedPathBeforeOtherRefusals()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "a", "a\n");
        await GitSnapshotTestArea.WriteAsync(repository, "b", "b\n");
        await area.CommitAllAsync(repository, "a and b");
        var commit = (await area.GitAsync(repository, "rev-parse", "HEAD")).Trim();
        await area.GitAsync(
            repository,
            "update-index",
            "--add",
            "--cacheinfo",
            $"160000,{commit},z"
        );
        File.Delete(Path.Combine(repository, "a"));
        File.Delete(Path.Combine(repository, "b"));

        foreach (var name in (string[])["b", "a", "0"])
        {
            await CreateInnerAsync(area, Path.Combine(repository, name), withCommit: true);
        }

        Assert.Equal("0/\0", await area.GitAsync(repository, "ls-files", "--others", "-z"));
        Assert.Equal(ReplacedDiagnostic("a"), await area.RefusalAsync(repository));
    }

    private static string ReplacedDiagnostic(string path) =>
        $"Tracked path '{path}' is a directory that contains '.git' in the observed working tree; "
        + "its content cannot be observed reliably, so no Snapshot was produced.";

    // Git says nothing about the directory, neither in the listing nor as a warning.
    private static async Task AssertNotListedAsync(GitSnapshotTestArea area, string repository)
    {
        var listed = await area.RunAsync(
            repository,
            "ls-files",
            "--others",
            "--exclude-per-directory=.gitignore",
            "-z"
        );

        Assert.True(listed.Succeeded, listed.StandardError);
        Assert.Equal("", listed.StandardOutput);
        Assert.Equal("", listed.StandardError);
    }

    private static async Task<string> CreateRepositoryWithAsync(
        GitSnapshotTestArea area,
        string path
    )
    {
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, path, "x\n");
        await area.CommitAllAsync(repository, "x");

        return repository;
    }

    // A repository in place of x whose .git directory lies outside the observed repository.
    private static async Task<(string DotGit, string Target)> MoveDotGitOutsideAsync(
        GitSnapshotTestArea area,
        string repository
    )
    {
        var inner = Path.Combine(repository, "x");
        var dotGit = Path.Combine(inner, ".git");
        var target = Path.Combine(area.Root, "git-directory");
        File.Delete(inner);
        await CreateInnerAsync(area, inner, withCommit: true);
        Directory.Move(dotGit, target);

        return (dotGit, target);
    }

    private static async Task CreateInnerAsync(
        GitSnapshotTestArea area,
        string directory,
        bool withCommit
    )
    {
        if (withCommit)
        {
            await area.CreateRepositoryAsync(Path.GetRelativePath(area.Root, directory));

            return;
        }

        Directory.CreateDirectory(directory);
        await GoldenGitFixture.InitializeSha1Async(new Codelaxy.Git.GitProcessRunner(), directory);
        await GitSnapshotTestArea.WriteAsync(directory, "file.txt", "file\n");
    }

    // x in the stages 1, 2 and 3, as a merge leaves it.
    private static async Task CreateConflictAsync(GitSnapshotTestArea area, string repository)
    {
        var main = (await area.GitAsync(repository, "rev-parse", "HEAD")).Trim();
        await GitSnapshotTestArea.WriteAsync(repository, "x", "theirs\n");
        await area.CommitAllAsync(repository, "theirs");
        var theirs = (await area.GitAsync(repository, "rev-parse", "HEAD")).Trim();
        await area.GitAsync(repository, "reset", "-q", "--hard", main);
        await GitSnapshotTestArea.WriteAsync(repository, "x", "ours\n");
        await area.CommitAllAsync(repository, "ours");
        await area.GitAsync(repository, "read-tree", "-m", main, "HEAD", theirs);
    }
}
