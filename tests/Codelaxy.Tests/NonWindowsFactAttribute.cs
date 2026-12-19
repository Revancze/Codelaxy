namespace Codelaxy.Tests;

// A fact that needs Unix path semantics. On Windows it is reported as skipped
// instead of passing without checking anything.
[AttributeUsage(AttributeTargets.Method)]
public sealed class NonWindowsFactAttribute : FactAttribute
{
    public NonWindowsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Requires Unix path semantics.";
        }
    }
}
