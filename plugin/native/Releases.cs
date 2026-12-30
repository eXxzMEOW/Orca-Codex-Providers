using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// JSON from GitHub is data only. Never take a command, a file name, a URL for
// another repository or a command-line argument from a release description.
internal sealed class ReleaseAsset
{
    public string name { get; set; }
    public string state { get; set; }
    public string digest { get; set; }
    public string browser_download_url { get; set; }
    public long size { get; set; }
}

internal sealed class ReleaseInfo
{
    public string tag_name { get; set; }
    public string html_url { get; set; }
    public bool draft { get; set; }
    public bool prerelease { get; set; }
    public ReleaseAsset[] assets { get; set; }
    internal Version Number;
    internal ReleaseAsset Setup, Sums;
    internal bool Available { get { return !prerelease && Number != null && Setup != null && Sums != null; } }
    internal bool CanInstall { get { return Available && Number > Releases.Current; } }
    internal string Label
    {
        get {
            if (prerelease) return "Предварительная";
            if (Number == null) return "Другая версия";
            if (Number == Releases.Current) return "Установлена";
            if (Number < Releases.Current) return "Более ранняя";
            return Available ? "Доступна" : "Нет комплекта";
        }
    }
}

internal sealed class ReleaseFailure : Exception
{
    internal ReleaseFailure(string text) : base(text) { }
}

internal static class Releases
{
    internal const string Repository = "https://github.com/eXxzMEOW/Orca-Codex-Providers";
    private const string Api = "https://api.github.com/repositories/1518121922/releases?per_page=100&page=";
    internal const string FileName = "Orca-Codex-Providers-Setup.exe";
    internal static readonly Version Current = ReadVersion();
    private const int MaxSetup = 16 * 1024 * 1024, MaxPage = 4194304;
    internal delegate Task<byte[]> Request(string url, int limit, CancellationToken cancel);

    private static Version ReadVersion()
    {
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("plugin.json")))
            return new Version(new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(reader.ReadToEnd())["version"].ToString());
    }

    private static ReleaseFailure Invalid()
    {
        return new ReleaseFailure("Не совпали источник, версия или контрольная сумма выпуска. Запуск отменён.");
    }

    internal static bool AllowedRedirect(Uri uri)
    {
        return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" ||
             uri.Host == "github-releases.githubusercontent.com");
    }

    private static async Task<byte[]> Get(string url, int limit, CancellationToken cancel)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }))
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Orca-Codex-Providers/" + Current);
            http.MaxResponseContentBufferSize = limit;
            http.Timeout = TimeSpan.FromSeconds(25);
            bool asset = url.StartsWith(Repository + "/releases/download/", StringComparison.Ordinal);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                using (var response = await http.GetAsync(url, cancel).ConfigureAwait(false))
                {
                    int code = (int)response.StatusCode;
                    if (asset && (code == 301 || code == 302 || code == 303 || code == 307 || code == 308))
                    {
                        if (!AllowedRedirect(response.Headers.Location)) throw Invalid();
                        url = response.Headers.Location.AbsoluteUri;
                        continue;
                    }
                    if (code == 403 || code == 429) throw new ReleaseFailure("GitHub ограничил запросы. Повторите позже.");
                    if (code != 200) throw new ReleaseFailure("GitHub не вернул выпуск. Обновите список и повторите.");
                    return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }
        throw Invalid();
    }

    private static ReleaseAsset Asset(ReleaseInfo item, string name, int max)
    {
        if (item.assets == null) return null;
        var files = item.assets.Where(a => a != null && a.name == name).ToArray();
        if (files.Length != 1) return null;
        var asset = files[0];
        if (asset.state != "uploaded" || asset.size <= 0 || asset.size > max ||
            !Regex.IsMatch(asset.digest ?? "", @"\Asha256:[a-f0-9]{64}\z") ||
            asset.browser_download_url != Repository + "/releases/download/" + item.tag_name + "/" + name) return null;
        return asset;
    }

    internal static async Task<ReleaseInfo[]> List(CancellationToken cancel, Request request = null)
    {
        if (request == null) request = Get;
        var result = new Dictionary<string, ReleaseInfo>(StringComparer.Ordinal);
        var json = new JavaScriptSerializer { MaxJsonLength = MaxPage };
        for (int page = 1; page <= 50; page++)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] bytes = await request(Api + page, MaxPage, cancel).ConfigureAwait(false);
            var items = json.Deserialize<ReleaseInfo[]>(Encoding.UTF8.GetString(bytes));
            if (items == null || items.Length > 100) throw Invalid();
            foreach (var item in items)
            {
                if (item == null || item.draft || !Regex.IsMatch(item.tag_name ?? "", @"\A[a-zA-Z0-9_.+-]{1,64}\z") ||
                    item.html_url != Repository + "/releases/tag/" + item.tag_name || result.ContainsKey(item.tag_name)) continue;
                Version number;
                if (Regex.IsMatch(item.tag_name, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") &&
                    Version.TryParse(item.tag_name.Substring(1), out number) && "v" + number == item.tag_name)
                    item.Number = number;
                item.Setup = Asset(item,FileName,MaxSetup);
                item.Sums = Asset(item,"SHA256SUMS",4096);
                result.Add(item.tag_name,item);
            }
            if (items.Length < 100) return result.Values.OrderByDescending(r => r.Number).ToArray();
        }
        throw new ReleaseFailure("Слишком много страниц выпусков. Откройте GitHub.");
    }

    internal static string Hash(byte[] data)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    // A second response from the API must still identify the same two assets
    // before the previously selected version can be downloaded.
    internal static async Task<byte[]> Fetch(ReleaseInfo selected, CancellationToken cancel, Request request = null)
    {
        if (selected == null || !selected.CanInstall) throw Invalid();
        if (request == null) request = Get;
        var current = (await List(cancel, request).ConfigureAwait(false)).FirstOrDefault(item => item.tag_name == selected.tag_name);
        if (current == null || !current.CanInstall || current.Setup.digest != selected.Setup.digest ||
            current.Sums.digest != selected.Sums.digest) throw Invalid();
        return await VerifyAssets(current,cancel,request).ConfigureAwait(false);
    }

    internal static async Task<byte[]> VerifyAssets(ReleaseInfo release, CancellationToken cancel, Request request = null)
    {
        if (!release.Available) throw Invalid();
        if (request == null) request = Get;
        var sums = await request(release.Sums.browser_download_url,4096,cancel).ConfigureAwait(false);
        var expected = release.Setup.digest.Substring(7) + "  " + FileName;
        if (sums.Length != release.Sums.size || "sha256:" + Hash(sums) != release.Sums.digest ||
            !String.Equals(Encoding.ASCII.GetString(sums).TrimEnd('\r','\n'),expected,StringComparison.OrdinalIgnoreCase)) throw Invalid();
        cancel.ThrowIfCancellationRequested();
        var bytes = await request(release.Setup.browser_download_url,MaxSetup,cancel).ConfigureAwait(false);
        if (bytes.Length != release.Setup.size || "sha256:" + Hash(bytes) != release.Setup.digest) throw Invalid();
        return bytes;
    }

    internal static string Profile(string native, out string hash)
    {
        var folder = Directory.GetParent(Path.GetFullPath(native).TrimEnd(Path.DirectorySeparatorChar));
        if (folder == null || !Regex.IsMatch(folder.Name,@"\A[a-f0-9]{64}\z") || folder.Parent == null ||
            folder.Parent.Name != "local.codex-providers" || folder.Parent.Parent == null ||
            folder.Parent.Parent.Name != "plugins" || folder.Parent.Parent.Parent == null)
            throw new ReleaseFailure("Запустите обновление из установленного плагина Orca.");
        hash = folder.Name;
        return folder.Parent.Parent.Parent.FullName;
    }

    internal static void Launch(ReleaseInfo release, byte[] data)
    {
        if (!release.CanInstall || "sha256:" + Hash(data) != release.Setup.digest) throw Invalid();
        string hash;
        string profile = Profile(AppDomain.CurrentDomain.BaseDirectory, out hash);
        string folder = Path.Combine(Path.GetTempPath(),"OrcaProvidersUpdate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder,FileName);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(data,0,data.Length);
        // Hold the verified file open against replacement until Windows has started it.
        using (var locked = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (locked.Length != data.Length || !File.ReadAllBytes(path).SequenceEqual(data) ||
                info.ProductName != "Codex Providers for Orca" || info.FileVersion != release.Number + ".0" ||
                info.OriginalFilename != FileName) throw Invalid();
            var start = new ProcessStartInfo(path,"--update " + release.Number + " " + Current + " " + hash) {
                UseShellExecute = false, WorkingDirectory = folder
            };
            start.EnvironmentVariables["ORCA_USER_DATA_PATH"] = profile;
            using (var child = Process.Start(start)) { if (child == null) throw Invalid(); }
        }
    }
}
