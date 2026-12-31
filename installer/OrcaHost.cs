using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ProvidersSetup
{
    internal sealed class SetupFailure : Exception
    {
        internal SetupFailure(string message) : base(message) { }
    }

    internal sealed class OrcaHost
    {
        internal readonly string DesktopExe;
        internal readonly string Client;
        internal readonly string VersionText;

        private OrcaHost(string app, string cli, string version)
        {
            DesktopExe = app;
            Client = cli;
            VersionText = version;
        }

        private static bool IsOrca(FileVersionInfo info)
        {
            return String.Equals(info.ProductName, "Orca", StringComparison.OrdinalIgnoreCase) &&
                String.Equals((info.CompanyName ?? "").Replace(" ", ""), "stablyai", StringComparison.OrdinalIgnoreCase);
        }

        internal static OrcaHost FromPath(string candidate)
        {
            if (String.IsNullOrWhiteSpace(candidate)) return null;
            try
            {
                string path = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
                if (!Path.IsPathRooted(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                path = Path.GetFullPath(path);
                string root = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(path) : path;
                if (root.EndsWith(@"\resources\bin", StringComparison.OrdinalIgnoreCase))
                    root = Path.GetDirectoryName(Path.GetDirectoryName(root));
                string app = Path.Combine(root, "Orca.exe"), cli = Path.Combine(root, "resources", "bin", "orca.exe");
                if (!File.Exists(app) || !File.Exists(cli) || !File.Exists(Path.Combine(root,"resources","app.asar"))) return null;
                var info = FileVersionInfo.GetVersionInfo(cli);
                if (!IsOrca(info) || !IsOrca(FileVersionInfo.GetVersionInfo(app))) return null;
                return new OrcaHost(app, cli, info.ProductVersion ?? "");
            }
            catch (Exception) { return null; } // Invalid or inaccessible candidate. Other locations may still work.
        }

        private static void FromRegistry(List<string> paths, RegistryHive hive, RegistryView view)
        {
            try
            {
                using (var registry = RegistryKey.OpenBaseKey(hive, view))
                using (var app = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\Orca.exe"))
                using (var all = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                {
                    if (app != null) paths.Add(app.GetValue(null) as string);
                    if (all == null) return;
                    foreach (string name in all.GetSubKeyNames())
                    {
                        try
                        {
                            using (var item = all.OpenSubKey(name))
                            {
                                if (item == null || !String.Equals(item.GetValue("DisplayName") as string, "Orca", StringComparison.OrdinalIgnoreCase)) continue;
                                paths.Add(item.GetValue("InstallLocation") as string);
                                var icon = item.GetValue("DisplayIcon") as string;
                                if (icon != null) paths.Add(Regex.Replace(icon, @",\s*-?\d+\s*$", ""));
                            }
                        }
                        catch (UnauthorizedAccessException) { }
                        catch (System.Security.SecurityException) { }
                    }
                }
            }
            catch (Exception) { } // Partial registry access is common on managed machines.
        }

        internal static OrcaHost Find()
        {
            var paths = new List<string>();
            foreach (var process in Process.GetProcessesByName("Orca"))
            {
                using (process)
                {
                    try { if (process.MainWindowHandle != IntPtr.Zero) paths.Add(process.MainModule.FileName); }
                    catch (Exception) { }
                }
            }
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Orca"));
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Orca"));
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Orca"));
            paths.Add(Environment.GetEnvironmentVariable("ORCA_CLI_COMMAND"));
            var found = paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(FromPath).FirstOrDefault(x => x != null);
            if (found != null) return found;
            paths.Clear();
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) FromRegistry(paths,hive,view);
            return paths.Distinct(StringComparer.OrdinalIgnoreCase).Select(FromPath).FirstOrDefault(x => x != null);
        }

        internal static bool HasCodex()
        {
            // Match the executable locations supported by the embedded runtime.mjs.
            // Windows known folders can point outside the profile inherited by the worker.
            var profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (String.IsNullOrWhiteSpace(profile)) profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (String.IsNullOrWhiteSpace(local)) local = Path.Combine(profile, "AppData", "Local");
            var winget = Path.Combine(local, "Microsoft", "WinGet");
            var dir = Path.Combine(winget, "Packages", "OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe");
            return File.Exists(Path.Combine(dir, "codex-x86_64-pc-windows-msvc.exe")) ||
                   File.Exists(Path.Combine(dir, "codex-aarch64-pc-windows-msvc.exe")) ||
                   File.Exists(Path.Combine(winget, "Links", "codex.exe")) ||
                   File.Exists(Path.Combine(profile, ".local", "bin", "codex.exe"));
        }

        internal static object Get(object item, string path)
        {
            foreach (string key in path.Split('.'))
            {
                var map = item as IDictionary<string, object>;
                if (map == null || !map.TryGetValue(key, out item)) return null;
            }
            return item;
        }

        internal static string Read(object item, string path) { return Get(item,path) as string ?? ""; }
        internal static bool Is(object item, string path, bool value) { return Object.Equals(Get(item,path), value); }

        internal static string Quote(string value)
        {
            if (String.IsNullOrEmpty(value) || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || value.EndsWith(@"\",StringComparison.Ordinal))
                throw new SetupFailure("Не удалось определить путь к пакету плагина.");
            return "\"" + value + "\"";
        }

        internal object Run(string command, int timeout = 25000)
        {
            // 'plugin inspect' is an offline command and rejects --environment.
            var args = command + (command.StartsWith("plugin inspect ", StringComparison.Ordinal) ? "" : " --environment local") + " --json";
            var start = new ProcessStartInfo(Client, args) {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(DesktopExe),
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string key in new List<string>(start.EnvironmentVariables.Keys.Cast<string>()))
                if (key.StartsWith("ORCA_",StringComparison.OrdinalIgnoreCase) && !key.Equals("ORCA_USER_DATA_PATH",StringComparison.OrdinalIgnoreCase))
                    start.EnvironmentVariables.Remove(key);
            start.EnvironmentVariables["ORCA_ENVIRONMENT"] = "local";
            start.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
            using (var process = Process.Start(start))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(timeout))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    throw new SetupFailure("Orca не отвечает. Дождитесь запуска приложения и повторите попытку.");
                }
                if (!Task.WaitAll(new Task[] {output, errors}, 3000))
                    throw new SetupFailure("Orca не завершила передачу данных. Повторите попытку.");
                var json = new JavaScriptSerializer { MaxJsonLength = 16777216 };
                foreach (string line in new[] {output.Result, errors.Result})
                {
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    object result;
                    try { result = json.DeserializeObject(line.Trim().TrimStart('\uFEFF')); }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if ((process.ExitCode == 0 && Is(result,"ok",true)) || Is(result,"ok",false)) return result;
                }
                throw new SetupFailure("Не удалось прочитать ответ Orca. Проверьте, что у вас актуальная версия приложения для Windows.");
            }
        }

        internal static void Check(object response)
        {
            if (Is(response, "ok", true)) return;
            string code = Read(response, "error.code");
            switch (code)
            {
                case "plugin_system_disabled": throw new SetupFailure("В настройках Orca включите плагины и повторите установку.");
                case "runtime_unavailable": case "plugin_service_unavailable": case "not_running":
                    throw new SetupFailure("Откройте настольную Orca, дождитесь появления главного окна и повторите установку.");
                case "approval_stale": case "approval_required":
                    throw new SetupFailure("Orca не подтвердила права на запуск этого пакета. Повторите установку.");
                case "plugin_invalid": case "invalid_argument": case "unknown_command":
                    throw new SetupFailure("Установленная версия Orca не приняла плагин. Обновите Orca и повторите установку.");
            }
            throw new SetupFailure("Orca не завершила операцию. " + (Regex.IsMatch(code, "^[a-z0-9_]{2,50}$") ? "Код ошибки " + code + ". " : "") + "Проверьте раздел плагинов в настройках Orca.");
        }
    }
}
