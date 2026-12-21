using System;
using System.IO;
using System.Text;

namespace HereInk
{
    internal static class UpdateFeedTest
    {
        private const string Hash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        private const string Asset = @"{""name"":""HereInk-2.10.0-win-x64.zip"",""size"":3,""state"":""uploaded"",
            ""browser_download_url"":""https://github.com/dcs-coder/HereInk/releases/download/v2.10.0/HereInk-2.10.0-win-x64.zip"",
            ""digest"":""sha256:" + Hash + @"""}";
        private static int checks;

        private static string Metadata(string asset)
        {
            return @"{""tag_name"":""v2.10.0"",""draft"":false,""prerelease"":false,""assets"":[" + asset + "]}";
        }
        private static void Check(bool ok, string what)
        {
            if (!ok) throw new Exception("FAIL " + what);
            checks++;
        }
        private static void Reject(Action action, string what)
        {
            try { action(); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception("FAIL " + what);
        }

        public static int Main(string[] args)
        {
            try
            {
                var json = Metadata(Asset);
                var info = UpdateFeed.Parse(json);
                Check(info.Version == new Version(2,10,0,0) && info.Version > new Version(2,9,9,0), "numeric version");
                Check(info.Tag == "v2.10.0" && info.PageUrl == "https://github.com/dcs-coder/HereInk/releases/tag/v2.10.0", "page");
                Check(info.CanInstall && info.Digest == Hash, "trusted asset metadata");
                foreach (string tag in new[] {"v2.10", "v2.10.0-rc.1", "v02.10.0", "v2.10.0/other", "v2.99999.1", "v-1.0.0"})
                    Reject(delegate { UpdateFeed.Parse(json.Replace("v2.10.0", tag)); }, "invalid tag " + tag);
                Reject(delegate { UpdateFeed.Parse(json.Replace("false", "true")); }, "draft or prerelease");
                Reject(delegate { UpdateFeed.Parse(json.Replace("prerelease", "missing")); }, "missing status");
                Reject(delegate { UpdateFeed.Parse("{}"); }, "empty response");
                foreach (string bad in new[] { "", Asset + "," + Asset, Asset.Replace(Hash, ""),
                    Asset.Replace("sha256:", "md5:"), Asset.Replace("digest", "unavailable"),
                    Asset.Replace("uploaded", "starter"), Asset.Replace("x64", "arm64"),
                    Asset.Replace(":3,", ":20000000,"), Asset.Replace(":3,", ":0,"),
                    Asset.Replace("github.com/", "github.com.invalid/") })
                {
                    var manual = UpdateFeed.Parse(Metadata(bad));
                    Check(!manual.CanInstall && manual.PageUrl == info.PageUrl, "manual release only");
                }
                Check(UpdateFeed.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com/asset?x=y")), "asset host");
                foreach (string url in new[] { "http://objects.githubusercontent.com/download",
                    "https://objects.githubusercontent.com:444/asset", "https://objects.githubusercontent.com.invalid/",
                    "https://user@objects.githubusercontent.com/", "https://other.invalid/", "https://github.com/another" })
                    Check(!UpdateFeed.AllowedRedirect(new Uri(url)), "unexpected redirect");
                var bytes = Encoding.ASCII.GetBytes("abc");
                UpdateFeed.Verify(info, bytes);
                Reject(delegate { UpdateFeed.Verify(info, new byte[3]); }, "changed payload");
                Reject(delegate { UpdateFeed.Verify(info, new byte[1]); }, "truncated payload");
                Reject(delegate { UpdateFeed.ReadBounded(new MemoryStream(bytes), 2); }, "size limit");
                Check(UpdateFeed.ReadBounded(new MemoryStream(bytes), 3).Length == 3, "exact size");
                Console.WriteLine("PASS {0} update feed checks.", checks);
                if (Array.IndexOf(args, "--live") >= 0)
                {
                    var live = UpdateFeed.Latest();
                    Console.WriteLine("Latest {0}, automatic install supported: {1}", live.Tag, live.CanInstall);
                    if (!live.CanInstall) return 2;
                    var package = UpdateFeed.Download(live);
                    Console.WriteLine("Verified {0} bytes, SHA-256 {1}. No files written.", package.Length, live.Digest);
                }
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }
}
