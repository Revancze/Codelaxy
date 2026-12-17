namespace Codelaxy.Tests;

// A fact that needs to create a directory symbolic link on Windows. Without that right
// (Developer Mode or the privilege) it is reported as skipped instead of passing without
// checking anything; on other systems it is skipped as well.
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsSymbolicLinkFactAttribute : FactAttribute
{
    public WindowsSymbolicLinkFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Windows filesystem semantics.";
        }
        else if (!CanCreateDirectorySymbolicLink())
        {
            Skip = "Requires the right to create symbolic links on Windows.";
        }
    }

    private static bool CanCreateDirectorySymbolicLink()
    {
        var root = Path.Combine(Path.GetTempPath(), $"codelaxy-symlink-probe-{Guid.NewGuid():N}");
        var link = Path.Combine(root, "link");

        Directory.CreateDirectory(root);

        try
        {
            Directory.CreateSymbolicLink(link, root);

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            Directory.Delete(root);
        }
    }
}
