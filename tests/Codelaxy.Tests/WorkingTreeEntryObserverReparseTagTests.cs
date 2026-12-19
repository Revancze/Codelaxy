using Codelaxy.Git;

namespace Codelaxy.Tests;

// The observer decides by the reparse tag of a directory on the path to a tracked file, on
// Windows only: a symbolic link is not followed and the path is missing; anything else, and a
// tag that cannot be read, is refused. The tag reader is replaced to reach each branch with a
// real junction on disk.
public sealed class WorkingTreeEntryObserverReparseTagTests
{
    [WindowsOnlyTheory]
    [InlineData(0xA0000003u, "the junction or mount point 'link'")]
    [InlineData(0x8000001Bu, "the reparse point 'link' (tag 0x8000001B)")]
    [InlineData(0xA000001Du, "the reparse point 'link' (tag 0xA000001D)")]
    [InlineData(null, "the reparse point 'link', whose kind could not be read")]
    public void Observe_RefusesDirectoryOnPathByReparseTag(uint? tag, string kind)
    {
        using var area = new JunctionArea();
        var readPaths = new List<string>();

        var result = new WorkingTreeEntryObserver(
            area.Repository,
            gitIgnoresCase: false,
            path =>
            {
                readPaths.Add(path);

                return tag;
            }
        ).Observe("link/deeper/file.txt");

        Assert.False(result.Succeeded);
        Assert.Null(result.Observation);
        Assert.Equal(
            $"Tracked path 'link/deeper/file.txt' lies behind {kind}; the content behind it "
                + "cannot be observed exactly, so no Snapshot was produced.",
            result.Diagnostic
        );
        Assert.Equal([area.Junction], readPaths);
    }

    // The same junction on disk is not followed when its tag says symbolic link.
    [WindowsOnlyFact]
    public void Observe_ReportsPathBehindSymbolicLinkTagAsMissing()
    {
        using var area = new JunctionArea();

        var result = new WorkingTreeEntryObserver(
            area.Repository,
            gitIgnoresCase: false,
            _ => WindowsReparseTag.SymbolicLink
        ).Observe("link/deeper/file.txt");

        Assert.True(result.Succeeded, result.Diagnostic);
        Assert.Equal(WorkingTreeEntryKind.Missing, result.Observation!.Kind);
    }

    // The tag reader of the production observer reads the junction itself.
    [WindowsOnlyFact]
    public void Observe_ReadsJunctionTagWithoutOpeningTarget()
    {
        using var area = new JunctionArea();

        Assert.Equal(WindowsReparseTag.MountPoint, WindowsReparseTag.TryRead(area.Junction));

        Directory.Delete(area.Target, recursive: true);

        Assert.Equal(WindowsReparseTag.MountPoint, WindowsReparseTag.TryRead(area.Junction));
        Assert.Equal(
            "Tracked path 'link/deeper/file.txt' lies behind the junction or mount point 'link'; "
                + "the content behind it cannot be observed exactly, so no Snapshot was produced.",
            new WorkingTreeEntryObserver(area.Repository, gitIgnoresCase: false)
                .Observe("link/deeper/file.txt")
                .Diagnostic
        );
    }

    // No tag is read for the last part of the path or for an ordinary directory.
    [WindowsOnlyFact]
    public void Observe_ReadsNoTagForLastPartOrOrdinaryDirectory()
    {
        using var area = new JunctionArea();
        File.WriteAllText(Path.Combine(area.Repository, "plain", "file.txt"), "plain\n");

        var observer = new WorkingTreeEntryObserver(
            area.Repository,
            gitIgnoresCase: false,
            path => throw new InvalidOperationException($"Tag read for '{path}'.")
        );

        Assert.Equal(
            WorkingTreeEntryKind.RegularFile,
            observer.Observe("plain/file.txt").Observation!.Kind
        );
        Assert.Equal(WorkingTreeEntryKind.ReparsePoint, observer.Observe("link").Observation!.Kind);
    }

    [Fact]
    public void TryRead_ReturnsNullForOrdinaryDirectoryAndMissingPath()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"codelaxy-tag-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            Assert.Null(WindowsReparseTag.TryRead(directory));
            Assert.Null(WindowsReparseTag.TryRead(Path.Combine(directory, "missing")));
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    // repository/link is a junction to target, which holds deeper/file.txt; repository/plain is
    // an ordinary directory.
    private sealed class JunctionArea : IDisposable
    {
        public JunctionArea()
        {
            var root = Path.Combine(Path.GetTempPath(), $"codelaxy-junction-{Guid.NewGuid():N}");
            Root = root;
            Repository = Path.Combine(root, "repository");
            Target = Path.Combine(root, "target");
            Junction = Path.Combine(Repository, "link");

            Directory.CreateDirectory(Path.Combine(Repository, "plain"));
            Directory.CreateDirectory(Path.Combine(Target, "deeper"));
            File.WriteAllText(Path.Combine(Target, "deeper", "file.txt"), "behind\n");

            if (OperatingSystem.IsWindows())
            {
                GitSnapshotJunctionPathTests.CreateJunction(Junction, Target);
            }
        }

        public string Root { get; }

        public string Repository { get; }

        public string Target { get; }

        public string Junction { get; }

        public void Dispose()
        {
            if (Directory.Exists(Junction))
            {
                Directory.Delete(Junction);
            }

            Directory.Delete(Root, recursive: true);
        }
    }
}
