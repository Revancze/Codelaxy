using Codelaxy.Git;

namespace Codelaxy.Tests;

// P1.2-CR-003, finding N-3 (closed as refuted for the current implementation): on
// Windows the names "a." and "a " are different directory entries, but the ordinary
// Win32 path of either one opens "a". Git lists both untracked files and then cannot
// open the one with the trailing dot or space, so BuildAsync fails. The test pins that
// outcome: if the builder ever read untracked content through .NET, or stopped failing
// when `git hash-object` fails, the alias would be hashed with the content of "a" and a
// snapshot would claim a state that is not on disk.
[Collection("GitWrapperIsolation")]
public sealed class GitSnapshotTrailingDotAliasN3Tests
{
    [WindowsOnlyTheory]
    [InlineData(".")]
    [InlineData(" ")]
    public async Task BuildAsync_ReturnsDiagnosticWhenUntrackedNameDiffersOnlyByTrailingDotOrSpaceOnWindows(
        string suffix
    )
    {
        var root = Path.Combine(Path.GetTempPath(), $"codelaxy-n3-{Guid.NewGuid():N}");
        var repositoryPath = Path.Combine(root, "repository");
        var extendedRepository = @"\\?\" + repositoryPath;
        var alias = "a" + suffix;

        try
        {
            var git = new GitProcessRunner();
            Directory.CreateDirectory(repositoryPath);
            await GoldenGitFixture.InitializeSha1Async(git, repositoryPath);

            var commit = await git.RunAsync(
                repositoryPath,
                [
                    "-c",
                    "user.name=Codelaxy Tests",
                    "-c",
                    "user.email=codelaxy@example.invalid",
                    "commit",
                    "--allow-empty",
                    "-m",
                    "N-3 baseline",
                ]
            );
            Assert.True(commit.Succeeded, commit.StandardError);

            // The extended-length prefix keeps the trailing dot or space in the name.
            await File.WriteAllTextAsync(extendedRepository + @"\a", "plain\n");
            await File.WriteAllTextAsync(extendedRepository + @"\" + alias, "alias\n");

            // Positive control 1: both entries exist on disk.
            var names = Directory
                .EnumerateFileSystemEntries(extendedRepository)
                .Select(Path.GetFileName)
                .ToArray();
            Assert.True(
                names.Contains("a") && names.Contains(alias),
                $"Precondition failed: expected 'a' and '{alias}' on disk; found "
                    + string.Join(", ", names.Select(name => $"'{name}'"))
                    + "."
            );

            // Positive control 2: Git lists both names, exits with 0 and stays silent.
            var listed = await git.RunReadOnlyAsync(
                repositoryPath,
                [
                    "-C",
                    repositoryPath,
                    "ls-files",
                    "--others",
                    "--exclude-per-directory=.gitignore",
                    "-z",
                ],
                TimeSpan.FromMinutes(2),
                CancellationToken.None
            );
            Assert.True(listed.Succeeded, "Precondition failed: " + listed.StandardError);
            Assert.True(
                listed.StandardError.Trim().Length == 0,
                "Precondition failed: Git warned: " + listed.StandardError
            );
            Assert.Equal("a\0" + alias + "\0", listed.StandardOutput);

            // Positive control 3: the ordinary .NET path of the alias opens "a". This is
            // the danger the test guards against.
            var throughOrdinaryPath = await File.ReadAllTextAsync(
                Path.Combine(repositoryPath, alias)
            );
            Assert.True(
                throughOrdinaryPath == "plain\n",
                $"Precondition failed: the ordinary path of '{alias}' did not open 'a' on this "
                    + $"system; it read '{throughOrdinaryPath.Trim()}'."
            );

            GitSnapshotBuildResult? observed = null;
            var exception = await Record.ExceptionAsync(async () =>
            {
                observed = await new GitSnapshotBuilder(git).BuildAsync(repositoryPath);
            });

            Assert.Null(exception);
            Assert.NotNull(observed);
            Assert.False(observed.Succeeded);
            Assert.Null(observed.Snapshot);
            Assert.StartsWith(
                "Unable to hash untracked files: ",
                observed.Diagnostic,
                StringComparison.Ordinal
            );
        }
        finally
        {
            DeleteExtended(root);
        }
    }

    // The ordinary API cannot delete an entry whose name ends in a dot or a space, so the
    // whole test directory is removed through the extended-length path.
    private static void DeleteExtended(string root)
    {
        var extended = @"\\?\" + root;

        if (!Directory.Exists(extended))
        {
            return;
        }

        // Git object files are read-only on Windows.
        foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(extended, recursive: true);
    }
}
