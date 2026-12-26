using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ChinaClock
{
    // 极简 JSON 解析/编码（RFC 8259 常用子集）：对象→Dictionary<string,object>、
    // 数组→List<object>、字符串→string、数字→double、布尔、null。
    // 纯函数（--selftest 覆盖转义/嵌套/非法输入）。手写而不引 System.Web.Extensions：
    // 主程序与 MCP bridge 共用同一份源码
    internal static class Json
    {
        private const int MaxDepth = 64;
        private const int MaxValues = 250000;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        // Count bytes as they arrive, including chunked or decompressed responses.
        internal static string ReadLimited(Stream input, int maxBytes)
        {
            if (maxBytes <= 0) throw new ArgumentOutOfRangeException("maxBytes");
            using (var data = new MemoryStream())
            {
                byte[] chunk = new byte[8192];
                int n;
                while ((n = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (data.Length + n > maxBytes) throw new InvalidDataException("响应内容过大。");
                    data.Write(chunk, 0, n);
                }
                byte[] bytes = data.GetBuffer();
                int start = data.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                try { return StrictUtf8.GetString(bytes, start, (int)data.Length - start); }
                catch (DecoderFallbackException ex) { throw new InvalidDataException("响应编码无效。", ex); }
            }
        }

        public static object Parse(string s)
        {
            if (s == null) return null;
            try
            {
                int i = 0, remaining = MaxValues;
                object v = Value(s, ref i, 0, ref remaining);
                Ws(s, ref i);
                return i == s.Length ? v : null; // 尾部有剩余内容 → 非法
            }
            catch (FormatException) { return null; }
        }

        public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
        public static List<object> Arr(object o) { return o as List<object>; }
        public static object Val(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }
        public static string Str(Dictionary<string, object> d, string key) { return Val(d, key) as string; }
        public static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            object v = Val(d, key);
            return v is double ? (double)v : fallback;
        }

        private static void Ws(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        }

        private static object Value(string s, ref int i, int depth, ref int remaining)
        {
            if (--remaining < 0) throw new FormatException("value limit");
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("eof");
            char c = s[i];
            if (depth >= MaxDepth && (c == '{' || c == '[')) throw new FormatException("depth limit");
            if (c == '{') return ObjVal(s, ref i, depth + 1, ref remaining);
            if (c == '[') return ArrVal(s, ref i, depth + 1, ref remaining);
            if (c == '"') return StrVal(s, ref i);
            if (Match(s, ref i, "true")) return true;
            if (Match(s, ref i, "false")) return false;
            if (Match(s, ref i, "null")) return null;
            return NumVal(s, ref i);
        }

        private static bool Match(string s, ref int i, string lit)
        {
            if (i + lit.Length <= s.Length && s.Substring(i, lit.Length) == lit) { i += lit.Length; return true; }
            return false;
        }

        private static object ObjVal(string s, ref int i, int depth, ref int remaining)
        {
            var d = new Dictionary<string, object>();
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("key");
                string k = StrVal(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("colon");
                i++;
                if (d.ContainsKey(k)) throw new FormatException("duplicate key");
                d[k] = Value(s, ref i, depth, ref remaining);
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("obj-eof");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("obj-sep");
            }
        }

        private static object ArrVal(string s, ref int i, int depth, ref int remaining)
        {
            var list = new List<object>();
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (true)
            {
                list.Add(Value(s, ref i, depth, ref remaining));
                Ws(s, ref i);
                if (i >= s.Length) throw new FormatException("arr-eof");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return list; }
                throw new FormatException("arr-sep");
            }
        }

        private static string StrVal(string s, ref int i)
        {
            i++; // 开引号
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("str-eof");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c < 0x20) throw new FormatException("control character");
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("esc-eof");
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("u-eof");
                        ushort unit;
                        if (!ushort.TryParse(s.Substring(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out unit))
                            throw new FormatException("unicode");
                        sb.Append((char)unit);
                        i += 4;
                        break;
                    default: throw new FormatException("esc");
                }
            }
        }

        private static void Digits(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            if (i == start) throw new FormatException("digits");
        }

        private static object NumVal(string s, ref int i)
        {
            int start = i;
            if (s[i] == '-') i++;
            if (i < s.Length && s[i] == '0') i++;
            else Digits(s, ref i);
            if (i < s.Length && s[i] == '.') { i++; Digits(s, ref i); }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                Digits(s, ref i);
            }
            double d;
            if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out d)
                || double.IsInfinity(d) || double.IsNaN(d))
                throw new FormatException("num");
            return d;
        }

        // 字符串字面量编码（请求体拼装用）
        public static string Encode(string s)
        {
            var sb = new StringBuilder("\"");
            if (s != null)
                foreach (char c in s)
                {
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) sb.Append("\\u" + ((int)c).ToString("x4"));
                            else sb.Append(c);
                            break;
                    }
                }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
