using System.Diagnostics;

namespace Codelaxy.F10GitProxy;

// P1.2 R-003: changes the repository once between the two observations of
// GitSnapshotBuilder.BuildAsync. Each observation starts with repository discovery,
// whose first Git call is `rev-parse --is-inside-work-tree` run in the start
// directory (no -C). The first such call only leaves f10-drift-seen.bin; the second
// one, at the start of the second observation and after a complete first one,
// changes "../repository" and writes f10-hit.bin before the call is forwarded.
// Later calls are only forwarded. The call must run in exactly "../repository";
// any other working directory ends in "F10 repository mismatch." without a change.
//   drift-worktree: appends a line to the tracked victim (working tree only)
//   drift-index:    `git add -- <victim>` (index only, when the victim was changed
//                   before the first observation)
//   drift-head:     `git commit --allow-empty` (HEAD only)
// Configurations whose line 3 is not a drift mode are left to GitProxy unchanged.
internal static class DriftProxy
{
    private const string ConfigurationFileName = "f10-git-proxy.conf";
    private const string HitFileName = "f10-hit.bin";
    private const string SeenFileName = "f10-drift-seen.bin";

    private const string WorkTreeMode = "drift-worktree";
    private const string IndexMode = "drift-index";
    private const string HeadMode = "drift-head";

    // null when the configuration is not a drift configuration; otherwise the exit code.
    public static async Task<int?> TryRunAsync(string[] arguments)
    {
        var configurationPath = Path.Combine(AppContext.BaseDirectory, ConfigurationFileName);

        if (!File.Exists(configurationPath))
        {
            return null;
        }

        var lines = await File.ReadAllLinesAsync(configurationPath);

        if (lines.Length < 3 || !IsDriftMode(lines[2]))
        {
            return null;
        }

        if (
            lines.Length != 3
            || !Path.IsPathFullyQualified(lines[0])
            || !File.Exists(lines[0])
            || !IsPlainFileName(lines[1])
        )
        {
            await Console.Error.WriteLineAsync("Invalid F10 Git proxy configuration.");
            return 2;
        }

        var realGit = lines[0];
        var victim = lines[1];
        var mode = lines[2];

        var expectedRepository = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "repository")
        );
        var hitPath = Path.Combine(AppContext.BaseDirectory, HitFileName);
        var seenPath = Path.Combine(AppContext.BaseDirectory, SeenFileName);

        if (!File.Exists(hitPath) && IsWorkTreeProbe(arguments))
        {
            if (!IsExpectedRepository(Environment.CurrentDirectory, expectedRepository))
            {
                await Console.Error.WriteLineAsync("F10 repository mismatch.");
                return 5;
            }

            if (!File.Exists(seenPath))
            {
                await File.WriteAllBytesAsync(seenPath, []);
            }
            else
            {
                var changed = await ChangeRepositoryAsync(
                    realGit,
                    mode,
                    expectedRepository,
                    victim
                );

                if (changed != 0)
                {
                    return changed;
                }

                await File.WriteAllTextAsync(hitPath, mode + "\n");
            }
        }

        return await ForwardAsync(realGit, arguments);
    }

    private static bool IsDriftMode(string mode) => mode is WorkTreeMode or IndexMode or HeadMode;

    private static bool IsWorkTreeProbe(string[] arguments) =>
        arguments.Length == 2
        && arguments[0] == "rev-parse"
        && arguments[1] == "--is-inside-work-tree";

    private static async Task<int> ChangeRepositoryAsync(
        string realGit,
        string mode,
        string repository,
        string victim
    )
    {
        var victimPath = Path.Combine(repository, victim);

        if (!File.Exists(victimPath))
        {
            await Console.Error.WriteLineAsync("F10 victim already missing.");
            return 4;
        }

        if (mode == WorkTreeMode)
        {
            await File.AppendAllTextAsync(victimPath, "R-003 drift\n");
            return 0;
        }

        string[] gitArguments =
            mode == IndexMode
                ? ["-C", repository, "add", "--", victim]
                :
                [
                    "-C",
                    repository,
                    "-c",
                    "user.name=Codelaxy Tests",
                    "-c",
                    "user.email=codelaxy@example.invalid",
                    "commit",
                    "--allow-empty",
                    "-m",
                    "R-003 drift",
                ];

        var startInfo = CreateStartInfo(realGit, gitArguments);

        using var git =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to launch real Git.");

        git.StandardInput.Close();

        var output = git.StandardOutput.ReadToEndAsync();
        var error = git.StandardError.ReadToEndAsync();

        await Task.WhenAll(output, error, git.WaitForExitAsync());

        if (git.ExitCode != 0)
        {
            await Console.Error.WriteLineAsync("F10 drift change failed: " + await error);
            return 7;
        }

        return 0;
    }

    // Plain forwarding: standard input, output and error pass through unchanged.
    private static async Task<int> ForwardAsync(string realGit, string[] arguments)
    {
        var startInfo = CreateStartInfo(realGit, arguments);

        using var git =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to launch real Git.");

        await Task.WhenAll(
            ForwardInputAsync(git),
            git.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()),
            git.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError()),
            git.WaitForExitAsync()
        );

        return git.ExitCode;
    }

    private static ProcessStartInfo CreateStartInfo(string realGit, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(realGit)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static async Task ForwardInputAsync(Process git)
    {
        try
        {
            await Console.OpenStandardInput().CopyToAsync(git.StandardInput.BaseStream);
        }
        catch (IOException) when (git.HasExited)
        {
            // Git can finish before consuming all standard input.
        }
        finally
        {
            git.StandardInput.Close();
        }
    }

    private static bool IsExpectedRepository(string requested, string expectedRepository) =>
        string.Equals(
            Path.GetFullPath(requested),
            expectedRepository,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal
        );

    private static bool IsPlainFileName(string name) =>
        name.Length > 0
        && name is not "." and not ".."
        && name.IndexOfAny(['/', '\\', '\0']) < 0
        && string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
}
