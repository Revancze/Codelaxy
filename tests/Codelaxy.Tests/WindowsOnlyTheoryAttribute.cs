namespace Codelaxy.Tests;

// A theory that needs Windows file-system semantics. On other systems it is reported
// as skipped instead of passing without checking anything.
[AttributeUsage(AttributeTargets.Method)]
public sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
{
    public WindowsOnlyTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Requires Windows filesystem semantics.";
        }
    }
}
