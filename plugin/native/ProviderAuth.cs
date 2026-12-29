using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

// Referenced only by NEW provider entries. The two pre-existing helpers and
// their vaults are independent. This command never handles interactive input.
internal static class ProviderAuth
{
    private static bool CalledByCodex()
    {
        if (!Console.IsOutputRedirected) return false;
        using (Process current = Process.GetCurrentProcess())
        using (ManagementObject process = new ManagementObject("Win32_Process.Handle='" + current.Id + "'"))
        using (Process parent = Process.GetProcessById(Convert.ToInt32(process["ParentProcessId"])))
        {
            string name = parent.ProcessName;
            return name.Equals("codex", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("codex-x86_64-pc-windows-msvc", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("codex-aarch64-pc-windows-msvc", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int Main(string[] args)
    {
        byte[] clear = null;
        try
        {
            if (args.Length != 1 || !Regex.IsMatch(args[0], @"\Aorca_[0-9a-f]{32}\z") || !CalledByCodex()) return 2;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, args[0] + ".dpapi");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < 64 || file.Length > 24576) return 3;
            clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            if (clear.Length == 0 || clear.Length > 8192) return 4;
            foreach (byte b in clear) if (b < 33 || b > 126) return 4;
            using (Stream pipe = Console.OpenStandardOutput())
            {
                pipe.Write(clear, 0, clear.Length);
                pipe.WriteByte(10);
            }
            return 0;
        }
        catch { Console.Error.WriteLine("Codex credential unavailable for this Windows account."); return 5; }
        finally { if (clear != null) Array.Clear(clear, 0, clear.Length); }
    }
}
