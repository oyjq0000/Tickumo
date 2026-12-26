using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ChinaClock
{
    // ProviderInstanceID v1：稳定身份与查询配置版本分离。
    // 规范编码只允许 ASCII unreserved 原样出现，其余 UTF-8 字节统一写为大写 %HH。
    internal static class ProviderInstanceIdentity
    {
        internal const string CcSwitchKind = "cc-switch";
        internal const string DemoKind = "demo";
        internal const string JavaScriptKind = "js";
        internal const int MaxLength = 512;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static string ForCcSwitch(string appType, string sourceKey)
        {
            string app = (appType ?? "").Trim().ToLowerInvariant();
            if (!IsLowerAscii(app, false) || string.IsNullOrEmpty(sourceKey) || ContainsControl(sourceKey)) return "";
            return Compose(CcSwitchKind, app, sourceKey);
        }

        internal static string ForDemo(string sourceKey)
        {
            return string.IsNullOrEmpty(sourceKey) || ContainsControl(sourceKey)
                ? "" : Compose(DemoKind, "builtin", sourceKey);
        }

        internal static string ForJavaScript(string pluginId, string instanceKey)
        {
            string plugin = (pluginId ?? "").Trim().ToLowerInvariant();
            if (!IsPluginId(plugin) || string.IsNullOrEmpty(instanceKey) || ContainsControl(instanceKey)) return "";
            return Compose(JavaScriptKind, plugin, instanceKey);
        }

        private static bool IsPluginId(string value)
        {
            return IsLowerAscii(value, true) && value.Length <= 64;
        }

        private static bool IsLowerAscii(string value, bool allowDash)
        {
            if (value.Length == 0) return false;
            foreach (char c in value)
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || (allowDash && c == '-'))) return false;
            return true;
        }

        private static bool ContainsControl(string value)
        {
            foreach (char c in value) if (c < 0x20 || c == 0x7f) return true;
            return false;
        }

        internal static string Normalize(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Length > MaxLength) return "";
            string[] parts = raw.Split(':');
            if (parts.Length != 3 || parts[1].Length == 0 || parts[2].Length == 0) return "";
            string kind = parts[0];
            if (kind != CcSwitchKind && kind != DemoKind && kind != JavaScriptKind) return "";
            if (kind == DemoKind && parts[1] != "builtin") return "";
            if (kind == JavaScriptKind && !IsPluginId(parts[1])) return "";
            if (kind == CcSwitchKind && !IsLowerAscii(parts[1], false)) return "";

            string owner, key;
            try
            {
                owner = Decode(parts[1]);
                key = Decode(parts[2]);
            }
            catch (DecoderFallbackException) { return ""; }
            catch (FormatException) { return ""; }
            if (owner.Length == 0 || key.Length == 0 || ContainsControl(owner) || ContainsControl(key)) return "";
            // 不 Trim、不转小写、不做 Unicode 归一化，也绝不二次解码。
            // Compose 同时拒绝未保留字符的多余转义（例如 %41）和小写十六进制。
            string canonical = Compose(kind, owner, key);
            return string.Equals(canonical, raw, StringComparison.Ordinal) ? canonical : "";
        }

        internal static string[] NormalizeIds(IEnumerable<string> ids)
        {
            List<string> result = new List<string>();
            if (ids == null) return result.ToArray();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string raw in ids)
            {
                string id = Normalize(raw);
                if (id.Length > 0 && seen.Add(id)) result.Add(id);
            }
            return result.ToArray();
        }

        internal static string KindOf(string raw)
        {
            string id = Normalize(raw);
            if (id.StartsWith(CcSwitchKind + ":", StringComparison.Ordinal)) return CcSwitchKind;
            if (id.StartsWith(DemoKind + ":", StringComparison.Ordinal)) return DemoKind;
            if (id.StartsWith(JavaScriptKind + ":", StringComparison.Ordinal)) return JavaScriptKind;
            return "unknown";
        }

        private static string Compose(string kind, string owner, string key)
        {
            string escapedOwner = Escape(owner), escapedKey = Escape(key);
            if (string.IsNullOrEmpty(escapedOwner) || string.IsNullOrEmpty(escapedKey)) return "";
            string value = kind + ":" + escapedOwner + ":" + escapedKey;
            return value.Length <= MaxLength ? value : "";
        }

        private static string Escape(string value)
        {
            byte[] bytes;
            try { bytes = StrictUtf8.GetBytes(value ?? ""); }
            catch (EncoderFallbackException) { return null; }
            StringBuilder result = new StringBuilder(bytes.Length);
            const string hex = "0123456789ABCDEF";
            foreach (byte b in bytes)
            {
                if (IsUnreserved(b)) result.Append((char)b);
                else result.Append('%').Append(hex[b >> 4]).Append(hex[b & 15]);
            }
            return result.ToString();
        }

        private static string Decode(string value)
        {
            MemoryStream bytes = new MemoryStream(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '%')
                {
                    if (i + 2 >= value.Length) throw new FormatException();
                    int high = Hex(value[i + 1]), low = Hex(value[i + 2]);
                    if (high < 0 || low < 0) throw new FormatException();
                    bytes.WriteByte((byte)((high << 4) | low));
                    i += 2;
                }
                else
                {
                    if (c > 0x7f || !IsUnreserved((byte)c)) throw new FormatException();
                    bytes.WriteByte((byte)c);
                }
            }
            return StrictUtf8.GetString(bytes.ToArray());
        }

        private static int Hex(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        private static bool IsUnreserved(byte b)
        {
            return (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z')
                || (b >= (byte)'0' && b <= (byte)'9') || b == '-' || b == '.' || b == '_' || b == '~';
        }
    }
}
