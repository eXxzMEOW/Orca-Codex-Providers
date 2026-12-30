using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static partial class Catalog
{
    // The test assembly substitutes both the Windows credential and HTTP.
    // The production entry point always constructs WindowsPlatform itself.
    internal interface IPlatform
    {
        byte[] Xingchi();
        HttpMessageHandler CreateHandler();
    }

    private sealed class WindowsPlatform : IPlatform
    {
        private const string Target = "Codex:Xingchi:api.xingchiapi.com";
        private const uint Generic = 1;
        private const int NotFound = 1168;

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

        [DllImport("advapi32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
        private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr result);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr value);

        public byte[] Xingchi()
        {
            // A redirected local profile must not pick up the desktop user's vault.
            if (!String.Equals(Local,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                               StringComparison.OrdinalIgnoreCase)) return null;
            IntPtr ptr;
            if (!CredReadW(Target,Generic,0,out ptr))
            {
                if (Marshal.GetLastWin32Error() == NotFound) return null;
                throw new InvalidOperationException();
            }
            try
            {
                var value = (Credential)Marshal.PtrToStructure(ptr,typeof(Credential));
                if (value.Type != Generic || value.Blob == IntPtr.Zero || value.BlobSize < 2 || value.BlobSize > 2560 ||
                    !String.Equals(Marshal.PtrToStringUni(value.TargetName),Target,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException();
                var bytes = new byte[value.BlobSize];
                Marshal.Copy(value.Blob,bytes,0,bytes.Length);
                return bytes;
            }
            finally { CredFree(ptr); }
        }

        public HttpMessageHandler CreateHandler()
        {
            return new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false, UseDefaultCredentials=false };
        }
    }

    // The original PowerShell adapter stores a hex-encoded CurrentUser blob.
    // Never run the configured command, migrate the file or accept a path over IPC.
    private static byte[] AgentRouter()
    {
        string path = Path.Combine(Local,"Codex-AgentRouter.dpapi");
        if (!KeyFile(path,65540)) return null;
        string hex = File.ReadAllText(path,Encoding.ASCII).Trim();
        if (hex.Length < 128 || hex.Length > 65536 || hex.Length % 2 != 0) throw new InvalidOperationException();
        var bytes = new byte[hex.Length/2];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(2*i,2),16);
        return ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);
    }

    // Both legacy adapters store UTF-16LE. Accept only printable ASCII as in
    // the chat adapters. The request header stays inside this one-shot process.
    private static string WindowsKey(byte[] bytes)
    {
        if (bytes == null) return null;
        try
        {
            if (bytes.Length < 2 || bytes.Length > 16384 || bytes.Length % 2 != 0) throw new InvalidOperationException();
            for (int i = 0; i < bytes.Length; i += 2)
                if (bytes[i] < 33 || bytes[i] > 126 || bytes[i+1] != 0) throw new InvalidOperationException();
            return Encoding.Unicode.GetString(bytes);
        }
        finally { Array.Clear(bytes,0,bytes.Length); }
    }
}
