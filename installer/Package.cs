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
        internal const string Release = "2.0.1";
        internal const string Identity = "6598a8b9b91507db08b4298966ff7b96e54afa9e8a90f26773f6fda4846519e2";
        // The original developer installation has identical runtime files plus its source and tests.
        internal const string FullIdentity = "ae4baac2de7cafad72596970245cccf8fc8d5af8831496d6de01795de90f900b";
        private static readonly string[] Files = { "orca-plugin.json", "main.mjs", "runtime.mjs", "providers.mjs", @"native\ProviderMenu.exe", @"native\ProviderAuth.exe" };
        private readonly OrcaHost host;
        private readonly Action<string> progress;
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
            if (!IsNormalDirectory(folder) || !IsNormalDirectory(native) ||
                Directory.GetFileSystemEntries(folder).Length != 5 || Directory.GetFileSystemEntries(native).Length != 2) return false;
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

        private void ApprovedCommand(string action, string hash, string folder)
        {
            string command = "plugin " + action + " " + (action == "enable" ? Key : OrcaHost.Quote(folder));
            var response = host.Run(command,60000);
            if (OrcaHost.Read(response,"error.code") == "approval_required")
            {
                string approval = Consent(response,action,hash,folder);
                response = host.Run(command + " --approve " + approval,60000);
            }
            OrcaHost.Check(response);
        }

        private void Connect()
        {
            progress("Проверяем подключение к Orca…");
            var status = host.Run("status");
            OrcaHost.Check(status);
            if (!OrcaHost.Is(status,"result.runtime.reachable",true))
            {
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

        internal static string Decide(object current)
        {
            if (current == null) return "install";
            if (!OrcaHost.Is(current,"isDev",false) || OrcaHost.Read(current,"source.kind") != "local-path")
                throw new SetupFailure("В Orca уже есть плагин с этим именем из другого источника. Его файлы оставлены без изменений.");
            string version = OrcaHost.Read(current,"version");
            if (version != Release)
            {
                Version existing;
                if (Version.TryParse(version,out existing) && existing < new Version(Release)) return "install";
                throw new SetupFailure("В Orca установлена более новая или нестандартная версия плагина. Она сохранена без изменений.");
            }
            var hash = OrcaHost.Read(current,"source.contentHash");
            if (hash != Identity && hash != FullIdentity)
                throw new SetupFailure("В Orca есть другая сборка этой версии. Чтобы сохранить ваши изменения, установщик не заменил её.");
            if (!ExpectedGrants(current)) throw Mismatch();
            return OrcaHost.Read(current,"status") == "running" ? "running" : "enable";
        }

        internal string Install()
        {
            Connect();
            progress("Проверяем установленные плагины…");
            var current = Current();
            string action = Decide(current);
            if (action == "running") return "Плагин уже работает";
            string hash = Identity;
            if (action == "enable")
            {
                progress("Включаем плагин в Orca…");
                hash = OrcaHost.Read(current,"source.contentHash");
                ApprovedCommand("enable",hash,null);
            }
            else
            {
                progress("Проверяем файлы плагина…");
                var basePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Codex-AgentRouter","Packages");
                string folder = Extract(basePath);
                Inspect(host.Run("plugin inspect " + OrcaHost.Quote(folder)));
                progress(current == null ? "Устанавливаем плагин…" : "Обновляем плагин…");
                ApprovedCommand("install",hash,folder);
            }
            progress("Проверяем запуск плагина…");
            var elapsed = Stopwatch.StartNew();
            bool enabled = action == "enable";
            do
            {
                var installed = Current();
                if (OrcaHost.Read(installed,"version") == Release && OrcaHost.Read(installed,"source.contentHash") == hash)
                {
                    if (Decide(installed) == "running")
                        return action == "enable" ? "Плагин включён" : current == null ? "Плагин установлен" : "Плагин обновлён";
                    if (!enabled && OrcaHost.Read(installed,"status") == "disabled")
                    {
                        enabled = true;
                        ApprovedCommand("enable",hash,null);
                    }
                }
                Thread.Sleep(600);
            } while (elapsed.Elapsed.TotalSeconds < 22);
            throw new SetupFailure("Orca приняла пакет, но не подтвердила запуск. Проверьте «Codex · Провайдеры» в настройках плагинов Orca.");
        }
    }
}
