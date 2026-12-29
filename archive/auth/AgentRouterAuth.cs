// Local Codex auth command. The sole output is the credential on Codex's private stdout pipe.
// Never print the input, the decrypted value, or an exception to the terminal.
using System;
using System.IO;
using System.Diagnostics;
using System.Management;
using System.Security.Cryptography;
using System.Text;

internal static class AgentRouterAuth
{
    private static bool InvokedByCodex()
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
        byte[] key = null;
        try
        {
            if (args.Length != 0 || !InvokedByCodex()) return 2;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Codex-AgentRouter.dpapi");
            if (!File.Exists(path)) { Console.Error.WriteLine("AgentRouter key has not been saved in Windows."); return 3; }
            string hex = File.ReadAllText(path, Encoding.ASCII).Trim();
            if (hex.Length == 0 || (hex.Length & 1) != 0 || hex.Length > 65536) return 4;
            byte[] data = new byte[hex.Length / 2];
            for (int i = 0; i < data.Length; i++) data[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            clear = ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
            if (clear.Length == 0 || (clear.Length & 1) != 0) return 5;
            // Windows PowerShell ConvertFrom-SecureString protects the UTF-16LE bytes.
            key = new byte[clear.Length / 2];
            for (int i = 0; i < key.Length; i++)
            {
                if (clear[i * 2 + 1] != 0 || clear[i * 2] < 33 || clear[i * 2] > 126) return 6;
                key[i] = clear[2 * i];
            }
            using (Stream pipe = Console.OpenStandardOutput())
            {
                pipe.Write(key, 0, key.Length);
                pipe.WriteByte(10);
            }
            return 0;
        }
        catch { Console.Error.WriteLine("AgentRouter credential unavailable for this Windows user."); return 7; }
        finally
        {
            if (clear != null) Array.Clear(clear, 0, clear.Length);
            if (key != null) Array.Clear(key, 0, key.Length);
        }
    }
}
