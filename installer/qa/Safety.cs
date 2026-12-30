using System;
using System.Collections.Generic;
using System.IO;
using ProvidersSetup;
using Map = System.Collections.Generic.Dictionary<string,object>;

// Offline decision tests. No Orca process, install or real approval is used.
internal static class Safety
{
    private const string OldHash = "6598a8b9b91507db08b4298966ff7b96e54afa9e8a90f26773f6fda4846519e2";
    private static int checks;
    private static void Check(bool ok) { if (!ok) throw new Exception("Check " + (checks+1)); checks++; }
    private static void Refuse(Action action)
    {
        try { action(); }
        catch (SetupFailure) { Check(true); return; }
        Check(false);
    }
    private static Map Installed(string version=Package.Release, string hash=Package.Identity)
    {
        return new Map {
            { "version",version }, { "pluginKey",Package.Key }, { "status","running" }, { "isDev",false },
            { "execution","trusted-worker" }, { "capabilities",new object[0] },
            { "source",new Map {{"kind","local-path"},{"reference",Environment.CurrentDirectory},{"contentHash",hash}} }
        };
    }
    private static void CheckUpgrade(string root, string version, params string[] hashes)
    {
        foreach (var hash in hashes) {
            var prior=Installed(version,hash);
            Check(Package.Decide(prior)=="install");
            Directory.CreateDirectory(Path.Combine(root,"plugins",Package.Key,hash));
            var update=new[] {"--update",Package.Release,version,hash};
            Package.VerifyUpdate(update,root,prior); Check(true);
            Refuse(()=>Package.VerifyUpdate(update,root,Installed("2.0.1",hash)));
            Refuse(()=>Package.VerifyUpdate(update,root,Installed(version,OldHash)));
            Refuse(()=>Package.Decide(Installed("2.0.1",hash)));
        }
        Refuse(()=>Package.Decide(Installed(version,new String('a',64))));
        Refuse(()=>Package.Decide(Installed(version,OldHash)));
    }
    private static void Run(string root)
    {
        Check(Package.Decide(null)=="install");
        Check(Package.Decide(Installed())=="running");
        Check(Package.Decide(Installed(Package.Release,Package.FullIdentity))=="running");
        var old=Installed("2.0.1",OldHash);
        Check(Package.Decide(old)=="install");
        CheckUpgrade(root,"2.1.0","62802c666c98456e90cfab06e7c30663de7dc0acd646784b94fe23b4b9c12eb7",
                                  "5dfa93385ad115f427eaf3d55d547fc9312963b38135243e1b64cd76fcda8c98");
        CheckUpgrade(root,"2.2.0","13966eb611aa4869a5153d01f6ea9b9439898c0ff8f1f1be21adc1686cb7909c",
                                  "2d468e32279db912dbe6b2f2050d0204d1ad857b62a5ed367d07badbc648c33e");
        CheckUpgrade(root,"2.2.1","bf81de0fa53b4024107d885ae8a1bab8020c0cd0fbfc5ccd30609f9f54d5826f",
                                  "d242138f39331387b161d8228966ce02920794dc0756bcd37c004fc89aedc71a");
        var changed=Installed(); changed["status"]="disabled";
        Check(Package.Decide(changed)=="enable");
        Refuse(()=>Package.Decide(Installed("2.0.1",Package.Identity)));
        Refuse(()=>Package.Decide(Installed("2.0.1",new String('c',64))));
        Refuse(()=>Package.Decide(Installed("9.0.0",OldHash)));
        Refuse(()=>Package.Decide(Installed(Package.Release,OldHash)));
        Refuse(()=>Package.Decide(Installed("1.2.3-beta",OldHash)));
        changed["isDev"]=true; Refuse(()=>Package.Decide(changed));
        changed=Installed(); changed["capabilities"]=new object[]{"other"}; Refuse(()=>Package.Decide(changed));
        changed=Installed(); changed["execution"]="other"; Refuse(()=>Package.Decide(changed));
        changed=Installed(); ((Map)changed["source"])["kind"]="git"; Refuse(()=>Package.Decide(changed));
        changed=Installed(); ((Map)changed["source"])["reference"]=""; Refuse(()=>Package.Decide(changed));
        Check(!Package.Unchanged(Installed(),changed) && !Package.Unchanged(Installed(),null));
        Check(Package.Unchanged(Installed(),Installed()) && Package.Unchanged(null,null));
        var args=new[] {"--update",Package.Release,"2.0.1",OldHash};
        Refuse(()=>Package.VerifyUpdate(args,root,old));
        Directory.CreateDirectory(Path.Combine(root,"plugins",Package.Key,OldHash));
        Package.VerifyUpdate(args,root,old); Check(true);
        Refuse(()=>Package.VerifyUpdate(args,root,null));
        Refuse(()=>Package.VerifyUpdate(args,root,Installed()));
        Refuse(()=>Package.VerifyUpdate(args,"",old));
        old["status"]="disabled"; Refuse(()=>Package.VerifyUpdate(args,root,old));
        var plan=new Map { {"action","install"}, {"pluginKey",Package.Key}, {"version",Package.Release},
            {"isDev",false}, {"grants",Installed()}, {"approvalFingerprint","ap1-"+new String('f',32)},
            {"source",new Map {{"kind","local-path"},{"path",root}}}, {"contentIdentity",Package.Identity} };
        var reply=new Map {{"error",new Map {{"code","approval_required"},{"data",plan}}}};
        Check(Package.Consent(reply,"install",Package.Identity,root)==(string)plan["approvalFingerprint"]);
        Refuse(()=>Package.Consent(reply,"install",Package.Identity,root+"x"));
        Refuse(()=>Package.Consent(reply,"enable",Package.Identity,root));
        Refuse(()=>Package.Consent(reply,"install",OldHash,root));
        plan["approvalFingerprint"]="invalid"; Refuse(()=>Package.Consent(reply,"install",Package.Identity,root));
    }
    public static int Main(string[] args)
    {
        try { Run(args[0]); Console.WriteLine("Installer safety checks passed: " + checks); return 0; }
        catch { Console.Error.WriteLine("Installer decision failed after {0} checks.",checks); return 1; }
    }
}
