// Codex command-based authentication. Reads only the named Windows generic credential.
using System;
using System.Runtime.InteropServices;
using System.Text;

internal static class XngCredential
{
    private const string Target = "Codex:Xingchi:api.xingchiapi.com";

    [StructLayout(LayoutKind.Sequential)]
    private struct Credential
    {
        public uint Flags, Type;
        public IntPtr TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string name, uint type, uint flags, out IntPtr result);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr value);

    private static int Main(string[] args)
    {
        if (args.Length != 0 || !Console.IsOutputRedirected) return 1;
        IntPtr ptr;
        if (!CredReadW(Target, 1, 0, out ptr)) return 2;
        byte[] password = null, token = null;
        try
        {
            var cred = (Credential)Marshal.PtrToStructure(ptr, typeof(Credential));
            if (cred.BlobSize == 0 || cred.BlobSize > 2560 || (cred.BlobSize % 2) != 0) return 3;
            password = new byte[cred.BlobSize];
            Marshal.Copy(cred.Blob, password, 0, password.Length);
            token = Encoding.Convert(Encoding.Unicode, Encoding.UTF8, password);
            foreach (byte b in token) if (b <= 32 || b > 126) return 3;
            using (var output = Console.OpenStandardOutput()) output.Write(token, 0, token.Length);
            return 0;
        }
        catch { return 4; }
        finally
        {
            if (password != null) Array.Clear(password, 0, password.Length);
            if (token != null) Array.Clear(token, 0, token.Length);
            CredFree(ptr);
        }
    }
}
