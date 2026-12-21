using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace HereInk
{
    internal sealed class ReleaseInfo
    {
        internal readonly Version Version;
        internal readonly string Tag, Digest;
        internal readonly int Size;
        internal bool CanInstall { get { return Digest != null; } }
        internal string PageUrl { get { return UpdateFeed.Releases + "/tag/" + Tag; } }
        internal string DownloadUrl { get { return UpdateFeed.Releases + "/download/" + Tag + "/" + FileName; } }
        internal string FileName { get { return "HereInk-" + Tag.Substring(1) + "-win-x64.zip"; } }

        internal ReleaseInfo(Version version, string digest = null, int size = 0)
        {
            Version = version;
            Tag = "v" + version.ToString(3);
            Digest = digest;
            Size = size;
        }
    }

    // All network calls run on a worker. Release metadata never supplies the
    // destination of a request or the name of a file on the user's machine.
    internal static class UpdateFeed
    {
        internal const string Releases = "https://github.com/dcs-coder/HereInk/releases";
        private const string Api = "https://api.github.com/repos/dcs-coder/HereInk/releases/latest";
        private const int MetadataLimit = 256 * 1024, PackageLimit = 16 * 1024 * 1024;

        internal static ReleaseInfo Latest()
        {
            var bytes = Fetch(new Uri(Api), MetadataLimit, false);
            return Parse(new UTF8Encoding(false, true).GetString(bytes));
        }

        private static object Value(Dictionary<string, object> item, string key)
        {
            object value;
            return item != null && item.TryGetValue(key, out value) ? value : null;
        }

        internal static ReleaseInfo Parse(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = MetadataLimit, RecursionLimit = 32 };
            var release = serializer.DeserializeObject(json) as Dictionary<string, object>;
            string tag = Value(release, "tag_name") as string;
            Version parsed;
            if (!Object.Equals(Value(release, "draft"), false) || !Object.Equals(Value(release, "prerelease"), false)
                || tag == null || !Regex.IsMatch(tag, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")
                || !Version.TryParse(tag.Substring(1), out parsed) || "v" + parsed.ToString(3) != tag
                || parsed.Major > 65534 || parsed.Minor > 65534 || parsed.Build > 65534)
                throw new InvalidDataException("无法识别 GitHub 正式版。");

            var version = new Version(parsed.Major, parsed.Minor, parsed.Build, 0);
            var manual = new ReleaseInfo(version);
            var assets = Value(release, "assets") as object[];
            if (assets == null) return manual;
            ReleaseInfo match = null;
            foreach (object entry in assets)
            {
                var asset = entry as Dictionary<string, object>;
                if (Value(asset, "name") as string != manual.FileName) continue;
                string digest = Value(asset, "digest") as string;
                object size = Value(asset, "size");
                if (match != null || Value(asset, "state") as string != "uploaded"
                    || Value(asset, "browser_download_url") as string != manual.DownloadUrl
                    || !(size is int) || (int)size <= 0 || (int)size > PackageLimit
                    || digest == null || !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                    return manual;
                match = new ReleaseInfo(version, digest.Substring(7).ToLowerInvariant(), (int)size);
            }
            return match ?? manual;
        }

        internal static byte[] Download(ReleaseInfo release)
        {
            if (release == null || !release.CanInstall || release.Size <= 0 || release.Size > PackageLimit)
                throw new InvalidDataException("此版本没有可校验的 Windows 更新包。");
            var bytes = Fetch(new Uri(release.DownloadUrl), release.Size, true);
            Verify(release, bytes);
            return bytes;
        }

        internal static void Verify(ReleaseInfo release, byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                if (bytes.Length != release.Size || !String.Equals(
                    BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""), release.Digest,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包大小或 SHA-256 校验不符，已停止更新。");
            }
        }

        internal static bool AllowedRedirect(Uri destination)
        {
            return destination != null && destination.IsAbsoluteUri && destination.Scheme == Uri.UriSchemeHttps
                && destination.IsDefaultPort && destination.UserInfo.Length == 0 && destination.Fragment.Length == 0
                && (destination.IdnHost == "release-assets.githubusercontent.com"
                    || destination.IdnHost == "objects.githubusercontent.com");
        }

        private static byte[] Fetch(Uri url, int limit, bool package)
        {
            for (int hop = 0; hop <= 3; hop++)
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.AllowAutoRedirect = false;
                request.UseDefaultCredentials = false;
                request.UserAgent = "HereInk-Update";
                request.Accept = package ? "application/octet-stream" : "application/vnd.github+json";
                request.Timeout = request.ReadWriteTimeout = 12000;
                using (var deadline = new Timer(delegate { request.Abort(); }, null, package ? 45000 : 15000, Timeout.Infinite))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (package && (status == 301 || status == 302 || status == 303 || status == 307 || status == 308))
                    {
                        Uri next;
                        if (!Uri.TryCreate(response.Headers["Location"], UriKind.Absolute, out next) || !AllowedRedirect(next))
                            throw new InvalidDataException("更新包下载地址不受支持。");
                        url = next;
                        continue;
                    }
                    if (status != 200 || response.ContentLength > limit)
                        throw new InvalidDataException("GitHub 返回的更新数据异常。");
                    using (var stream = response.GetResponseStream())
                        return ReadBounded(stream, limit);
                }
            }
            throw new InvalidDataException("更新包下载重定向过多。");
        }

        internal static byte[] ReadBounded(Stream stream, int limit)
        {
            using (var output = new MemoryStream())
            {
                var buffer = new byte[16384];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (output.Length + count > limit)
                        throw new InvalidDataException("更新数据超出大小限制。");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }
    }
}
