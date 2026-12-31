using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProvidersSetup
{
    internal sealed class Package
    {
        internal const string Key = "local.codex-providers";
        internal const string Release = "2.5.0";
        internal const string Identity = "24ee9afa40f78cc89bad176263051d32c138d5ff31c932de74b6f80fbb8949ae";
        // The original developer installation has identical runtime files plus its source and tests.
        internal const string FullIdentity = "42052cbbb9160fc8886bb4772e29fb8034301c313a062ec25439116758c7732e";
        // Version alone is insufficient: an older local build may contain the user's own edits.
        private static readonly Dictionary<string,string[]> Previous = new Dictionary<string,string[]> {
            { "1.0.0", new[] { "318ce52422e0273d78aa6ed3c56e36e4d6ea5e8dae9a6746320726b263994079" } },
            { "2.0.0", new[] { "3b9a8bc25bede8012b760145239d60203bfa6479c3231c64b9839efb2f281144" } },
            { "2.0.1", new[] { "6598a8b9b91507db08b4298966ff7b96e54afa9e8a90f26773f6fda4846519e2",
                               "ae4baac2de7cafad72596970245cccf8fc8d5af8831496d6de01795de90f900b" } },
            { "2.1.0", new[] { "62802c666c98456e90cfab06e7c30663de7dc0acd646784b94fe23b4b9c12eb7",
                               "5dfa93385ad115f427eaf3d55d547fc9312963b38135243e1b64cd76fcda8c98" } },
            { "2.2.0", new[] { "13966eb611aa4869a5153d01f6ea9b9439898c0ff8f1f1be21adc1686cb7909c",
                               "2d468e32279db912dbe6b2f2050d0204d1ad857b62a5ed367d07badbc648c33e" } },
            { "2.2.1", new[] { "bf81de0fa53b4024107d885ae8a1bab8020c0cd0fbfc5ccd30609f9f54d5826f",
                               "d242138f39331387b161d8228966ce02920794dc0756bcd37c004fc89aedc71a" } },
            { "2.3.0", new[] { "33f837741f3c7de090f1bba6d589c9fe35a80e683c30367046832e1e0d50f811",
                               "21603b1d209cec66df78ab27734a6f9d20fa91b97283f2aa45ad797c99bed942" } },
            { "2.4.0", new[] { "21a21122bb7fda832cb1de254ea50d377003ca6932ae017a6569a6e12088fde4",
                               "d0bb26115c6c2601fd6ac4937b3198091330794c83336bb130a29a42f6362124" } }
        };
        private static readonly string[] Files = {
            "orca-plugin.json", "main.mjs", "runtime.mjs", "providers.mjs", "chats.mjs", "threads.mjs",
            @"native\ProviderMenu.exe", @"native\ProviderAuth.exe"
        };
        private readonly OrcaHost host;
        private readonly Action<string> progress;
        private string runtime;
        internal Package(OrcaHost orca, Action<string> update) { host = orca; progress = update; }

        private static SetupFailure Mismatch()
        {
            return new SetupFailure("Состав плагина или запрошенные права не совпали с проверенным пакетом. Установка остановлена.");
        }

        private static bool IsNormalDirectory(string dir)
        {
            return Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0;
        }

        private static bool Matches(string folder)
        {
            string native = Path.Combine(folder, "native");
            int rootFiles = Files.Count(file => String.IsNullOrEmpty(Path.GetDirectoryName(file)));
            if (!IsNormalDirectory(folder) || !IsNormalDirectory(native) ||
                Directory.GetFileSystemEntries(folder).Length != rootFiles + 1 ||
                Directory.GetFileSystemEntries(native).Length != Files.Length - rootFiles) return false;
            foreach (var file in Files)
            {
                var info = new FileInfo(Path.Combine(folder,file));
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                using (var stream = Resource(file))
                {
                    if (info.Length != stream.Length) return false;
                    using (var buffer = new MemoryStream())
                    {
                        stream.CopyTo(buffer);
                        if (!buffer.ToArray().SequenceEqual(File.ReadAllBytes(info.FullName))) return false;
                    }
                }
            }
            return true;
        }

        private static Stream Resource(string name)
        {
            var s = typeof(Package).Assembly.GetManifestResourceStream("payload." + Path.GetFileName(name));
            if (s == null) throw Mismatch();
            return s;
        }

        internal static string Extract(string basePath)
        {
            // Orca records its local source folder. Keep one immutable source per release and content hash.
            var folder = Path.Combine(basePath,"CodexProviders-" + Release + "-" + Identity.Substring(0,12));
            if (Matches(folder)) return folder;
            if (Directory.Exists(folder) || File.Exists(folder)) folder += "-" + Guid.NewGuid().ToString("N").Substring(0,10);
            Directory.CreateDirectory(Path.Combine(folder,"native"));
            if (!IsNormalDirectory(folder) || !IsNormalDirectory(Path.Combine(folder,"native"))) throw Mismatch();
            foreach (var file in Files)
                using (var input = Resource(file))
                using (var output = new FileStream(Path.Combine(folder,file), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
            if (!Matches(folder)) throw Mismatch();
            return folder;
        }

        private static bool ExpectedGrants(object grants)
        {
            var caps = OrcaHost.Get(grants,"capabilities") as object[];
            return OrcaHost.Read(grants,"execution") == "trusted-worker" && caps != null && caps.Length == 0;
        }

        internal static void Inspect(object result)
        {
            OrcaHost.Check(result);
            var data = OrcaHost.Get(result,"result");
            if (!OrcaHost.Is(data,"valid",true) || OrcaHost.Read(data,"contentHash") != Identity ||
                OrcaHost.Read(data,"plugin.pluginKey") != Key || OrcaHost.Read(data,"plugin.version") != Release ||
                !Object.Equals(OrcaHost.Get(data,"fileCount"),Files.Length) || !ExpectedGrants(OrcaHost.Get(data,"plugin.grants")))
                throw Mismatch();
        }

        internal static string Consent(object plan, string action, string hash, string folder)
        {
            var info = OrcaHost.Get(plan,"error.data");
            var fingerprint = OrcaHost.Read(info,"approvalFingerprint");
            if (OrcaHost.Read(plan,"error.code") != "approval_required" || OrcaHost.Read(info,"action") != action ||
                OrcaHost.Read(info,"pluginKey") != Key || OrcaHost.Read(info,"version") != Release ||
                (hash != Identity && hash != FullIdentity) || OrcaHost.Read(info,"contentIdentity") != hash ||
                !OrcaHost.Is(info,"isDev",false) || !ExpectedGrants(OrcaHost.Get(info,"grants")) ||
                !Regex.IsMatch(fingerprint,@"\Aap1-[a-f0-9]{32}\z")) throw Mismatch();
            if (action == "install" && (hash != Identity || OrcaHost.Read(info,"source.kind") != "local-path" ||
                !String.Equals(OrcaHost.Read(info,"source.path"),folder,StringComparison.OrdinalIgnoreCase))) throw Mismatch();
            return fingerprint;
        }

        private void ApprovedCommand(string action, string hash, string folder, object previous)
        {
            CheckRuntime();
            if (!Unchanged(previous,Current())) throw Mismatch();
            string command = "plugin " + action + " " + (action == "enable" ? Key : OrcaHost.Quote(folder));
            var response = host.Run(command,60000);
            if (OrcaHost.Read(response,"error.code") == "approval_required")
            {
                string approval = Consent(response,action,hash,folder);
                CheckRuntime();
                if (!Unchanged(previous,Current())) throw Mismatch();
                response = host.Run(command + " --approve " + approval,60000);
            }
            OrcaHost.Check(response);
        }

        private void CheckRuntime()
        {
            var status = host.Run("status");
            OrcaHost.Check(status);
            if (!OrcaHost.Is(status,"result.runtime.reachable",true) || OrcaHost.Read(status,"_meta.runtimeId") != runtime)
                throw new SetupFailure("Профиль Orca или запущенный экземпляр изменился. Заново откройте обновления.");
        }

        private void Connect(bool updating)
        {
            progress("Проверяем подключение к Orca…");
            var status = host.Run("status");
            OrcaHost.Check(status);
            if (!OrcaHost.Is(status,"result.runtime.reachable",true))
            {
                if (updating) throw new SetupFailure("Исходный профиль Orca недоступен. Откройте его и повторите обновление.");
                if (OrcaHost.Is(status,"result.app.running",false) && !OrcaHost.Is(status,"result.app.restarting",true))
                {
                    progress("Запускаем Orca…");
                    OrcaHost.Check(host.Run("open",60000));
                }
                progress("Ждём готовности Orca…");
                var elapsed = Stopwatch.StartNew();
                do
                {
                    status = host.Run("status",10000);
                    if (OrcaHost.Is(status,"result.runtime.reachable",true)) break;
                    Thread.Sleep(650);
                } while (elapsed.Elapsed.TotalSeconds < 45);
                OrcaHost.Check(status);
                if (!OrcaHost.Is(status,"result.runtime.reachable",true))
                    throw new SetupFailure("Orca пока недоступна. Дождитесь запуска приложения и повторите установку.");
            }
            runtime = OrcaHost.Read(status,"_meta.runtimeId");
            if (runtime.Length < 6) throw Mismatch();
            Version v;
            if (Version.TryParse(OrcaHost.Read(status,"result.runtime.appVersion").Split('-')[0],out v) && v < new Version(1,4,300))
                throw new SetupFailure("Для плагина нужна Orca 1.4.300 или новее. Обновите приложение и повторите установку.");
        }

        private object Current()
        {
            var response = host.Run("plugin list");
            OrcaHost.Check(response);
            var items = OrcaHost.Get(response,"result.plugins") as object[];
            if (items == null) throw new SetupFailure("Orca не вернула список плагинов. Обновите приложение и повторите установку.");
            return items.FirstOrDefault(item => OrcaHost.Read(item,"pluginKey") == Key);
        }

        internal static bool Unchanged(object before, object after)
        {
            if (before == null || after == null) return before == after;
            return new[] {"pluginKey","version","source.contentHash","source.reference","source.kind","status"}
                .All(field => OrcaHost.Read(before,field) == OrcaHost.Read(after,field)) &&
                OrcaHost.Is(after,"isDev",false) && ExpectedGrants(after);
        }

        internal static void VerifyUpdate(string[] args, string profile, object current)
        {
            if (args.Length != 4 || args[0] != "--update" || args[1] != Release ||
                !Regex.IsMatch(args[3],@"\A[a-f0-9]{64}\z") || String.IsNullOrWhiteSpace(profile) ||
                !Path.IsPathRooted(profile) || !Directory.Exists(Path.Combine(profile,"plugins",Key,args[3])) ||
                current == null || OrcaHost.Read(current,"version") != args[2] ||
                OrcaHost.Read(current,"source.contentHash") != args[3] || OrcaHost.Read(current,"status") != "running" ||
                Decide(current) != "install") throw Mismatch();
        }

        internal static string Decide(object current)
        {
            if (current == null) return "install";
            if (OrcaHost.Read(current,"pluginKey") != Key || !OrcaHost.Is(current,"isDev",false) ||
                OrcaHost.Read(current,"source.kind") != "local-path" || !Path.IsPathRooted(OrcaHost.Read(current,"source.reference")))
                throw new SetupFailure("В Orca уже есть плагин с этим именем из другого источника. Его файлы оставлены без изменений.");
            string version = OrcaHost.Read(current,"version");
            var hash = OrcaHost.Read(current,"source.contentHash");
            if (!ExpectedGrants(current)) throw Mismatch();
            if (version != Release)
            {
                string[] known;
                if (Previous.TryGetValue(version,out known) && known.Contains(hash) && new Version(version) < new Version(Release)) return "install";
                throw new SetupFailure("В Orca установлена более новая или нестандартная версия плагина. Она сохранена без изменений.");
            }
            if (hash != Identity && hash != FullIdentity)
                throw new SetupFailure("В Orca есть другая сборка этой версии. Чтобы сохранить ваши изменения, установщик не заменил её.");
            return OrcaHost.Read(current,"status") == "running" ? "running" : "enable";
        }

        internal string Install(params string[] args)
        {
            bool updating = args.Length != 0;
            Connect(updating);
            progress("Проверяем установленные плагины…");
            var current = Current();
            if (updating) VerifyUpdate(args, Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH"),current);
            string action = Decide(current);
            if (action == "running") { CheckRuntime(); return "Плагин уже работает"; }
            string hash = Identity;
            string folder = OrcaHost.Read(current,"source.reference");
            if (action == "enable")
            {
                progress("Включаем плагин в Orca…");
                hash = OrcaHost.Read(current,"source.contentHash");
                ApprovedCommand("enable",hash,null,current);
            }
            else
            {
                progress("Проверяем файлы плагина…");
                var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (String.IsNullOrWhiteSpace(local)) local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!Path.IsPathRooted(local) || local.StartsWith(@"\\",StringComparison.Ordinal)) throw Mismatch();
                folder = Extract(Path.Combine(local,"Codex-AgentRouter","Packages"));
                Inspect(host.Run("plugin inspect " + OrcaHost.Quote(folder)));
                progress(current == null ? "Устанавливаем плагин…" : "Обновляем плагин…");
                ApprovedCommand("install",hash,folder,current);
            }
            progress("Проверяем запуск плагина…");
            var elapsed = Stopwatch.StartNew();
            bool enabled = action == "enable";
            do
            {
                var installed = Current();
                if (OrcaHost.Read(installed,"version") == Release && OrcaHost.Read(installed,"source.contentHash") == hash &&
                    String.Equals(OrcaHost.Read(installed,"source.reference"),folder,StringComparison.OrdinalIgnoreCase))
                {
                    if (Decide(installed) == "running")
                    {
                        CheckRuntime();
                        return action == "enable" ? "Плагин включён" : current == null ? "Плагин установлен" : "Плагин обновлён";
                    }
                    if (!enabled && OrcaHost.Read(installed,"status") == "disabled")
                    {
                        enabled = true;
                        ApprovedCommand("enable",hash,null,installed);
                    }
                }
                Thread.Sleep(600);
            } while (elapsed.Elapsed.TotalSeconds < 22);
            throw new SetupFailure("Orca приняла пакет, но не подтвердила запуск. Проверьте «Codex · Провайдеры» в настройках плагинов Orca.");
        }
    }
}
