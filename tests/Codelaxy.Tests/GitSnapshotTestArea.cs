using System.Text;
using Codelaxy.Contracts;
using Codelaxy.Git;

namespace Codelaxy.Tests;

// One temporary directory of a snapshot test with the repositories in it. Repositories are
// initialised through GoldenGitFixture and commits carry a fixed identity and date, so the same
// steps give the same commit ID in two repositories. Only local Git configuration is written.
internal sealed class GitSnapshotTestArea : IDisposable
{
    private const string Identity = "Codelaxy Tests <codelaxy@example.invalid> 946684800 +0000";

    private static readonly TimeSpan GitCommandTimeout = TimeSpan.FromSeconds(60);

    private readonly GitProcessRunner _runner = new();

    public GitSnapshotTestArea()
    {
        Root = Path.Combine(Path.GetTempPath(), $"codelaxy-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    // Names the fingerprints that differ, in the order H, I, S, W; "" means the same identity.
    public static string Changed(Snapshot first, Snapshot second)
    {
        var changed = new StringBuilder();

        Append('H', first.HeadFingerprint, second.HeadFingerprint);
        Append('I', first.IndexFingerprint, second.IndexFingerprint);
        Append('S', first.StagedFingerprint, second.StagedFingerprint);
        Append('W', first.WorkingTreeFingerprint, second.WorkingTreeFingerprint);

        return changed.ToString();

        void Append(char name, string left, string right)
        {
            if (!string.Equals(left, right, StringComparison.Ordinal))
            {
                changed.Append(name);
            }
        }
    }

    // Raw bytes: no newline translation may happen while a fixture is written.
    public static async Task WriteAsync(string directory, string relativePath, string content)
    {
        var path = Path.Combine(directory, relativePath);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content));
    }

    // A repository with one commit that holds tracked.txt.
    public async Task<string> CreateRepositoryAsync(string name)
    {
        var directory = Path.Combine(Root, name);

        Directory.CreateDirectory(directory);
        await GoldenGitFixture.InitializeSha1Async(_runner, directory);
        await WriteAsync(directory, "tracked.txt", "committed\n");
        await CommitAllAsync(directory, "initial");

        return directory;
    }

    public async Task<string> CloneAsync(string source, string name, params string[] options)
    {
        var target = Path.Combine(Root, name);

        await GitAsync(
            Root,
            [
                "clone",
                "-q",
                "--template=",
                "-c",
                $"core.hooksPath={Path.Combine(Root, "no-hooks")}",
                .. options,
                source,
                target,
            ]
        );

        return target;
    }

    public async Task CommitAllAsync(string directory, string subject)
    {
        await GitAsync(directory, "add", "-A");
        await CommitAsync(directory, subject);
    }

    // Commits the index as it is.
    public async Task CommitAsync(string directory, string subject)
    {
        var tree = (await GitAsync(directory, "write-tree")).Trim();
        var parent = await RunAsync(directory, "rev-parse", "-q", "--verify", "HEAD");
        var parentLine = parent.Succeeded ? $"parent {parent.StandardOutput.Trim()}\n" : "";
        var commit = await WriteObjectAsync(
            directory,
            "commit",
            Encoding.UTF8.GetBytes(
                $"tree {tree}\n{parentLine}author {Identity}\ncommitter {Identity}\n\n{subject}\n"
            )
        );

        await GitAsync(directory, "update-ref", "HEAD", commit);
    }

    public async Task<string> WriteObjectAsync(string directory, string type, byte[] content)
    {
        var result = await _runner.RunReadOnlyAsync(
            directory,
            ["hash-object", "-t", type, "-w", "--stdin"],
            GitCommandTimeout,
            content
        );

        Assert.True(result.Succeeded, result.StandardError);

        return result.StandardOutput.Trim();
    }

    // Object ID of a file as `git hash-object` gives it, with or without filters.
    public async Task<string> HashFileAsync(string directory, string path, bool filters)
    {
        var objectId = await GitAsync(
            directory,
            filters ? ["hash-object", path] : ["hash-object", "--no-filters", path]
        );

        return objectId.Trim();
    }

    public Task<GitCommandResult> RunAsync(string directory, params string[] arguments) =>
        _runner.RunAsync(directory, arguments, GitCommandTimeout);

    public async Task<string> GitAsync(string directory, params string[] arguments)
    {
        var result = await RunAsync(directory, arguments);

        Assert.True(result.Succeeded, $"git {string.Join(' ', arguments)}: {result.StandardError}");

        return result.StandardOutput;
    }

    public async Task<Snapshot> SnapshotAsync(string directory)
    {
        var result = await new GitSnapshotBuilder(_runner).BuildAsync(directory);

        Assert.True(result.Succeeded, result.Diagnostic);

        return Assert.IsType<Snapshot>(result.Snapshot);
    }

    // The diagnostic of a refusal; no Snapshot may come with it.
    public async Task<string> RefusalAsync(string directory)
    {
        var result = await new GitSnapshotBuilder(_runner).BuildAsync(directory);

        Assert.False(result.Succeeded);
        Assert.Null(result.Snapshot);

        return result.Diagnostic;
    }

    public void Dispose()
    {
        // Git object files are read-only on Windows.
        if (OperatingSystem.IsWindows())
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }

        Directory.Delete(Root, recursive: true);
    }
}
