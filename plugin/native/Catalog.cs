using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal sealed class CatalogRequest
{
    public string id { get; set; }
    public string endpoint { get; set; }
    public string key { get; set; }
    public bool own { get; set; }
}

// The background mode of ProviderMenu never opens a window. It only performs
// GET /models. There is no raw-token or arbitrary HTTP operation in its IPC.
internal static partial class Catalog
{
    private const int Limit = 2*1024*1024;
    private static string Local
    {
        get {
            var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (String.IsNullOrEmpty(local) || !Path.IsPathRooted(local) || local.StartsWith(@"\\",StringComparison.Ordinal))
                throw new InvalidOperationException();
            return local;
        }
    }

    private static string Root { get { return Path.Combine(Local,"Codex-AgentRouter"); } }

    private static string AccessPath(string key)
    {
        if (!Regex.IsMatch(key ?? "", @"\A[a-f0-9]{64}\z")) throw new ArgumentException();
        return Path.Combine(Root,"ModelKeys",key + ".dpapi");
    }

    internal static bool HasKey(string key) { return File.Exists(AccessPath(key)); }
    internal static void RemoveKey(string key) { File.Delete(AccessPath(key)); }

    internal static void SaveKey(string key, SecureString password)
    {
        string path = AccessPath(key);
        if (password.Length == 0) throw new ArgumentException();
        byte[] data = Convert.FromBase64String(Protect.Seal(password,Encoding.ASCII.GetBytes(key)));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        try
        {
            using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) stream.Write(data,0,data.Length);
            if (File.Exists(path)) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        finally { Array.Clear(data,0,data.Length); if (File.Exists(tmp)) File.Delete(tmp); }
    }

    // Only a missing file permits fallback. A damaged or inaccessible override
    // must never silently cause a request with the chat credential instead.
    private static bool KeyFile(string path, int maxLength)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) throw new InvalidOperationException();
        long length = new FileInfo(path).Length;
        if (length < 64 || length > maxLength) throw new InvalidOperationException();
        return true;
    }

    private static string Access(CatalogRequest entry, IPlatform platform, out bool separate)
    {
        string path = AccessPath(entry.key);
        byte[] entropy = Encoding.ASCII.GetBytes(entry.key);
        separate = KeyFile(path,24576);
        if (!separate)
        {
            // Query validated the pinned HTTPS endpoint before any lookup.
            if (!entry.own) return null;
            if (entry.id == "xingchi") return WindowsKey(platform.Xingchi());
            if (entry.id == "agentrouter") return WindowsKey(AgentRouter());
            if (!Regex.IsMatch(entry.id,@"\Aorca_[0-9a-f]{32}\z")) return null;
            var prefix = Path.Combine(Root,"Providers",entry.id);
            var binding = new FileInfo(prefix + ".models");
            if (!binding.Exists || binding.Length != 64 || (binding.Attributes & FileAttributes.ReparsePoint) != 0 ||
                File.ReadAllText(binding.FullName,Encoding.ASCII) != entry.key) return null;
            path = prefix + ".dpapi";
            if (!KeyFile(path,24576)) throw new InvalidOperationException();
            entropy = null;
        }
        byte[] token = ProtectedData.Unprotect(File.ReadAllBytes(path),entropy,DataProtectionScope.CurrentUser);
        try
        {
            if (token.Length < 1 || token.Length > 8192) throw new InvalidOperationException();
            foreach (byte value in token) if (value < 33 || value > 126) throw new InvalidOperationException();
            return Encoding.ASCII.GetString(token);
        }
        finally { Array.Clear(token,0,token.Length); }
    }

    internal static Uri Endpoint(CatalogRequest entry)
    {
        if (entry == null || String.IsNullOrWhiteSpace(entry.id) || entry.id.Length > 1024 ||
            String.IsNullOrEmpty(entry.endpoint) || entry.endpoint.Length > 1024 || Regex.IsMatch(entry.endpoint,@"[\s?#@\\]") ||
            entry.key != Releases.Hash(Encoding.UTF8.GetBytes(entry.id + "\n" + entry.endpoint))) return null;
        if ((entry.id == "xingchi" && entry.endpoint != "https://api.xingchiapi.com/v1") ||
            (entry.id == "agentrouter" && entry.endpoint != "https://agentrouter.org/v1")) return null;
        Uri url;
        if (!Uri.TryCreate(entry.endpoint.TrimEnd('/') + "/models",UriKind.Absolute,out url) ||
            String.IsNullOrEmpty(url.Host) || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0) return null;
        if (url.Scheme != "https" && !(url.Scheme == "http" && (url.Host == "127.0.0.1" || url.Host == "[::1]" || url.Host == "localhost"))) return null;
        return url;
    }

    private static object Field(Map data, string key)
    {
        object value;
        return data != null && data.TryGetValue(key,out value) ? value : null;
    }

    private static string Text(Map data, params string[] fields)
    {
        foreach (string key in fields)
        {
            string value = Field(data,key) as string;
            if (!String.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return null;
    }

    private static bool Safe(string value, string credential)
    {
        return !String.IsNullOrEmpty(value) && value.Length <= 180 && !value.Contains("://") &&
            (String.IsNullOrEmpty(credential) || value.IndexOf(credential,StringComparison.OrdinalIgnoreCase) < 0) &&
            Regex.IsMatch(value,@"\A[\p{L}\p{N}._\-+@:/()\[\]★→ ~#]+\z") &&
            !Regex.IsMatch(value,@"(?:\b(?:sk-|bearer\s|sess-|gh[pousr]_|github_pat_)|[A-Za-z0-9]{48,})",RegexOptions.IgnoreCase);
    }

    internal static string[] Parse(string json, string credential)
    {
        var doc = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 32 }.DeserializeObject(json);
        var payload = doc as Map;
        var items = (Field(payload,"data") ?? Field(payload,"models") ?? doc) as object[];
        if (items == null || items.Length > 4096 || Field(payload,"error") != null || Object.Equals(Field(payload,"has_more"),true) ||
            Object.Equals(Field(payload,"hasMore"),true) || Text(payload,"next","next_cursor","nextCursor") != null) throw new FormatException();
        var names = new List<string>();
        string preferred = Text(payload,"default_model","defaultModel");
        foreach (object item in items)
        {
            var data = item as Map;
            string id = (item as string) ?? Text(data,"id","slug","model","name");
            if (!Safe(id,credential)) throw new FormatException();
            string target = Text(data,"resolved_model","actual_model","routed_model","model");
            string label = Text(data,"display_name","displayName","name");
            string value = id.Trim();
            if (target != null && target != id && Safe(target,credential)) value += " → " + target;
            else if (label != null && label != id && Safe(label,credential)) value += " (" + label + ")";
            if (preferred == id || Object.Equals(Field(data,"is_default"),true) || Object.Equals(Field(data,"isDefault"),true)) value += " ★";
            if (!Safe(value,credential)) throw new FormatException();
            names.Add(value);
        }
        return names.ToArray();
    }

    private static object Failure(string code) { return new { error=code }; }
    internal static async Task<object> Query(CatalogRequest entry, IPlatform platform)
    {
        Uri url = Endpoint(entry);
        if (url == null) return Failure("blocked");
        string credential;
        bool separate;
        try { credential = Access(entry,platform,out separate); }
        catch { return Failure("protection"); }
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (var http = new HttpClient(platform.CreateHandler()))
        {
            http.Timeout = TimeSpan.FromSeconds(10);
            http.MaxResponseContentBufferSize = Limit;
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache=true };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Orca-Codex-Providers/" + Releases.Current);
            if (credential != null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",credential);
            using (var response = await http.GetAsync(url).ConfigureAwait(false))
            {
                int status = (int)response.StatusCode;
                if (status >= 300 && status < 400) return Failure("redirect");
                if (status == 401) return Failure(credential == null ? "auth" : separate ? "separateAuth" : "providerAuth");
                if (status == 403) return Failure("forbidden");
                if (status == 404 || status == 405) return Failure("unsupported");
                if (status == 429) return Failure("rate");
                if (status != 200) return Failure("network");
                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                try { return new { names=Parse(json,credential) }; }
                catch { return Failure("format"); }
            }
        }
    }

    internal static int Run()
    {
        var json = new JavaScriptSerializer { MaxJsonLength = Limit };
        object result;
        try
        {
            using (var input = new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)))
                result = Query(json.Deserialize<CatalogRequest>(input.ReadLine()),new WindowsPlatform()).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { result = Failure("timeout"); }
        catch { result = Failure("network"); }
        try
        {
            using (var output = new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)))
                output.Write(json.Serialize(result));
            return 0;
        }
        catch { return 1; }
    }
}
