using System;
using System.IO;
using ProvidersSetup;

internal static class Check
{
    static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            var orca = OrcaHost.Find();
            if (orca == null) throw new Exception("Orca not found");
            Console.WriteLine("Found desktop client {0}, Codex present {1}", orca.VersionText, OrcaHost.HasCodex());
            string profile = Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH");
            var state = orca.Run("status");
            if (args.Length != 2 || !String.Equals(profile,args[0],StringComparison.OrdinalIgnoreCase) ||
                !profile.StartsWith(Path.GetTempPath() + "OrcaSetupTest-",StringComparison.OrdinalIgnoreCase) ||
                OrcaHost.Read(state,"_meta.runtimeId") != args[1] || args[1].Length < 6 ||
                !OrcaHost.Is(state,"result.runtime.reachable",true)) throw new Exception("Wrong test profile");
            Console.WriteLine(new Package(orca, Console.WriteLine).Install());
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex.ToString()); return 1; }
    }
}
