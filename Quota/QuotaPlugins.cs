using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    // 可信内置插件的不可变清单。它只描述宿主已经实现的适配器，不携带代码、端点或秘密。
    // 第三方 JavaScript 的安装、权限批准与网络执行仍由独立协议草案约束，不在此开放。
    internal sealed class QuotaPluginManifest
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly string[] RequiredFields =
        {
            "protocolVersion", "id", "name", "version", "execution", "adapter",
            "providerKind", "capabilities", "autoConfigure"
        };
        private static readonly string[] OptionalFields = { "description" };

        internal string Id { get; private set; }
        internal string Name { get; private set; }
        internal string Version { get; private set; }
        internal string Adapter { get; private set; }
        internal string ProviderKind { get; private set; }
        internal string Description { get; private set; }
        internal bool AutoConfigure { get; private set; }
        internal string[] Capabilities { get; private set; }

        internal static QuotaPluginManifest Parse(string json)
        {
            Dictionary<string, object> body = Json.Obj(Json.Parse(json));
            if (body == null) throw Invalid();
            HashSet<string> allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in RequiredFields) allowed.Add(key);
            foreach (string key in OptionalFields) allowed.Add(key);
            foreach (string key in body.Keys) if (!allowed.Contains(key)) throw Invalid();
            foreach (string key in RequiredFields)
                if (!body.ContainsKey(key)) throw Invalid();

            double protocol;
            if (!Number(body["protocolVersion"], out protocol) || protocol != 1.0) throw Invalid();
            string id = Json.Str(body, "id");
            string name = Json.Str(body, "name");
            string version = Json.Str(body, "version");
            string execution = Json.Str(body, "execution");
            string adapter = Json.Str(body, "adapter");
            string providerKind = Json.Str(body, "providerKind");
            string description = Json.Str(body, "description") ?? "";
            if (!IsPluginId(id) || execution != "builtin" || !IsPluginId(adapter)
                || !IsPluginId(providerKind) || !IsVersion(version)) throw Invalid();
            if (!ValidText(name, 80, true) || !ValidText(description, 200, false)) throw Invalid();
            object automatic = body["autoConfigure"];
            if (!(automatic is bool) || !(bool)automatic) throw Invalid();

            List<object> rawCapabilities = Json.Arr(body["capabilities"]);
            if (rawCapabilities == null || rawCapabilities.Count == 0 || rawCapabilities.Count > 2) throw Invalid();
            List<string> capabilities = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (object raw in rawCapabilities)
            {
                string capability = raw as string;
                if ((capability != "quotaWindow" && capability != "balance") || !seen.Add(capability)) throw Invalid();
                capabilities.Add(capability);
            }

            return new QuotaPluginManifest
            {
                Id = id,
                Name = name.Trim(),
                Version = version,
                Adapter = adapter,
                ProviderKind = providerKind,
                Description = description.Trim(),
                AutoConfigure = true,
                Capabilities = capabilities.ToArray()
            };
        }

        private static bool Number(object value, out double number)
        {
            number = value is double ? (double)value : double.NaN;
            return !double.IsNaN(number) && !double.IsInfinity(number);
        }

        private static bool IsPluginId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64) return false;
            foreach (char c in value)
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')) return false;
            return true;
        }

        private static bool IsVersion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 20) return false;
            string[] parts = value.Split('.');
            if (parts.Length != 3) return false;
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 5) return false;
                foreach (char c in part) if (c < '0' || c > '9') return false;
            }
            return true;
        }

        private static bool ValidText(string value, int maxUtf8Bytes, bool required)
        {
            if (value == null) return false;
            string trimmed = value.Trim();
            if (required && trimmed.Length == 0 || trimmed.Length == 0 && value.Length > 0) return false;
            foreach (char c in trimmed) if (char.IsControl(c)) return false;
            try { return StrictUtf8.GetByteCount(trimmed) <= maxUtf8Bytes; }
            catch (EncoderFallbackException) { return false; }
        }

        private static QuotaQueryException Invalid()
        {
            return new QuotaQueryException("内置额度插件清单无效");
        }
    }

    // 注册表只保存轻量清单与工厂；首次发现或路由查询时才创建实际适配器。
    internal sealed class QuotaPluginRegistration
    {
        private readonly object _gate = new object();
        private readonly Func<IQuotaDataSource> _factory;
        private IQuotaDataSource _source;

        internal QuotaPluginManifest Manifest { get; private set; }
        internal bool IsLoaded { get { lock (_gate) return _source != null; } }

        internal QuotaPluginRegistration(QuotaPluginManifest manifest, Func<IQuotaDataSource> factory)
        {
            if (manifest == null || factory == null) throw new QuotaQueryException("内置额度插件注册无效");
            Manifest = manifest;
            _factory = factory;
        }

        internal IQuotaDataSource LoadSource()
        {
            lock (_gate)
            {
                if (_source == null)
                {
                    IQuotaDataSource created = _factory();
                    if (created == null) throw new QuotaQueryException("内置额度插件加载失败");
                    _source = created;
                }
                return _source;
            }
        }
    }

    // 按 ProviderKind 路由，不允许一个插件查询或提交另一个插件的实例。
    internal sealed class QuotaPluginRegistry : ICancellableQuotaSource
    {
        private readonly QuotaPluginRegistration[] _plugins;

        internal string DisplayName
        {
            get { return _plugins.Length == 1 ? _plugins[0].Manifest.Name : "额度来源"; }
        }

        internal QuotaPluginRegistry() : this(QuotaPluginCatalog.LoadBuiltIn()) { }

        internal QuotaPluginRegistry(IList<QuotaPluginRegistration> plugins)
        {
            if (plugins == null || plugins.Count == 0) throw new QuotaQueryException("未找到可用的内置额度插件");
            List<QuotaPluginRegistration> copy = new List<QuotaPluginRegistration>();
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (QuotaPluginRegistration plugin in plugins)
            {
                if (plugin == null || !ids.Add(plugin.Manifest.Id) || !kinds.Add(plugin.Manifest.ProviderKind))
                    throw new QuotaQueryException("内置额度插件标识重复");
                copy.Add(plugin);
            }
            _plugins = copy.ToArray();
        }

        public QuotaSourceInfo[] GetSources()
        {
            List<QuotaSourceInfo> sources = new List<QuotaSourceInfo>();
            List<string> errors = new List<string>();
            HashSet<string> identities = new HashSet<string>(StringComparer.Ordinal);
            foreach (QuotaPluginRegistration plugin in _plugins)
            {
                if (!plugin.Manifest.AutoConfigure) continue;
                try
                {
                    QuotaSourceInfo[] found = plugin.LoadSource().GetSources();
                    if (found == null) continue;
                    foreach (QuotaSourceInfo source in found)
                    {
                        if (source == null || source.ProviderInstanceId.Length == 0) continue;
                        if (source.ProviderKind != plugin.Manifest.ProviderKind
                            || !identities.Add(source.ProviderInstanceId))
                            throw new QuotaQueryException("额度插件返回了无效的订阅实例");
                        sources.Add(source);
                    }
                }
                catch (Exception ex) { errors.Add(QuotaService.SafeError(ex)); }
            }
            if (sources.Count == 0 && errors.Count > 0)
                throw new QuotaQueryException(string.Join("；", errors.ToArray()));
            return sources.ToArray();
        }

        public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow)
        {
            return Query(source, utcNow, CancellationToken.None);
        }

        public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow, CancellationToken cancellation)
        {
            if (source == null) throw new QuotaQueryException("订阅实例不存在");
            foreach (QuotaPluginRegistration plugin in _plugins)
                if (plugin.Manifest.ProviderKind == source.ProviderKind)
                    return QuotaQuery.Run(plugin.LoadSource(), source, utcNow, cancellation);
            throw new QuotaQueryException("未找到该订阅对应的额度插件");
        }
    }

    internal static class QuotaPluginCatalog
    {
        private const int MaxManifestBytes = 64 * 1024;
        private const string ResourcePrefix = "ChinaClock.QuotaPlugins.";
        private const string ResourceSuffix = ".plugin.json";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal static QuotaPluginRegistration[] LoadBuiltIn()
        {
            Assembly assembly = typeof(QuotaPluginCatalog).Assembly;
            string[] resources = assembly.GetManifestResourceNames();
            Array.Sort(resources, StringComparer.Ordinal);
            List<QuotaPluginRegistration> plugins = new List<QuotaPluginRegistration>();
            foreach (string resource in resources)
            {
                if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                    || !resource.EndsWith(ResourceSuffix, StringComparison.Ordinal)) continue;
                string packageId = resource.Substring(ResourcePrefix.Length,
                    resource.Length - ResourcePrefix.Length - ResourceSuffix.Length);
                QuotaPluginManifest manifest = QuotaPluginManifest.Parse(ReadManifest(assembly, resource));
                if (packageId != manifest.Id) throw new QuotaQueryException("内置额度插件目录与清单标识不一致");
                plugins.Add(new QuotaPluginRegistration(manifest, CreateFactory(manifest)));
            }
            if (plugins.Count == 0) throw new QuotaQueryException("未找到内置额度插件清单");
            return plugins.ToArray();
        }

        internal static string UserSummary()
        {
            QuotaPluginRegistration[] plugins = LoadBuiltIn();
            StringBuilder text = new StringBuilder();
            text.AppendLine("已安装的内置来源插件：").AppendLine();
            foreach (QuotaPluginRegistration plugin in plugins)
            {
                QuotaPluginManifest manifest = plugin.Manifest;
                text.AppendLine(manifest.Name + " " + manifest.Version);
                text.AppendLine("方式：自动发现、按需加载、只读查询");
                text.AppendLine("能力：" + Capabilities(manifest.Capabilities));
                text.AppendLine("配置：无需填写 Token 或接口地址");
                if (manifest.Description.Length > 0) text.AppendLine(manifest.Description);
                text.AppendLine();
            }
            text.Append("凭据由原应用配置提供，不写入插件清单。第三方 JavaScript 插件尚未开放。");
            return text.ToString();
        }

        private static string Capabilities(IEnumerable<string> values)
        {
            List<string> labels = new List<string>();
            foreach (string value in values)
                labels.Add(value == "quotaWindow" ? "周期额度" : "账户余额");
            return string.Join("、", labels.ToArray());
        }

        private static Func<IQuotaDataSource> CreateFactory(QuotaPluginManifest manifest)
        {
            if (manifest.Adapter == ProviderInstanceIdentity.CcSwitchKind
                && manifest.ProviderKind == ProviderInstanceIdentity.CcSwitchKind)
                return delegate { return new CcSwitchQuotaSource(); };
            throw new QuotaQueryException("内置额度插件适配器未注册");
        }

        private static string ReadManifest(Assembly assembly, string resource)
        {
            using (Stream stream = assembly.GetManifestResourceStream(resource))
            {
                if (stream == null || stream.Length > MaxManifestBytes)
                    throw new QuotaQueryException("内置额度插件清单无效");
                using (MemoryStream memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    if (memory.Length == 0 || memory.Length > MaxManifestBytes)
                        throw new QuotaQueryException("内置额度插件清单无效");
                    try { return StrictUtf8.GetString(memory.ToArray()); }
                    catch (DecoderFallbackException) { throw new QuotaQueryException("内置额度插件清单不是有效 UTF-8"); }
                }
            }
        }
    }
}
