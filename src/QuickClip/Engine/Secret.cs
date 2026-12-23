using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace QuickClip.Engine;

/// <summary>Stores a secret so that only this Windows user can read it back.</summary>
public static class Secret
{
    public static string Protect(string text) => text == "" ? "" : Convert.ToBase64String(Run(Encoding.UTF8.GetBytes(text), true));

    public static string Unprotect(string stored)
    {
        if (stored == "") return "";
        try { return Encoding.UTF8.GetString(Run(Convert.FromBase64String(stored), false)); }
        catch (Exception e) when (e is FormatException or Win32Exception) { return ""; } // copied from another PC
    }

    private static byte[] Run(byte[] data, bool protect)
    {
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
            const int noPrompts = 1;
            var ok = protect
                ? CryptProtectData(ref input, null, 0, 0, 0, noPrompts, out var output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, noPrompts, out output);
            if (!ok) throw new Win32Exception();
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            LocalFree(output.Data);
            return result;
        }
        finally { pin.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(ref Blob input, string? name, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref Blob input, nint name, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
}
