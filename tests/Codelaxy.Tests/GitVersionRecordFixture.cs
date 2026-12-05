using Codelaxy.Git;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Codelaxy.Tests;

// P1.2-CR-004: a test run that includes GitVersionRecordTests (the whole suite does) records, in the
// normal `dotnet test` output, which Git the tests use and whether its base version (major.minor.patch)
// is in docs/git-version-coverage.json. A run with a filter that leaves this class out records nothing;
// the Golden isolation runs of tests/verify_golden_git_config.py are such runs, and the class names must
// not match their filter. The line goes out as an xUnit diagnostic message (xunit.runner.json:
// "diagnosticMessages": true), the only channel that the console shows for a passing test. A version
// outside the list does not fail anything; it is "not covered". An unexpected answer of Git, or a missing
// or unreadable list, fails the test class.
public sealed class GitVersionRecordFixture
{
    public const string Prefix = "CLX-GIT-VERSION";

    public GitVersionRecordFixture(IMessageSink diagnosticMessageSink)
    {
        var workingDirectory = Directory.GetCurrentDirectory();
        var runner = new GitProcessRunner();
        var path = runner
            .CreateProcessStartInfo(workingDirectory, ["--version"], readOnly: true)
            .FileName;
        var result = runner.RunAsync(workingDirectory, ["--version"]).GetAwaiter().GetResult();

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                GitVersionRecord.DescribeFailure(
                    result.ExitCode,
                    result.FailureKind.ToString(),
                    result.StandardError
                )
            );
        }

        Full = result.StandardOutput.Trim();
        Base = GitVersionRecord.ParseBaseVersion(Full);
        Covered = GitVersionRecord.ReadCoveredBaseVersions().Contains(Base);
        Line =
            $"{Prefix} os={GitVersionRecord.OperatingSystemName} base={Base} "
            + $"coverage={(Covered ? "covered" : "not covered")} full='{Full}' path='{path}'";

        diagnosticMessageSink.OnMessage(new DiagnosticMessage(Line));
    }

    public string Full { get; }

    public string Base { get; }

    public bool Covered { get; }

    public string Line { get; }
}
