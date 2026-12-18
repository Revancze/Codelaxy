using System.Diagnostics;

namespace Codelaxy.Tests;

// Creates programs that a test starts right away. Linux refuses to start a file that any process
// holds open for writing ("Text file busy"). If the test process wrote the file itself, a process
// that a parallel test is just starting could inherit the open file and hold it for a moment. A
// child process writes it here, so the test process never has it open for writing.
internal static class TestExecutable
{
    public static void WriteScript(string path, string script)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, script);
            return;
        }

        RunChild("/bin/sh", ["-c", "cat > \"$1\" && chmod 700 \"$1\"", "sh", path], script);
    }

    public static void Copy(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Copy(source, destination);
            return;
        }

        RunChild("/bin/cp", ["--", source, destination], standardInput: "");
    }

    private static void RunChild(string program, string[] arguments, string standardInput)
    {
        var startInfo = new ProcessStartInfo(program, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(startInfo)!;
        string? writeError = null;

        try
        {
            process.StandardInput.Write(standardInput);
            process.StandardInput.Close();
        }
        catch (IOException exception)
        {
            // The child ended before it read everything; its standard error says why.
            writeError = exception.Message;
        }

        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(
            process.ExitCode == 0 && writeError is null,
            $"{program} failed: {standardError}{writeError}"
        );
    }
}
