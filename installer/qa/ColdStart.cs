using System;
using System.Collections;
using System.IO;
using System.Security.Cryptography;

// Run the unmodified shipping assembly in a test process with a clean desktop Orca profile.
internal static class ColdStart
{
    [STAThread]
    static int Main()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        var file = Path.Combine(dir, "Другой ПК", "Orca-Codex-Providers-Setup.exe");
        var profile = Path.Combine(dir, "Новый профиль");
        var report = Path.Combine(dir, "ColdStart.result");
        try
        {
            if (!Directory.Exists(profile) || !File.Exists(file) || Directory.GetFileSystemEntries(Path.GetDirectoryName(file)).Length != 1) return 8;
            using (var sha = SHA256.Create())
                if (!BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Equals(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(Path.Combine(dir, "..", "bin", Path.GetFileName(file))))))) return 7;
            foreach (DictionaryEntry value in Environment.GetEnvironmentVariables())
                if (((string)value.Key).StartsWith("ORCA_",StringComparison.OrdinalIgnoreCase)) Environment.SetEnvironmentVariable((string)value.Key,null);
            Environment.SetEnvironmentVariable("ORCA_USER_DATA_PATH", profile);
            Environment.CurrentDirectory = Path.GetDirectoryName(file);
            File.WriteAllText(report,"running");
            int code = AppDomain.CurrentDomain.ExecuteAssembly(file);
            File.WriteAllText(report,"exit=" + code);
            return code;
        }
        catch (Exception e) { File.WriteAllText(report,e.GetType().Name); return 9; }
    }
}
