using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // An API response can supply a version and digest, never an executable URL.
    internal sealed class AppRelease
    {
        internal const string Repo = "https://github.com/oyjq0000/Tickumo";
        internal const string Feed = "https://api.github.com/repos/oyjq0000/Tickumo/releases/latest";
        internal const string Site = "https://oyjq0000.github.io/Tickumo/"; // 设置「关于与更新」页的官网入口
        internal const int MaxZip = 64 * 1024 * 1024;
        internal readonly string Tag;
        internal readonly string Digest;
        internal readonly string ChangeLog;
        internal string FileName { get { return "tickumo-windows-" + Tag + ".zip"; } }
        internal string Package { get { return Repo + "/releases/download/" + Tag + "/" + FileName; } }
        internal string Notes { get { return Repo + "/releases/tag/" + Tag; } }

        internal AppRelease(string tag, string digest, string changeLog = null)
        {
            if (ParseTag(tag) == null) throw new InvalidDataException();
            Tag = tag;
            Digest = digest;
            ChangeLog = changeLog;
        }

        // Treat release notes as plain text only. No links, HTML or RTF from the feed are executed.
        private static string ReadNotes(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            bool truncated = body.Length > 16000;
            if (truncated) body = body.Substring(0, 16000);
            var notes = new StringBuilder();
            bool omitInstallSteps = false;
            foreach (string raw in body.Split('\n'))
            {
                string s = raw.Trim();
                if (s.StartsWith("**Full Changelog**:", StringComparison.OrdinalIgnoreCase) ||
                    s.StartsWith("Full Changelog:", StringComparison.OrdinalIgnoreCase)) continue;
                if (s.StartsWith("#"))
                {
                    s = s.TrimStart('#', ' ');
                    omitInstallSteps = s == "升级" || s == "安装方法" || s == "手动升级";
                    if (s.StartsWith("刻豆 · Tickumo v", StringComparison.Ordinal)) continue;
                }
                if (omitInstallSteps) continue;
                if (s.StartsWith("- ") || s.StartsWith("* ")) s = "•  " + s.Substring(2);
                s = Regex.Replace(s, @"!?\[([^\[\]]{1,200})\]\([^)]+\)", "$1");
                s = s.Replace("**", "").Replace("\0", "").Replace("\u202e", "").Replace("\u202d", "").Replace("`", "");
                if (s.Length == 0) continue;
                if (notes.Length > 0) notes.Append("\r\n\r\n");
                notes.Append(s);
            }
            if (truncated) notes.Append("\r\n\r\n完整日志请在「关于与更新」页打开发布页查看。");
            return notes.ToString();
        }

        internal static Version ParseTag(string tag)
        {
            if (tag == null || !Regex.IsMatch(tag, @"\Av(0|[1-9][0-9]{0,3})\.(0|[1-9][0-9]{0,3})(\.[1-9][0-9]{0,3})?\z")) return null;
            Version v = Version.Parse(tag.Substring(1));
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), 0);
        }

        internal bool NewerThan(string label)
        {
            bool preview = label.EndsWith("-preview", StringComparison.Ordinal);
            Version current = ParseTag("v" + (preview ? label.Substring(0, label.Length - 8) : label));
            return current != null && ParseTag(Tag).CompareTo(current) >= (preview ? 0 : 1);
        }

        internal static AppRelease Parse(string text)
        {
            var obj = Json.Obj(Json.Parse(text));
            string tag = Json.Str(obj, "tag_name");
            if (!object.Equals(Json.Val(obj, "draft"), false) || !object.Equals(Json.Val(obj, "prerelease"), false)
                || Json.Str(obj, "html_url") != Repo + "/releases/tag/" + tag)
                throw new InvalidDataException();
            var release = new AppRelease(tag, null, ReadNotes(Json.Str(obj, "body")));
            var assets = Json.Arr(Json.Val(obj, "assets"));
            if (assets == null) return release;
            string digest = null;
            int zip = 0, sidecar = 0;
            foreach (object raw in assets)
            {
                var a = Json.Obj(raw);
                string name = Json.Str(a, "name");
                string url = Json.Str(a, "browser_download_url");
                if (name == release.FileName && url == release.Package)
                {
                    zip++;
                    string value = Json.Str(a, "digest") ?? "";
                    if (Regex.IsMatch(value, @"\Asha256:[0-9a-fA-F]{64}\z")) digest = value.Substring(7).ToLowerInvariant();
                }
                if (name == release.FileName + ".sha256" && url == release.Package + ".sha256") sidecar++;
            }
            return zip == 1 && sidecar == 1 && digest != null ? new AppRelease(tag, digest, release.ChangeLog) : release;
        }

        internal static bool AllowedAssetRedirect(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
                && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
                (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");
        }

        private static void Fetch(string url, Stream output, int limit)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var uri = new Uri(url);
            for (int hop = 0; hop <= 2; hop++)
            {
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect = false;
                request.UserAgent = "Tickumo/" + BuildVersion.Label;
                request.Timeout = request.ReadWriteTimeout = 15000;
                request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && url != Feed)
                    {
                        if (!Uri.TryCreate(response.Headers["Location"], UriKind.Absolute, out uri) ||
                            !AllowedAssetRedirect(uri)) throw new InvalidDataException();
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit)
                        throw new InvalidDataException();
                    using (Stream input = response.GetResponseStream()) CopyLimited(input, output, limit);
                    return;
                }
            }
            throw new InvalidDataException();
        }

        internal static void CopyLimited(Stream input, Stream output, int limit)
        {
            byte[] buf = new byte[65536];
            int count;
            while ((count = input.Read(buf, 0, buf.Length)) > 0)
            {
                if (count > limit) throw new InvalidDataException();
                limit -= count;
                output.Write(buf, 0, count);
            }
        }

        private static string FetchText(string url, int limit)
        {
            using (var stream = new MemoryStream())
            {
                Fetch(url, stream, limit);
                return new UTF8Encoding(false, true).GetString(stream.ToArray());
            }
        }

        internal static AppRelease Latest() { return Parse(FetchText(Feed, 1024 * 1024)); }

        internal static string InstalledReleaseManifest()
        {
            return FetchText(Repo + "/releases/download/v" + BuildVersion.Number + "/" + UpdateJob.Manifest, 1024);
        }

        internal static string Hash(Stream input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        internal void CheckSidecar(string contents)
        {
            if (Digest == null || contents.TrimEnd('\r', '\n') != Digest + "  " + FileName)
                throw new InvalidDataException();
        }

        internal void Download(string file)
        {
            if (Digest == null || !NewerThan(BuildVersion.Label)) throw new InvalidDataException();
            CheckSidecar(FetchText(Package + ".sha256", 512));
            using (var zip = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Fetch(Package, zip, MaxZip);
        }
    }
}
