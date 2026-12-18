namespace Codelaxy.Tests;

public sealed class TestExecutableTests
{
    // The shell cannot create the file and ends without reading the script, which is larger than
    // a pipe holds. The message must still say what the shell reported, not only "Broken pipe".
    [LinuxOnlyFact]
    public void WriteScript_ReportsWhyTheChildProcessFailed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"codelaxy-missing-{Guid.NewGuid():N}", "git");

        var exception = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            TestExecutable.WriteScript(path, new string('#', 300_000))
        );

        Assert.Contains("/bin/sh failed: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains(path, exception.Message, StringComparison.Ordinal);
    }
}
