using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Codelaxy.Git;

// Reads the reparse tag of a link itself. The link is opened with OpenReparsePoint, so its
// target is never opened or followed. It makes no trust decision.
internal static class WindowsReparseTag
{
    internal const uint SymbolicLink = 0xA000000C;
    internal const uint MountPoint = 0xA0000003;

    private const uint ReadAttributes = 0x00000080;
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileAttributeTagInfoClass = 9;
    private const uint ReparsePointAttribute = 0x00000400;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    // The tag, or null when it cannot be read or the entry is not a reparse point.
    internal static uint? TryRead(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        using var handle = CreateFileW(
            path,
            ReadAttributes,
            ShareAll,
            IntPtr.Zero,
            OpenExisting,
            BackupSemantics | OpenReparsePoint,
            IntPtr.Zero
        );

        if (handle.IsInvalid)
        {
            return null;
        }

        if (
            !GetFileInformationByHandleEx(
                handle,
                FileAttributeTagInfoClass,
                out var native,
                (uint)Marshal.SizeOf<NativeAttributeTagInfo>()
            )
            || (native.FileAttributes & ReparsePointAttribute) == 0
        )
        {
            return null;
        }

        return native.ReparseTag;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        CharSet = CharSet.Unicode,
        ExactSpelling = true,
        SetLastError = true
    )]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile
    );

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle,
        int informationClass,
        out NativeAttributeTagInfo information,
        uint bufferSize
    );
}
