using Codelaxy.Git;

namespace Codelaxy.Tests;

// Search of PATH for the default Git executable (AUDIT-E findings E-1 to E-3).
public sealed class GitExecutableSearchTests
{
    private static readonly string GitFileName = OperatingSystem.IsWindows() ? "git.exe" : "git";

    // E-1: a relative PATH entry is refused, even when it would resolve to a Git. The
    // fake Git sits in a new subdirectory of the process working directory, so the
    // entry resolves to it on any drive; the working directory itself is only read.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveDefaultGitExecutable_IgnoresRelativeEntryThatResolvesToFakeGit(
        bool dotPrefix
    )
    {
        var name = $"codelaxy-git-search-{Guid.NewGuid():N}";
        var fakeDirectory = Path.Combine(Environment.CurrentDirectory, name);
        var currentDirectory = CreateTemporaryDirectory();

        try
        {
            CreateDirectoryInWorkingDirectory(fakeDirectory);
            File.WriteAllText(Path.Combine(fakeDirectory, GitFileName), "not really git");

            var entry = dotPrefix ? "." + Path.DirectorySeparatorChar + name : name;

            Assert.False(Path.IsPathFullyQualified(entry), $"entry is not relative: '{entry}'");
            Assert.True(
                File.Exists(Path.Combine(Path.GetFullPath(entry), GitFileName)),
                $"relative entry '{entry}' does not resolve to the fake git"
            );

            var resolved = GitProcessRunner.ResolveDefaultGitExecutable(entry, currentDirectory);

            Assert.Null(resolved);
        }
        finally
        {
            if (Directory.Exists(fakeDirectory))
            {
                Directory.Delete(fakeDirectory, recursive: true);
            }

            Directory.Delete(currentDirectory, recursive: true);
        }
    }

    // E-2: an entry equal to the current directory is skipped even outside any
    // repository, where no other check would stop the fake Git.
    [Fact]
    public void ResolveDefaultGitExecutable_SkipsCurrentDirectoryOutsideRepository()
    {
        var currentDirectory = CreateTemporaryDirectory();

        try
        {
            File.WriteAllText(Path.Combine(currentDirectory, GitFileName), "not really git");

            Assert.Empty(RepositoryControlledPaths.GetProtectedRoots(currentDirectory));

            var resolved = GitProcessRunner.ResolveDefaultGitExecutable(
                currentDirectory,
                currentDirectory,
                posixMounts: null,
                out var refusal
            );

            Assert.Null(resolved);
            Assert.Null(refusal);
        }
        finally
        {
            Directory.Delete(currentDirectory, recursive: true);
        }
    }

    // E-3: with an entry without Git first and then two fake Git executables inside the
    // repository being observed, the reported refusal names the first candidate. Windows
    // only: the refusal comes from the Windows location check and is always null on
    // other systems, so there is nothing to compare.
    [WindowsOnlyFact]
    public async Task ResolveDefaultGitExecutable_ReportsFirstRefusalOnWindows()
    {
        var repository = CreateTemporaryDirectory();

        try
        {
            await GoldenGitFixture.InitializeSha1Async(new GitProcessRunner(), repository);

            var empty = Directory.CreateDirectory(Path.Combine(repository, "empty-dir")).FullName;
            var first = Directory.CreateDirectory(Path.Combine(repository, "tools-a")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(repository, "tools-b")).FullName;
            await File.WriteAllTextAsync(Path.Combine(first, GitFileName), "not really git");
            await File.WriteAllTextAsync(Path.Combine(second, GitFileName), "not really git");

            var resolved = GitProcessRunner.ResolveDefaultGitExecutable(
                string.Join(Path.PathSeparator, empty, first, second),
                repository,
                posixMounts: null,
                out var refusal
            );

            Assert.Null(resolved);
            Assert.NotNull(refusal);
            Assert.Contains(Path.Combine(first, GitFileName), refusal, StringComparison.Ordinal);
            Assert.DoesNotContain(
                Path.Combine(second, GitFileName),
                refusal,
                StringComparison.Ordinal
            );
        }
        finally
        {
            foreach (
                var file in Directory.EnumerateFiles(repository, "*", SearchOption.AllDirectories)
            )
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(repository, recursive: true);
        }
    }

    private static void CreateDirectoryInWorkingDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Fail(
                $"cannot create '{path}' in the process working directory: {exception.Message}"
            );
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"Codelaxy Git Search Tests {Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(path);
        return path;
    }
}
