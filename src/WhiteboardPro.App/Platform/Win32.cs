using System.Runtime.InteropServices;

namespace WhiteboardPro.App.Platform;

/// <summary>Documented Win32 calls only (LibraryImport, AOT-friendly), as in NativeWrite.</summary>
internal static partial class Win32
{
    // ---- Keep the screen awake during a lesson -------------------------------------------------
    [Flags]
    public enum ExecutionState : uint { SystemRequired = 0x1, DisplayRequired = 0x2, Continuous = 0x80000000 }

    [LibraryImport("kernel32.dll")]
    public static partial ExecutionState SetThreadExecutionState(ExecutionState flags);

    // ---- Bring the running copy to the front -------------------------------------------------------
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindow(string? className, string windowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int cmd);

    public static void ActivateExistingWindow(string title)
    {
        var h = FindWindow(null, title);
        if (h == 0) return;
        ShowWindow(h, 9 /* SW_RESTORE */);
        SetForegroundWindow(h);
    }

    // ---- Credential Manager ---------------------------------------------------------------------
    public const uint CRED_TYPE_GENERIC = 1;
    public const uint CRED_PERSIST_LOCAL_MACHINE = 2;
    public const uint CRED_PERSIST_ENTERPRISE = 3;
    public const int ERROR_NOT_FOUND = 1168;

    [StructLayout(LayoutKind.Sequential)]
    public struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public nint TargetName;
        public nint Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public nint TargetAlias;
        public nint UserName;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredRead(string target, uint type, uint flags, out nint credential);

    [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredWrite(in CREDENTIALW credential, uint flags);

    [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CredDelete(string target, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    public static partial void CredFree(nint buffer);
}
