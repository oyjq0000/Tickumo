using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;

namespace ChinaClock
{
    internal sealed class FixtureHttpRequest
    {
        public string Method, Path, Body;
        private readonly Dictionary<string, string> _headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string Header(string name)
        {
            string value;
            return _headers.TryGetValue(name, out value) ? value : "";
        }

        public static FixtureHttpRequest Read(NetworkStream stream)
        {
            var header = new List<byte>();
            int end = 0;
            do
            {
                int b = stream.ReadByte();
                if (b < 0 || header.Count >= 16384) throw new InvalidDataException("HTTP 请求头无效。");
                header.Add((byte)b);
                end = (end << 8) | b;
            } while (end != 0x0d0a0d0a);
            string[] lines = Encoding.ASCII.GetString(header.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            string[] start = lines[0].Split(' ');
            var request = new FixtureHttpRequest { Method = start[0], Path = start[1] };
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                request._headers.Add(line.Substring(0, colon), line.Substring(colon + 1).Trim());
            }
            if (string.Equals(request.Header("Expect"), "100-continue", StringComparison.OrdinalIgnoreCase))
            {
                byte[] ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(ack, 0, ack.Length);
            }
            int length;
            int.TryParse(request.Header("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out length);
            if (length < 0 || length > 1048576) throw new InvalidDataException("HTTP 请求体超出限制。");
            byte[] body = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int count = stream.Read(body, offset, length - offset);
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            request.Body = Encoding.UTF8.GetString(body);
            return request;
        }
    }
}
