namespace Codelaxy.Tests;

// P1.2-D-004: W is the identity of the bytes on disk. Line endings are not normalised and no
// clean filter runs, even where Git maps the file to the same blob. The independence of core.autocrlf
// is covered by GitSnapshotBuilderTests.BuildAsync_FingerprintsDoNotDependOnCoreAutoCrlfConfiguration,
// a clean filter on an untracked file by GitSnapshotCleanFilterTests.
public sealed class GitSnapshotByteContentTests
{
    private const string Lf = "one\ntwo\n";
    private const string CrLf = "one\r\ntwo\r\n";

    [Fact]
    public async Task BuildAsync_DistinguishesLineEndingsOfTrackedFileWithSameBlob()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", Lf);
        await area.CommitAllAsync(repository, "text");
        await area.GitAsync(repository, "config", "--local", "core.autocrlf", "true");
        var lf = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", CrLf);
        Assert.True(await HasStagedBlobAsync(area, repository), "Not the same blob.");
        var crLf = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(lf, crLf));
    }

    [Fact]
    public async Task BuildAsync_DistinguishesLineEndingsOfUntrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await area.GitAsync(repository, "config", "--local", "core.autocrlf", "true");
        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", Lf);
        var lfObject = await area.HashFileAsync(repository, "text.txt", filters: true);
        var lf = await area.SnapshotAsync(repository);

        // With conversion Git gives both files the same object.
        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", CrLf);
        Assert.Equal(lfObject, await area.HashFileAsync(repository, "text.txt", filters: true));
        var crLf = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(lf, crLf));
    }

    // The filter is a fixed string, configured with --local, that upper-cases its input and
    // leaves a marker next to the repository, inside the temporary directory of the test.
    [Fact]
    public async Task BuildAsync_DoesNotRunCleanFilterForTrackedFile()
    {
        using var area = new GitSnapshotTestArea();
        var filtered = await area.CreateRepositoryAsync("filtered");
        var control = await area.CreateRepositoryAsync("control");
        var marker = Path.Combine(area.Root, "filter-ran.txt");

        foreach (var repository in (string[])[filtered, control])
        {
            await GitSnapshotTestArea.WriteAsync(repository, ".gitattributes", "*.txt filter=t1\n");
            await area.CommitAllAsync(repository, "attributes");
            await GitSnapshotTestArea.WriteAsync(repository, "tracked.txt", "edited\n");
        }

        await area.GitAsync(
            filtered,
            "config",
            "--local",
            "filter.t1.clean",
            "sh -c 'echo ran >> ../filter-ran.txt; tr a-z A-Z'"
        );

        // Positive control: where filters are allowed, the filter runs and changes the object.
        var raw = await area.HashFileAsync(filtered, "tracked.txt", filters: false);
        Assert.False(File.Exists(marker), "CONTROL: --no-filters ran the clean filter.");
        Assert.NotEqual(raw, await area.HashFileAsync(filtered, "tracked.txt", filters: true));
        Assert.True(File.Exists(marker), "POSITIVE CONTROL: the clean filter did not run.");
        File.Delete(marker);

        var first = await area.SnapshotAsync(filtered);
        Assert.False(File.Exists(marker), "BuildAsync ran the clean filter of a tracked file.");
        var second = await area.SnapshotAsync(control);

        Assert.Equal("", GitSnapshotTestArea.Changed(first, second));
    }

    [Theory]
    [InlineData("* text=auto", true)]
    [InlineData("* text=auto eol=crlf", true)]
    [InlineData("* text=auto eol=lf", true)]
    [InlineData("* -text", false)]
    public async Task BuildAsync_DistinguishesLineEndingsWhateverGitattributesSay(
        string attributes,
        bool sameBlob
    )
    {
        using var area = new GitSnapshotTestArea();
        var repository = await area.CreateRepositoryAsync("repository");
        await GitSnapshotTestArea.WriteAsync(repository, ".gitattributes", attributes + "\n");
        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", Lf);
        await area.CommitAllAsync(repository, "text");
        var lf = await area.SnapshotAsync(repository);

        await GitSnapshotTestArea.WriteAsync(repository, "text.txt", CrLf);
        Assert.Equal(sameBlob, await HasStagedBlobAsync(area, repository));
        var crLf = await area.SnapshotAsync(repository);

        Assert.Equal("W", GitSnapshotTestArea.Changed(lf, crLf));
    }

    [Fact]
    public async Task BuildAsync_DistinguishesCheckoutsOfSameCommitWithDifferentLineEndings()
    {
        using var area = new GitSnapshotTestArea();
        var source = await area.CreateRepositoryAsync("source");
        var converted = await area.CloneAsync(source, "converted", "-c", "core.autocrlf=true");
        var verbatim = await area.CloneAsync(source, "verbatim", "-c", "core.autocrlf=false");

        Assert.Equal(
            "committed\r\n",
            await File.ReadAllTextAsync(Path.Combine(converted, "tracked.txt"))
        );
        Assert.Equal(
            "committed\n",
            await File.ReadAllTextAsync(Path.Combine(verbatim, "tracked.txt"))
        );
        Assert.Equal("", await area.GitAsync(converted, "status", "--porcelain"));
        Assert.Equal("", await area.GitAsync(verbatim, "status", "--porcelain"));

        var first = await area.SnapshotAsync(converted);
        var second = await area.SnapshotAsync(verbatim);

        Assert.Equal("W", GitSnapshotTestArea.Changed(first, second));
    }

    // Whether Git, with its conversions, maps text.txt to the blob in the index. `git status` is
    // no evidence: it can report a file of another size as modified without reading it.
    private static async Task<bool> HasStagedBlobAsync(GitSnapshotTestArea area, string repository)
    {
        var staged = await area.GitAsync(repository, "rev-parse", ":text.txt");
        var onDisk = await area.HashFileAsync(repository, "text.txt", filters: true);

        return string.Equals(staged.Trim(), onDisk, StringComparison.Ordinal);
    }
}
