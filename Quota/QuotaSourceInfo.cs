using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace ChinaClock
{
    internal enum QuotaProtocol
    {
        Unsupported,
        Demo,
        Kimi,
        MiniMaxCn,
        MiniMaxGlobal,
        Zhipu,
        ZhipuBalance
    }

    // 设置界面只读取 ProviderInstanceId/Name 等展示字段。凭据仅在本进程内用于单次查询，
    // 不写日志、不复制到 settings.ini，也不通过异常文本返回。
    internal sealed class QuotaSourceInfo
    {
        public string ProviderInstanceId { get; private set; }
        public string Id { get { return ProviderInstanceId; } }
        public string ProviderKind { get { return ProviderInstanceIdentity.KindOf(ProviderInstanceId); } }
        public string Name { get; private set; }
        public bool IsCurrent { get; private set; }
        public int SortIndex { get; private set; }
        public bool IsSupported { get { return Protocol != QuotaProtocol.Unsupported && ProviderInstanceId.Length > 0; } }
        public string UnsupportedReason { get; private set; }
        internal QuotaProtocol Protocol { get; private set; }
        internal string BaseUrl { get; private set; }
        internal string ApiKey { get; private set; }
        // 查询配置生命周期版本：改名和排序不变，协议、Base URL、Key 任一变化即失效旧快照。
        internal string ConfigRevision { get; private set; }

        internal QuotaSourceInfo(string id, string name, bool isCurrent, int sortIndex,
            QuotaProtocol protocol, string baseUrl, string apiKey, string unsupportedReason)
        {
            ProviderInstanceId = ProviderInstanceIdentity.Normalize(id);
            Name = string.IsNullOrEmpty(name) ? "未命名订阅" : name;
            IsCurrent = isCurrent;
            SortIndex = sortIndex;
            Protocol = protocol;
            BaseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            ApiKey = (apiKey ?? "").Trim();
            UnsupportedReason = unsupportedReason ?? "该额度查询模板暂不支持";
            if (protocol != QuotaProtocol.Unsupported && protocol != QuotaProtocol.Demo && ApiKey.Length == 0)
            {
                Protocol = QuotaProtocol.Unsupported;
                UnsupportedReason = "CC Switch 中未找到可用凭据";
            }
            ConfigRevision = ComputeConfigRevision(Protocol, BaseUrl, ApiKey);
        }

        private static string ComputeConfigRevision(QuotaProtocol protocol, string baseUrl, string apiKey)
        {
            using (SHA256 sha = SHA256.Create())
            using (System.IO.MemoryStream input = new System.IO.MemoryStream())
            {
                AddFingerprintPart(input, "quota-config-v1");
                AddFingerprintPart(input, ((int)protocol).ToString(System.Globalization.CultureInfo.InvariantCulture));
                AddFingerprintPart(input, baseUrl ?? "");
                AddFingerprintPart(input, apiKey ?? "");
                byte[] hash = sha.ComputeHash(input.ToArray());
                StringBuilder text = new StringBuilder(2 + hash.Length * 2);
                text.Append("1:");
                foreach (byte b in hash) text.Append(b.ToString("x2"));
                return text.ToString();
            }
        }

        private static void AddFingerprintPart(System.IO.Stream stream, string value)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(value);
            byte[] length = BitConverter.GetBytes(bytes.Length);
            stream.Write(length, 0, length.Length);
            stream.Write(bytes, 0, bytes.Length);
        }

        internal static QuotaSourceInfo Demo(string id, string name, bool current, int sortIndex)
        {
            return new QuotaSourceInfo(ProviderInstanceIdentity.ForDemo(id), name, current, sortIndex, QuotaProtocol.Demo, "", "", "");
        }
    }

    internal static class QuotaSourceSelection
    {
        internal const int MaxVisibleSources = 3;

        internal static string[] NormalizeIds(IEnumerable<string> ids)
        {
            return ProviderInstanceIdentity.NormalizeIds(ids);
        }

        internal static QuotaSourceInfo[] Select(IList<QuotaSourceInfo> available,
            IEnumerable<string> savedIds, bool hasSavedSelection)
        {
            List<QuotaSourceInfo> result = new List<QuotaSourceInfo>();
            if (available == null) return result.ToArray();
            if (hasSavedSelection)
            {
                // 已保存的选择按用户勾选顺序恢复；已删除或不再支持的来源直接过滤。
                foreach (string id in NormalizeIds(savedIds))
                {
                    QuotaSourceInfo found = FindSupported(available, id);
                    if (found == null) continue;
                    result.Add(found);
                    if (result.Count == MaxVisibleSources) break;
                }
                return result.ToArray();
            }

            List<QuotaSourceInfo> defaults = new List<QuotaSourceInfo>();
            HashSet<string> instanceIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (QuotaSourceInfo source in available)
                if (source != null && source.IsSupported && instanceIds.Add(source.ProviderInstanceId)) defaults.Add(source);
            defaults.Sort(delegate(QuotaSourceInfo a, QuotaSourceInfo b)
            {
                if (a.IsCurrent != b.IsCurrent) return a.IsCurrent ? -1 : 1;
                int sort = a.SortIndex.CompareTo(b.SortIndex);
                return sort != 0 ? sort : string.CompareOrdinal(a.Id, b.Id);
            });
            for (int i = 0; i < defaults.Count && i < MaxVisibleSources; i++) result.Add(defaults[i]);
            return result.ToArray();
        }

        internal static string[] SelectedIds(IList<QuotaSourceInfo> available)
        {
            QuotaSourceInfo[] selected = Select(available, Settings.QuotaProviderInstanceIds, Settings.QuotaProviderSelectionSaved);
            string[] ids = new string[selected.Length];
            for (int i = 0; i < selected.Length; i++) ids[i] = selected[i].Id;
            return ids;
        }

        private static QuotaSourceInfo FindSupported(IList<QuotaSourceInfo> sources, string id)
        {
            foreach (QuotaSourceInfo source in sources)
                if (source != null && source.IsSupported && source.Id == id) return source;
            return null;
        }
    }
}
