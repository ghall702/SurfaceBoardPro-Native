using System.Runtime.InteropServices;
using System.Text;
using WhiteboardPro.Core.Api;

namespace WhiteboardPro.App.Platform;

/// <summary>
/// The device key in Windows Credential Manager (DPAPI-protected, per user). Uses the same generic
/// credential the Tauri version of Whiteboard Pro wrote (keyring-rs: target "device-key.GHT Whiteboard Pro",
/// UTF-16 blob), so a key pasted into the old app keeps working here. Nothing else ever stores the key.
/// </summary>
internal sealed class CredentialStore : ICredentialStore
{
    private const string Service = "GHT Whiteboard Pro";
    private const string User = "device-key";
    private const string Target = User + "." + Service;

    public string Description => "Windows Credential Manager";

    public string? Read()
    {
        if (!Win32.CredRead(Target, Win32.CRED_TYPE_GENERIC, 0, out var ptr)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<Win32.CREDENTIALW>(ptr);
            if (cred.CredentialBlob == 0 || cred.CredentialBlobSize == 0) return null;
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            // keyring-rs (and this app) store UTF-16; fall back to UTF-8 for anything written elsewhere.
            var utf16 = bytes.Length % 2 == 0 ? Encoding.Unicode.GetString(bytes) : null;
            var key = utf16 is not null && utf16.StartsWith(DeviceKey.Prefix, StringComparison.Ordinal) ? utf16 : Encoding.UTF8.GetString(bytes);
            Array.Clear(bytes);
            return DeviceKey.LooksValid(key) ? key : null;
        }
        finally { Win32.CredFree(ptr); }
    }

    public void Write(string key)
    {
        var blob = Encoding.Unicode.GetBytes(key);
        var target = Marshal.StringToHGlobalUni(Target);
        var user = Marshal.StringToHGlobalUni(User);
        var comment = Marshal.StringToHGlobalUni("Whiteboard Pro device key (georgehalltuition.com)");
        var data = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, data, blob.Length);
            var cred = new Win32.CREDENTIALW
            {
                Type = Win32.CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = user,
                Comment = comment,
                CredentialBlob = data,
                CredentialBlobSize = (uint)blob.Length,
                Persist = Win32.CRED_PERSIST_ENTERPRISE,
            };
            if (!Win32.CredWrite(cred, 0)) throw new InvalidOperationException($"CredWrite failed (error {Marshal.GetLastPInvokeError()})");
        }
        finally
        {
            unsafe { new Span<byte>((void*)data, blob.Length).Clear(); }
            Array.Clear(blob);
            Marshal.FreeHGlobal(data); Marshal.FreeHGlobal(target); Marshal.FreeHGlobal(user); Marshal.FreeHGlobal(comment);
        }
    }

    public void Delete()
    {
        if (!Win32.CredDelete(Target, Win32.CRED_TYPE_GENERIC, 0) && Marshal.GetLastPInvokeError() != Win32.ERROR_NOT_FOUND)
            throw new InvalidOperationException($"CredDelete failed (error {Marshal.GetLastPInvokeError()})");
    }
}
