using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace ChinaClock
{
    internal static class IcsClient
    {
        internal const int MaxBytes = 8 * 1024 * 1024;

        internal static Uri Address(string value)
        {
            string url = (value ?? "").Trim();
            if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)
                || url.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
                url = "https" + url.Substring(url.IndexOf(':'));
            Uri uri;
            if (url.Length > 8192 || url.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0
                || !Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.UserInfo.Length > 0
                || uri.Fragment.Length > 0 || uri.Host.Length == 0
                || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
                throw new ArgumentException("请粘贴 HTTPS 或 webcal 日历订阅链接。");
            return uri;
        }

        // No cookies, default credentials or calendar account headers. Never put a URL,
        // redirect location or server response body into diagnostics.
        internal static string Download(Uri url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var elapsed = Stopwatch.StartNew();
            Uri current = url;
            for (int i = 0; i <= 5; i++)
            {
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                request.UserAgent = "Tickumo ICS";
                request.Accept = "text/calendar, */*;q=0.5";
                request.Timeout = request.ReadWriteTimeout = 15000;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                if (current.IsLoopback) request.Proxy = null;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        Uri next;
                        string location = response.Headers[HttpResponseHeader.Location];
                        if (string.IsNullOrEmpty(location) || !Uri.TryCreate(current, location, out next)
                            || (!url.IsLoopback && next.IsLoopback) || (current.Scheme == "https" && next.Scheme != "https"))
                            throw new InvalidOperationException();
                        current = Address(next.AbsoluteUri);
                        continue;
                    }
                    if (code != 200) throw new WebException();
                    if (response.ContentLength > MaxBytes) throw new InvalidDataException();
                    using (Stream input = response.GetResponseStream())
                    using (var data = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (elapsed.Elapsed.TotalSeconds > 45) throw new WebException();
                            if (data.Length + n > MaxBytes) throw new InvalidDataException();
                            data.Write(buffer, 0, n);
                        }
                        return LocalDataFile.Utf8.GetString(data.GetBuffer(), 0, (int)data.Length);
                    }
                }
            }
            throw new InvalidOperationException();
        }

        internal static string Error(Exception error)
        {
            var web = error as WebException;
            if (web != null)
            {
                using (var response = web.Response as HttpWebResponse)
                {
                    if (response != null)
                    {
                        int code = (int)response.StatusCode;
                        if (code == 401 || code == 403 || code == 404 || code == 410)
                            return "无法访问，请检查链接是否已失效。";
                        return "日历服务暂时不可用（HTTP " + code + "）。";
                    }
                }
                return "连接失败，请检查网络或稍后重试。";
            }
            if (error is InvalidDataException) return "日历过大或重复次数过多。";
            if (error is NotSupportedException) return "日历的时间或重复规则暂不支持。";
            if (error is FormatException || error is DecoderFallbackException)
                return "请检查链接是否为 iCal / ICS 订阅地址。";
            if (error is IOException || error is UnauthorizedAccessException) return "读取或保存订阅失败。";
            return "无法更新，请检查订阅地址。";
        }
    }
}
