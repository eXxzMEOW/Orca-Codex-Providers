using System;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;

internal static class Protect
{
    // The UI never materializes the password as a managed string or sends it to
    // Node. Wipe the temporary clear-text buffers on every exit path.
    internal static string Seal(SecureString password, byte[] entropy = null)
    {
        if (password.Length == 0) return null;
        if (password.Length > 8192) throw new ArgumentException();
        byte[] key = new byte[password.Length];
        IntPtr buffer = IntPtr.Zero;
        try
        {
            buffer = Marshal.SecureStringToGlobalAllocUnicode(password);
            for (int i = 0; i < key.Length; i++)
            {
                short c = Marshal.ReadInt16(buffer, i * 2);
                if (c < 33 || c > 126) throw new ArgumentException();
                key[i] = (byte)c;
            }
            return Convert.ToBase64String(ProtectedData.Protect(key, entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(buffer);
            Array.Clear(key, 0, key.Length);
        }
    }
}
