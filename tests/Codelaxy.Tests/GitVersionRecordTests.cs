namespace Codelaxy.Tests;

// P1.2-CR-004: the fixture writes the version line (see GitVersionRecordFixture); these tests make the
// class run and pin the rules that derive the base version and read the list of covered versions.
public sealed class GitVersionRecordTests : IClassFixture<GitVersionRecordFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly GitVersionRecordFixture _fixture;

    public GitVersionRecordTests(GitVersionRecordFixture fixture)
    {
        _fixture = fixture;
    }

    public static TheoryData<string, string> InvalidCoverageLists =>
        new()
        {
            {
                List(Entry("2.56.1", "17", Commit, "git version 2.56.1.windows.1", null)),
                "missing field 'linux'"
            },
            {
                List(
                    Entry(
                        "2.56",
                        "17",
                        Commit,
                        "git version 2.56.1.windows.1",
                        "git version 2.56.1"
                    )
                ),
                "base '2.56'"
            },
            {
                List(
                    Entry(
                        "2.56.1",
                        "0",
                        Commit,
                        "git version 2.56.1.windows.1",
                        "git version 2.56.1"
                    )
                ),
                "ciRun of 2.56.1"
            },
            {
                List(
                    Entry(
                        "2.56.1",
                        "\"17\"",
                        Commit,
                        "git version 2.56.1.windows.1",
                        "git version 2.56.1"
                    )
                ),
                "Number"
            },
            {
                List(
                    Entry(
                        "2.56.1",
                        "17",
                        "abc123",
                        "git version 2.56.1.windows.1",
                        "git version 2.56.1"
                    )
                ),
                "commit of 2.56.1"
            },
            {
                List(
                    Entry(
                        "2.56.1",
                        "17",
                        Commit,
                        "git version 2.56.0.windows.4",
                        "git version 2.56.1"
                    )
                ),
                "windows 'git version 2.56.0.windows.4'"
            },
            {
                List(Entry("2.56.1", "17", Commit, "git version 2.56.1.windows.1", "2.56.1")),
                "Unexpected output of git --version"
            },
            {
                List(
                    Entry(
                        "2.56.1",
                        "17",
                        Commit,
                        "git version 2.56.1.windows.1",
                        "git version 2.56.1"
                    ),
                    Entry(
                        "2.56.1",
                        "18",
                        Commit,
                        "git version 2.56.1.windows.2",
                        "git version 2.56.1"
                    )
                ),
                "listed twice"
            },
            { "{ \"schema\": 2, \"covered\": [] }", "unknown schema" },
            { "{ \"schema\": 1 }", "missing field 'covered'" },
            { "{ \"covered\": [] }", "missing field 'schema'" },
            { "xyz", "is an invalid start of a value" },
        };

    [Fact]
    public void RecordsTheGitVersionOfThisRun()
    {
        Assert.StartsWith(
            GitVersionRecordFixture.Prefix + " ",
            _fixture.Line,
            StringComparison.Ordinal
        );
        Assert.Equal(GitVersionRecord.ParseBaseVersion(_fixture.Full), _fixture.Base);
    }

    [Theory]
    [InlineData("git version 2.56.1", "2.56.1")]
    [InlineData("git version 2.56.1.windows.1", "2.56.1")]
    [InlineData("git version 2.53.0", "2.53.0")]
    [InlineData("git version 10.0.12.windows.31", "10.0.12")]
    public void ParseBaseVersion_AcceptsPlainAndWindowsVersions(string full, string expected)
    {
        Assert.Equal(expected, GitVersionRecord.ParseBaseVersion(full));
    }

    [Theory]
    [InlineData("")]
    [InlineData("git version 2.56")]
    [InlineData("git version 2.56.1.vfs.0.0")]
    [InlineData("git version 2.39.3 (Apple Git-146)")]
    [InlineData("git version 2.56.1\ncpu: x86_64")]
    [InlineData("version 2.56.1")]
    public void ParseBaseVersion_RejectsAnyOtherShape(string full)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            GitVersionRecord.ParseBaseVersion(full)
        );

        Assert.StartsWith(
            "Unexpected output of git --version",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void ParseCoveredBaseVersions_AcceptsCompleteEntriesAndAnEmptyList()
    {
        var two = List(
            Entry("2.56.1", "17", Commit, "git version 2.56.1.windows.1", "git version 2.56.1"),
            Entry("2.55.0", "9", Commit, "git version 2.55.0.windows.5", "git version 2.55.0")
        );

        Assert.Equal(
            ["2.55.0", "2.56.1"],
            GitVersionRecord.ParseCoveredBaseVersions(two, "test").Order(StringComparer.Ordinal)
        );
        Assert.Empty(
            GitVersionRecord.ParseCoveredBaseVersions("{ \"schema\": 1, \"covered\": [] }", "test")
        );
    }

    [Theory]
    [MemberData(nameof(InvalidCoverageLists))]
    public void ParseCoveredBaseVersions_RejectsAnyIncompleteOrInconsistentEntry(
        string json,
        string expectedReason
    )
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            GitVersionRecord.ParseCoveredBaseVersions(json, "test")
        );

        Assert.StartsWith(
            "The list of covered Git versions is unreadable: 'test': ",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Contains(expectedReason, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DescribeFailure_NamesTheExitCodeTheFailureKindAndStandardError()
    {
        Assert.Equal(
            "git --version did not succeed (exit code: 129, failure: None): 'unknown option: --x'",
            GitVersionRecord.DescribeFailure(129, "None", "unknown option: --x\n")
        );
        Assert.Equal(
            "git --version did not succeed (exit code: none, failure: LaunchFailure): ''",
            GitVersionRecord.DescribeFailure(null, "LaunchFailure", "")
        );
    }

    private static string List(params string[] entries) =>
        "{ \"schema\": 1, \"covered\": [" + string.Join(", ", entries) + "] }";

    private static string Entry(
        string baseVersion,
        string ciRun,
        string commit,
        string windows,
        string? linux
    )
    {
        var linuxField = linux is null ? "" : $", \"linux\": \"{linux}\"";

        return $"{{ \"base\": \"{baseVersion}\", \"ciRun\": {ciRun}, \"commit\": \"{commit}\", "
            + $"\"windows\": \"{windows}\"{linuxField} }}";
    }
}
