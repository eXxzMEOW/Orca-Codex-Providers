using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static partial class MenuTests
{
    // A fake transport checks the final HTTPS request in memory. Even a failed
    // assertion never prints a token, visits a provider or touches Credential Manager.
    private sealed class CatalogFixture : Catalog.IPlatform
    {
        internal readonly string first = Guid.NewGuid().ToString("N");
        internal readonly string second = Guid.NewGuid().ToString("N");
        internal readonly string separate = Guid.NewGuid().ToString("N");
        internal int reads, requests;
        internal byte[] data;
        internal bool missing, inaccessible, reflected;
        internal string expected, destination;
        internal HttpStatusCode status = HttpStatusCode.OK;

        public byte[] Xingchi()
        {
            reads++;
            if (inaccessible) throw new IOException(first);
            if (missing) return null;
            return data = data ?? Encoding.Unicode.GetBytes(first);
        }

        public HttpMessageHandler CreateHandler() { return new Handler(this); }

        private sealed class Handler : HttpMessageHandler
        {
            private readonly CatalogFixture fixture;
            internal Handler(CatalogFixture owner) { fixture = owner; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                fixture.requests++;
                var auth = request.Headers.Authorization;
                Check(request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == fixture.destination &&
                      request.Content == null, "Only the exact catalog URL and GET");
                Check(fixture.expected == null ? auth == null : auth != null && auth.Scheme == "Bearer" &&
                      auth.Parameter == fixture.expected, "Expected credential for this catalog only");
                var response = new HttpResponseMessage(fixture.status);
                if (fixture.status == HttpStatusCode.Redirect) response.Headers.Location = new Uri("https://example.invalid/other");
                string id = fixture.reflected ? fixture.expected.ToUpperInvariant() : "Astro";
                response.Content = new StringContent(new JavaScriptSerializer().Serialize(new {data=new[] {id}}));
                return Task.FromResult(response);
            }
        }

        internal void Probe(CatalogRequest request, string token, string error = null, bool send = true)
        {
            expected = token;
            destination = request.endpoint + "/models";
            int before = requests;
            object result = Catalog.Query(request,this).GetAwaiter().GetResult();
            string json = new JavaScriptSerializer().Serialize(result);
            Check(requests == before + (send ? 1 : 0), "No unexpected request or retry");
            Check(!json.Contains(first) && !json.Contains(second) && !json.Contains(separate), "No credentials in the native result");
            Check(json == (error == null ? "{\"names\":[\"Astro\"]}" : "{\"error\":\"" + error + "\"}"), "Only model names or a safe error");
            if (data != null) Check(data.All(b=>b == 0), "Clear Windows credential bytes even on failure");
            data = null;
        }
    }

    private static CatalogRequest Request(string id, string endpoint, bool own = true)
    {
        return new CatalogRequest { id=id, endpoint=endpoint, own=own,
            key=Releases.Hash(Encoding.UTF8.GetBytes(id + "\n" + endpoint)) };
    }

    private static void CatalogAccessTests(string temp)
    {
        var fixture = new CatalogFixture();
        const string x = "https://api.xingchiapi.com/v1", a = "https://agentrouter.org/v1";
        var first = Request("xingchi",x);
        var second = Request("agentrouter",a);
        string path = Path.Combine(temp,"Codex-AgentRouter.dpapi");
        fixture.Probe(second,null);
        byte[] clear = Encoding.Unicode.GetBytes(fixture.second);
        byte[] encrypted = ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser);
        Array.Clear(clear,0,clear.Length);
        string hex = BitConverter.ToString(encrypted).Replace("-","").ToLowerInvariant();
        File.WriteAllText(path,hex + "\r\n",Encoding.Unicode);
        byte[] original = File.ReadAllBytes(path);

        foreach (string url in new[] { a, x+"/path", x+"?q=1", "http://api.xingchiapi.com/v1", "https://api.xingchiapi.com.invalid/v1" })
            fixture.Probe(Request("xingchi",url),null,"blocked",false);
        fixture.Probe(Request("agentrouter",x),null,"blocked",false);
        var stale = Request("xingchi",x); stale.key = second.key;
        fixture.Probe(stale,null,"blocked",false);
        fixture.Probe(Request("xingchi",x,false),null);
        fixture.Probe(Request("agentrouter",a,false),null);
        fixture.Probe(Request("unrelated",x),null);
        fixture.Probe(Request("Xingchi",x),null);
        fixture.Probe(Request("unrelated",a),null);
        Check(fixture.reads==0, "No Windows lookup on an unrelated or invalid request");
        fixture.Probe(first,fixture.first);
        fixture.Probe(second,fixture.second);
        Check(fixture.reads==1 && File.ReadAllBytes(path).SequenceEqual(original), "Read-only, isolated legacy access");
        fixture.reflected = true;
        fixture.Probe(first,fixture.first,"format");
        fixture.Probe(second,fixture.second,"format");
        fixture.reflected = false;
        fixture.status = HttpStatusCode.Redirect;
        fixture.Probe(first,fixture.first,"redirect");
        fixture.status = HttpStatusCode.Unauthorized;
        fixture.Probe(second,fixture.second,"providerAuth");
        fixture.missing = true;
        fixture.Probe(first,null,"auth");
        fixture.missing = false;
        fixture.inaccessible = true;
        fixture.Probe(first,null,"protection",false);
        fixture.inaccessible = false;
        fixture.status = HttpStatusCode.OK;
        foreach (byte[] invalid in new[] { new byte[0], new byte[1], new byte[16386], new byte[]{65,1}, new byte[]{13,0} })
        {
            fixture.data = invalid;
            fixture.Probe(first,null,"protection",false);
        }

        using (var password = new SecureString())
        {
            foreach (char c in fixture.separate) password.AppendChar(c);
            Catalog.SaveKey(first.key,password);
            Catalog.SaveKey(second.key,password);
        }
        int before = fixture.reads;
        fixture.Probe(first,fixture.separate);
        fixture.Probe(second,fixture.separate);
        fixture.status = HttpStatusCode.Unauthorized;
        fixture.Probe(first,fixture.separate,"separateAuth");
        fixture.status = HttpStatusCode.OK;
        string file = Directory.GetFiles(temp,first.key+".dpapi",SearchOption.AllDirectories).Single();
        File.WriteAllBytes(file,new byte[128]);
        fixture.Probe(first,null,"protection",false);
        Check(before==fixture.reads, "A rejected or broken override cannot fall back to the chat key");
        Catalog.RemoveKey(first.key);
        Catalog.RemoveKey(second.key);
        fixture.Probe(first,fixture.first);
        fixture.Probe(second,fixture.second);
        Check(File.ReadAllBytes(path).SequenceEqual(original), "Override removal leaves chat storage unchanged");
        File.WriteAllText(path,hex,Encoding.ASCII);
        fixture.Probe(second,fixture.second);
        foreach (string invalid in new[] { "", hex+"1", new string('x',128), new string('0',128), new string('0',70000) })
        {
            File.WriteAllText(path,invalid,Encoding.ASCII);
            fixture.Probe(second,null,"protection",false);
        }
        File.Delete(path);
        Check(!Directory.EnumerateFiles(temp,"*",SearchOption.AllDirectories).Any(), "No migrated secret files");
    }
}
