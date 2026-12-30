using System;
using System.IO;
using System.Linq;
using System.Threading;

// Compiled together with the production release reader. Only the local
// verifier runs. The downloaded EXE stays in memory and is never started.
internal static class PublishedRelease
{
    private static int Main(string[] args)
    {
        try
        {
            var tag = "v" + args[0];
            var cancel = CancellationToken.None;
            var release = Releases.List(cancel).GetAwaiter().GetResult().SingleOrDefault(r => r.tag_name == tag);
            if (release == null)
            {
                Console.Error.WriteLine("{0} is missing from the public release list. After publication, allow the GitHub cache to refresh and retry.",tag);
                return 1;
            }
            if (!release.Available)
            {
                Console.Error.WriteLine("{0} is not a stable release with a verifiable EXE and SHA256SUMS.",tag);
                return 1;
            }
            var bytes = Releases.VerifyAssets(release,cancel).GetAwaiter().GetResult();
            var sums = File.ReadAllBytes(Path.Combine(args[1],"SHA256SUMS"));
            var exe = File.ReadAllBytes(Path.Combine(args[1],Releases.FileName));
            if (!bytes.SequenceEqual(exe))
            {
                Console.Error.WriteLine("{0} EXE differs from the archive.",tag);
                return 1;
            }
            if (release.Sums.digest != "sha256:" + Releases.Hash(sums))
            {
                Console.Error.WriteLine("{0} SHA256SUMS differs from the archive.",tag);
                return 1;
            }
            Console.WriteLine("Verified {0} on GitHub: EXE ({1} bytes) and SHA256SUMS match the archive.",tag,bytes.Length);
            Console.WriteLine("SHA-256 {0}",Releases.Hash(bytes));
            return 0;
        }
        catch (ReleaseFailure error) { Console.Error.WriteLine(error.Message); }
        catch (Exception error) { Console.Error.WriteLine("Release check failed: " + error.GetType().Name); }
        return 1;
    }
}
