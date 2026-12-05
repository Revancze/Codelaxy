namespace Codelaxy.Tests;

// P1.2-CR-004: the fixture writes the version line (see GitVersionRecordFixture); these tests make the
// class run and pin the rule that derives the base version.
public sealed class GitVersionRecordTests : IClassFixture<GitVersionRecordFixture>
{
    private readonly GitVersionRecordFixture _fixture;

    public GitVersionRecordTests(GitVersionRecordFixture fixture)
    {
        _fixture = fixture;
    }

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
}
