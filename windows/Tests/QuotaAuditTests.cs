using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ChinaClock
{
    internal static class QuotaAuditTests
    {
        internal static void Run(Action<string, bool, string> check)
        {
            DateTime utc = new DateTime(2027, 1, 6, 12, 0, 0, DateTimeKind.Utc);
            QuotaSnapshot[] items = QuotaDemoSource.Query(utc, 0);
            check("额度演示源包含周期额度与余额，且全部明确标记演示",
                items.Length == 3 && items[0].Kind == QuotaEntryKind.QuotaWindow
                && items[2].Kind == QuotaEntryKind.Balance && items[0].IsDemo && items[2].IsDemo, "");
            check("额度助手默认选取剩余比例最低的周期窗口",
                QuotaDemoSource.Primary(items) == items[1] && items[1].WindowName == "每周", "");
            check("卡片摘要优先五小时且不会改变全窗口健康判断",
                QuotaDemoSource.BriefPrimary(items) == items[0]
                && QuotaDemoSource.Primary(items) == items[1], "");
            check("没有五小时窗口时摘要回退每周，纯余额来源仍可显示",
                QuotaDemoSource.BriefPrimary(new[] { items[1], items[2] }) == items[1]
                && QuotaDemoSource.BriefPrimary(new[] { items[2] }) == items[2]
                && QuotaDemoSource.BriefPrimary(new QuotaSnapshot[0]) == null, "");
            check("余额不参与周期百分比和重置倒计时",
                !items[2].RemainingPercent.HasValue && items[2].CountdownText(utc) == "账户余额", "");
            check("空额度集合有安全回退", QuotaDemoSource.Primary(new QuotaSnapshot[0]) == null, "");
            check("演示序列可实际到达低额度警告状态",
                QuotaDemoSource.Primary(QuotaDemoSource.Query(utc, 5)).Health == QuotaHealth.Warning, "");

            QuotaSnapshot warning = Sample(15, 100);
            QuotaSnapshot depleted = Sample(0, 100);
            check("额度健康状态区分正常、偏低与耗尽",
                Sample(50, 100).Health == QuotaHealth.Normal && warning.Health == QuotaHealth.Warning
                && depleted.Health == QuotaHealth.Depleted, "");
            warning.IsStale = true;
            check("旧数据状态优先于额度阈值", warning.Health == QuotaHealth.Stale, "");
            QuotaSourceResult lowA = EnergyRow("a", 0), lowB = EnergyRow("b", 12), normalC = EnergyRow("c", 65);
            check("只有一个订阅低额且其他正常时人物保持日常状态",
                !DesktopOverlayForm.AllVisibleQuotasLow(new QuotaSourceResult[0])
                && !DesktopOverlayForm.AllVisibleQuotasLow(new[] { lowA, lowB, normalC }), "");
            normalC = EnergyRow("c", 0);
            check("当前展示的三个订阅全部低额才进入低能量状态",
                DesktopOverlayForm.AllVisibleQuotasLow(new[] { lowA, lowB, normalC }), "");
            lowB.MarkStale("网络错误");
            check("陈旧或不可用数据不算作已确认低额度",
                !DesktopOverlayForm.AllVisibleQuotasLow(new[] { lowA, lowB, normalC }), "");
            string countdown = items[0].CountdownText(utc);
            check("周期重置倒计时使用未来时间",
                items[0].ResetAtUtc > utc && countdown.StartsWith("2 小时", StringComparison.Ordinal)
                && countdown.EndsWith("后重置", StringComparison.Ordinal), countdown);

            AppearanceTests(check);
            PluginManifestTests(check, utc);

            bool oldCompanion = Settings.CompanionEnabled;
            bool oldQuota = Settings.QuotaEnabled;
            int oldMinutes = Settings.QuotaRefreshMinutes;
            try
            {
                Settings.ApplyLine("CompanionEnabled", "true");
                Settings.ApplyLine("QuotaEnabled", "true");
                Settings.ApplyLine("QuotaRefreshMinutes", "0");
                bool lower = Settings.CompanionEnabled && Settings.QuotaEnabled && Settings.QuotaRefreshMinutes == 1;
                Settings.ApplyLine("QuotaRefreshMinutes", "2000");
                check("伙伴与额度独立设置解析并钳制自动刷新间隔", lower && Settings.QuotaRefreshMinutes == 1440, "");
                Settings.ApplyLine("QuotaAssistantEnabled", "false");
                check("未发布的旧总开关不会被新配置读取", Settings.QuotaEnabled && Settings.CompanionEnabled, "");
            }
            finally
            {
                Settings.CompanionEnabled = oldCompanion;
                Settings.QuotaEnabled = oldQuota;
                Settings.QuotaRefreshMinutes = oldMinutes;
            }

            Rectangle area = new Rectangle(100, 100, 800, 600);
            Point clamped = DesktopOverlayForm.ClampPosition(new Point(-50, 900), new Size(200, 100), area);
            check("悬浮窗位置钳回当前显示器工作区", clamped == new Point(100, 600), clamped.ToString());
            check("多订阅迷你卡片尺寸与高分屏缩放正确",
                DesktopOverlayForm.CollapsedSizeForSources(1, 1f) == new Size(290, 208)
                && DesktopOverlayForm.CollapsedSizeForSources(2, 1f) == new Size(330, 230)
                && DesktopOverlayForm.CollapsedSizeForSources(3, 1.5f) == new Size(495, 345), "");
            check("四种开关组合映射到三种布局或完全关闭",
                ClockForm.ResolveOverlayLayout(false, false) == null
                && ClockForm.ResolveOverlayLayout(true, false) == DesktopOverlayLayout.CompanionOnly
                && ClockForm.ResolveOverlayLayout(false, true) == DesktopOverlayLayout.QuotaOnly
                && ClockForm.ResolveOverlayLayout(true, true) == DesktopOverlayLayout.Combined, "");
            check("故障级联恢复不重置提示且重新启用成功后才恢复提示",
                !ClockForm.OverlayFailureRecovered(DesktopOverlayLayout.QuotaOnly, true, false)
                && !ClockForm.OverlayFailureRecovered(DesktopOverlayLayout.CompanionOnly, false, true)
                && ClockForm.OverlayFailureRecovered(DesktopOverlayLayout.QuotaOnly, false, true)
                && ClockForm.OverlayFailureRecovered(DesktopOverlayLayout.CompanionOnly, true, false)
                && ClockForm.OverlayFailureRecovered(DesktopOverlayLayout.Combined, true, true), "");
            check("人物单开与额度单开尺寸紧凑且 DPI 缩放一致",
                DesktopOverlayForm.CollapsedSizeForLayout(DesktopOverlayLayout.CompanionOnly, 0, 1f) == new Size(140, 230)
                && DesktopOverlayForm.CollapsedSizeForLayout(DesktopOverlayLayout.QuotaOnly, 1, 1f) == new Size(190, 158)
                && DesktopOverlayForm.CollapsedSizeForLayout(DesktopOverlayLayout.QuotaOnly, 3, 1.5f) == new Size(300, 225), "");
            int[] refreshValues = SettingsForm.QuotaRefreshValues(15);
            check("非预设刷新间隔保留在下拉值中且预设间隔不重复",
                Array.IndexOf(refreshValues, 15) >= 0 && refreshValues.Length == 6
                && SettingsForm.QuotaRefreshValues(5).Length == 5, string.Join(",", refreshValues));
            bool sqliteError = false;
            try { CcSwitchDatabase.TryReadRow(5); }
            catch (QuotaQueryException) { sqliteError = true; }
            check("SQLite 仅将 ROW 与 DONE 视为正常读取状态",
                CcSwitchDatabase.TryReadRow(100) && !CcSwitchDatabase.TryReadRow(101) && sqliteError, "");
            CcSwitchDatabaseTests(check);
            ProviderInstanceIdentityTests(check);
            SourceSelectionTests(check);
            ProviderParsingTests(check, utc);
            FailureIsolationTests(check);
            ConfigurationLifecycleTests(check);
            OverlayLifecycleTests(check);
            OverlayClickRegionTests(check);
            OverlayTopmostRepairTests(check);
            HttpSecurityTests(check);
            CompanionAnimations(check);
            SettingsReloadTests(check);
        }

        private static void PluginManifestTests(Action<string, bool, string> check, DateTime utc)
        {
            QuotaPluginRegistration[] builtIn = QuotaPluginCatalog.LoadBuiltIn();
            check("内置插件目录清单随程序嵌入且不提前创建适配器",
                builtIn.Length == 1 && builtIn[0].Manifest.Id == "cc-switch"
                && builtIn[0].Manifest.ProviderKind == ProviderInstanceIdentity.CcSwitchKind
                && builtIn[0].Manifest.AutoConfigure && !builtIn[0].IsLoaded, "");

            QuotaPluginManifest valid = QuotaPluginManifest.Parse(ManifestJson("demo", "demo"));
            check("可信插件清单解析自动配置与额度能力",
                valid.Id == "demo" && valid.AutoConfigure && valid.Capabilities.Length == 2
                && valid.Capabilities[0] == "quotaWindow" && valid.Capabilities[1] == "balance", "");

            string[] invalidManifests =
            {
                ManifestJson("demo", "demo").Replace("\"protocolVersion\": 1", "\"protocolVersion\": 2"),
                ManifestJson("Demo", "demo"),
                ManifestJson("demo", "demo").Replace("\"execution\": \"builtin\"", "\"execution\": \"javascript\""),
                ManifestJson("demo", "demo").Replace("\"autoConfigure\": true", "\"autoConfigure\": false"),
                ManifestJson("demo", "demo").Replace("\"quotaWindow\"", "\"usedPercent\""),
                ManifestJson("demo", "demo").Replace("\"balance\"]", "\"balance\", \"balance\"]"),
                ManifestJson("demo", "demo").Replace("\"version\": \"1.0.0\"", "\"version\": \"1.0\""),
                ManifestJson("demo", "demo").Replace("\n}", ",\n  \"apiKey\": \"must-not-be-here\"\n}")
            };
            bool rejected = true;
            foreach (string json in invalidManifests) if (!RejectManifest(json)) rejected = false;
            check("非法版本身份能力自动配置及秘密字段均被清单校验拒绝", rejected, "");

            int creates = 0;
            FakeQuotaSource fake = new FakeQuotaSource();
            QuotaPluginRegistration registration = new QuotaPluginRegistration(valid,
                delegate { creates++; return fake; });
            QuotaPluginRegistry registry = new QuotaPluginRegistry(new[] { registration });
            bool before = creates == 0 && !registration.IsLoaded;
            QuotaSourceInfo[] first = registry.GetSources();
            QuotaSourceInfo[] second = registry.GetSources();
            QuotaSnapshot[] queried = registry.Query(first[0], utc);
            check("插件首次发现才加载且后续发现和查询复用同一适配器",
                before && creates == 1 && registration.IsLoaded && first.Length == 2 && second.Length == 2
                && queried.Length > 0 && queried[0].ProviderInstanceId == first[0].ProviderInstanceId, "");

            QuotaSourceInfo[] defaults = QuotaSourceSelection.Select(first, null, false);
            check("插件自动发现直接沿用当前来源优先的零配置选择",
                defaults.Length == 2 && defaults[0].IsCurrent && defaults[0].Id == first[0].Id, "");

            int wrongKindLoads = 0;
            QuotaPluginRegistration wrongKindRegistration = new QuotaPluginRegistration(valid,
                delegate { wrongKindLoads++; return fake; });
            QuotaPluginRegistry wrongKindRegistry = new QuotaPluginRegistry(new[] { wrongKindRegistration });
            string routeError = "";
            try { wrongKindRegistry.Query(ForeignPluginSource("foreign", "外部实例", 0), utc); }
            catch (Exception ex) { routeError = QuotaService.SafeError(ex); }
            check("未匹配 ProviderKind 的查询不会加载或借用其他插件",
                wrongKindLoads == 0 && routeError.IndexOf("未找到", StringComparison.Ordinal) >= 0, "");

            bool duplicateRejected;
            try
            {
                new QuotaPluginRegistry(new[] { registration, registration });
                duplicateRejected = false;
            }
            catch (QuotaQueryException) { duplicateRejected = true; }
            check("重复插件标识与 ProviderKind 在注册阶段被拒绝", duplicateRejected, "");

            QuotaPluginRegistration invalidSource = new QuotaPluginRegistration(valid,
                delegate { return new MutableQuotaSource { Current = ForeignPluginSource("wrong", "错误实例", 0) }; });
            QuotaPluginRegistry invalidRegistry = new QuotaPluginRegistry(new[] { invalidSource });
            string identityError = "";
            try { invalidRegistry.GetSources(); }
            catch (Exception ex) { identityError = QuotaService.SafeError(ex); }
            check("插件不能发现或提交其他 ProviderKind 的订阅实例",
                identityError.IndexOf("无效的订阅实例", StringComparison.Ordinal) >= 0, "");

            QuotaPluginRegistration mixedRegistration = new QuotaPluginRegistration(valid,
                delegate { return new MixedValidityQuotaSource(); });
            QuotaSourceInfo[] mixedSources = new QuotaPluginRegistry(new[] { mixedRegistration }).GetSources();
            check("空实例身份的异常行被跳过且同插件正常来源继续返回",
                mixedSources.Length == 1 && mixedSources[0].Id == ProviderInstanceIdentity.ForDemo("valid"), "");

            string summary = QuotaPluginCatalog.UserSummary();
            check("插件信息只提供自动配置说明并明确第三方脚本尚未开放",
                summary.IndexOf("CC Switch", StringComparison.Ordinal) >= 0
                && summary.IndexOf("无需填写", StringComparison.Ordinal) >= 0
                && summary.IndexOf("尚未开放", StringComparison.Ordinal) >= 0, "");
        }

        private static QuotaSourceInfo ForeignPluginSource(string key, string name, int sort)
        {
            return new QuotaSourceInfo(ProviderInstanceIdentity.ForCcSwitch("claude", key),
                name, false, sort, QuotaProtocol.Kimi, "https://example.com", key, "");
        }

        private static string ManifestJson(string id, string providerKind)
        {
            return "{\n"
                + "  \"protocolVersion\": 1,\n"
                + "  \"id\": \"" + id + "\",\n"
                + "  \"name\": \"Test Plugin\",\n"
                + "  \"version\": \"1.0.0\",\n"
                + "  \"execution\": \"builtin\",\n"
                + "  \"adapter\": \"" + providerKind + "\",\n"
                + "  \"providerKind\": \"" + providerKind + "\",\n"
                + "  \"capabilities\": [\"quotaWindow\", \"balance\"],\n"
                + "  \"autoConfigure\": true\n}";
        }

        private static bool RejectManifest(string json)
        {
            try { QuotaPluginManifest.Parse(json); return false; }
            catch (QuotaQueryException) { return true; }
        }

        private static void AppearanceTests(Action<string, bool, string> check)
        {
            int oldThreshold = Settings.QuotaWarningPercent;
            string oldNormal = Settings.QuotaNormalColor;
            string oldWarning = Settings.QuotaWarningColor;
            string oldDepleted = Settings.QuotaDepletedColor;
            try
            {
                Settings.ApplyLine("QuotaWarningPercent", "-1");
                bool lower = Settings.QuotaWarningPercent == 0;
                Settings.ApplyLine("QuotaWarningPercent", "120");
                bool upper = Settings.QuotaWarningPercent == 99;
                Settings.ApplyLine("QuotaWarningPercent", "37");
                check("低额阈值解析并钳制到 0 至 99", lower && upper && Settings.QuotaWarningPercent == 37, "");

                Settings.QuotaWarningPercent = 20;
                bool defaults = Sample(50, 100).Health == QuotaHealth.Normal
                    && Sample(15, 100).Health == QuotaHealth.Warning
                    && Sample(0, 100).Health == QuotaHealth.Depleted;
                Settings.QuotaWarningPercent = 10;
                bool raised = Sample(15, 100).Health == QuotaHealth.Normal;
                Settings.QuotaWarningPercent = 0;
                check("阈值即时改变健康状态且零阈值只预警耗尽",
                    defaults && raised && Sample(1, 100).Health == QuotaHealth.Normal
                    && Sample(0, 100).Health == QuotaHealth.Depleted, "");

                check("颜色只接受规范六位十六进制并统一大写",
                    QuotaAppearance.NormalizeColor("#a1b2c3") == "#A1B2C3"
                    && QuotaAppearance.NormalizeColor("red") == ""
                    && QuotaAppearance.NormalizeColor("#123") == ""
                    && QuotaAppearance.NormalizeColor("#GG0000") == ""
                    && QuotaAppearance.NormalizeColor("") == ""
                    && QuotaAppearance.NormalizeColor(null) == "", "");

                PanelPalette palette = PanelPalette.Load();
                Settings.QuotaNormalColor = "#4472C4";
                Settings.QuotaWarningColor = "#9B59B6";
                Settings.QuotaDepletedColor = "#E0483E";
                check("三种健康状态使用各自自定义颜色且陈旧状态不覆盖",
                    QuotaAppearance.ForHealth(QuotaHealth.Normal, palette) == Color.FromArgb(68, 114, 196)
                    && QuotaAppearance.ForHealth(QuotaHealth.Warning, palette) == Color.FromArgb(155, 89, 182)
                    && QuotaAppearance.ForHealth(QuotaHealth.Depleted, palette) == Color.FromArgb(224, 72, 62)
                    && QuotaAppearance.ForHealth(QuotaHealth.Stale, palette) == palette.Sub, "");

                Settings.QuotaNormalColor = Settings.QuotaWarningColor = Settings.QuotaDepletedColor = "";
                check("空颜色分别跟随当前主题的正常偏低和耗尽色",
                    QuotaAppearance.ForHealth(QuotaHealth.Normal, palette) == palette.Good
                    && QuotaAppearance.ForHealth(QuotaHealth.Warning, palette) == palette.WorkFg
                    && QuotaAppearance.ForHealth(QuotaHealth.Depleted, palette) == palette.Red, "");

                Settings.QuotaWarningPercent = 37;
                Settings.QuotaNormalColor = "#4472C4";
                Settings.QuotaWarningColor = "#9B59B6";
                Settings.QuotaDepletedColor = "#E0483E";
                bool saved = Settings.TrySave();
                string ini = saved ? File.ReadAllText(Settings.FilePath, Encoding.UTF8) : "";
                check("阈值和三项配色完整写入设置文件",
                    saved && ini.IndexOf("QuotaWarningPercent=37", StringComparison.Ordinal) >= 0
                    && ini.IndexOf("QuotaNormalColor=#4472C4", StringComparison.Ordinal) >= 0
                    && ini.IndexOf("QuotaWarningColor=#9B59B6", StringComparison.Ordinal) >= 0
                    && ini.IndexOf("QuotaDepletedColor=#E0483E", StringComparison.Ordinal) >= 0, "");
            }
            finally
            {
                Settings.QuotaWarningPercent = oldThreshold;
                Settings.QuotaNormalColor = oldNormal;
                Settings.QuotaWarningColor = oldWarning;
                Settings.QuotaDepletedColor = oldDepleted;
            }
        }

        private static void ProviderInstanceIdentityTests(Action<string, bool, string> check)
        {
            string escaped = ProviderInstanceIdentity.ForCcSwitch("Claude", "team:west,01");
            check("CC Switch 实例 ID 包含适配器命名空间并转义分隔符",
                escaped == "cc-switch:claude:team%3Awest%2C01"
                && ProviderInstanceIdentity.Normalize(escaped) == escaped
                && ProviderInstanceIdentity.KindOf(escaped) == ProviderInstanceIdentity.CcSwitchKind, escaped);
            check("实例身份不受显示名称影响且不同账号不会碰撞",
                ProviderInstanceIdentity.ForCcSwitch("claude", "account-a")
                    != ProviderInstanceIdentity.ForCcSwitch("claude", "account-b")
                && ProviderInstanceIdentity.ForCcSwitch("claude", "account-a")
                    == ProviderInstanceIdentity.ForCcSwitch("Claude", "account-a"), "");
            string js = ProviderInstanceIdentity.ForJavaScript("acme-usage", "work");
            check("JS 插件与内置演示源使用不同的实例命名空间",
                js == "js:acme-usage:work"
                && ProviderInstanceIdentity.ForDemo("coding") == "demo:builtin:coding"
                && ProviderInstanceIdentity.KindOf(js) == ProviderInstanceIdentity.JavaScriptKind, "");
            check("未发布旧键值和损坏实例 ID 不进入新配置",
                ProviderInstanceIdentity.Normalize("claude:account-a").Length == 0
                && ProviderInstanceIdentity.Normalize("demo:coding").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a,b").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%3ab").Length == 0
                && ProviderInstanceIdentity.ForJavaScript("bad id", "default").Length == 0, "");
            string[] normalized = ProviderInstanceIdentity.NormalizeIds(new[]
                { escaped, escaped, "legacy:value", js, "" });
            check("实例 ID 列表过滤非法值、去重并保留勾选顺序",
                normalized.Length == 2 && normalized[0] == escaped && normalized[1] == js, "");
            string unicode = ProviderInstanceIdentity.ForCcSwitch("claude", " 账户%😀");
            check("实例键严格按 UTF-8 编码中文、空白、百分号和补充平面字符",
                unicode == "cc-switch:claude:%20%E8%B4%A6%E6%88%B7%25%F0%9F%98%80"
                && ProviderInstanceIdentity.Normalize(unicode) == unicode, unicode);
            check("原始实例键不 Trim、不转小写且不做 Unicode 归一化",
                ProviderInstanceIdentity.ForCcSwitch("claude", " key")
                    != ProviderInstanceIdentity.ForCcSwitch("claude", "key")
                && ProviderInstanceIdentity.ForCcSwitch("claude", "Key")
                    != ProviderInstanceIdentity.ForCcSwitch("claude", "key")
                && ProviderInstanceIdentity.ForCcSwitch("claude", "é")
                    != ProviderInstanceIdentity.ForCcSwitch("claude", "e\u0301"), "");
            check("非法转义、非法 UTF-8、孤立代理和非规范编码全部拒绝",
                ProviderInstanceIdentity.Normalize("cc-switch:claude:a%").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%0G").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%FF").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%3ab").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%41b").Length == 0
                && ProviderInstanceIdentity.Normalize("cc-switch:%63laude:key").Length == 0
                && ProviderInstanceIdentity.ForCcSwitch("claude", "\uD800").Length == 0, "");
            check("编码后的百分号只解码一次且不会与冒号身份碰撞",
                ProviderInstanceIdentity.Normalize("cc-switch:claude:a%253A") == "cc-switch:claude:a%253A"
                && ProviderInstanceIdentity.Normalize("cc-switch:claude:a%253A")
                    != ProviderInstanceIdentity.Normalize("cc-switch:claude:a%3A"), "");
            check("超长实例 ID 和外围空白直接拒绝而不截断或修补",
                ProviderInstanceIdentity.ForCcSwitch("claude", new string('a', 512)).Length == 0
                && ProviderInstanceIdentity.Normalize(" " + escaped).Length == 0
                && ProviderInstanceIdentity.Normalize(escaped + " ").Length == 0, "");
            QuotaSourceInfo demo = QuotaSourceInfo.Demo("coding", "任意显示名", true, 0);
            check("来源模型同时公开规范实例 ID 和 ProviderKind",
                demo.ProviderInstanceId == "demo:builtin:coding" && demo.Id == demo.ProviderInstanceId
                && demo.ProviderKind == ProviderInstanceIdentity.DemoKind, "");
        }

        private static void SourceSelectionTests(Action<string, bool, string> check)
        {
            List<QuotaSourceInfo> sources = new List<QuotaSourceInfo>();
            for (int i = 0; i < 5; i++)
                sources.Add(QuotaSourceInfo.Demo("s" + i, "来源 " + i, i == 2, i));
            QuotaSourceInfo[] defaults = QuotaSourceSelection.Select(sources, null, false);
            check("超过三个来源时默认当前来源优先且最多三个",
                defaults.Length == 3 && defaults[0].Id == ProviderInstanceIdentity.ForDemo("s2")
                && defaults[1].Id == ProviderInstanceIdentity.ForDemo("s0")
                && defaults[2].Id == ProviderInstanceIdentity.ForDemo("s1"), "");
            QuotaSourceInfo[] deduplicated = QuotaSourceSelection.Select(new[]
            {
                sources[0], QuotaSourceInfo.Demo("s0", "改名后的重复实例", false, 99), sources[1]
            }, null, false);
            check("同一实例重复发现时按实例 ID 去重而不是占用两个名额",
                deduplicated.Length == 2 && deduplicated[0].Id != deduplicated[1].Id
                && deduplicated[0].Id == ProviderInstanceIdentity.ForDemo("s0")
                && deduplicated[1].Id == ProviderInstanceIdentity.ForDemo("s1"), "");

            string s1 = ProviderInstanceIdentity.ForDemo("s1"), s2 = ProviderInstanceIdentity.ForDemo("s2");
            string s3 = ProviderInstanceIdentity.ForDemo("s3"), s4 = ProviderInstanceIdentity.ForDemo("s4");
            string s0 = ProviderInstanceIdentity.ForDemo("s0");
            QuotaSourceInfo[] saved = QuotaSourceSelection.Select(sources, new[] { s3, "missing", s1 }, true);
            check("用户选择按原顺序恢复并过滤已删除来源",
                saved.Length == 2 && saved[0].Id == s3 && saved[1].Id == s1, "");
            check("用户主动取消全部来源后保持空选择",
                QuotaSourceSelection.Select(sources, new string[0], true).Length == 0, "");
            check("损坏的持久化选择也不会突破三个上限",
                QuotaSourceSelection.Select(sources, new[] { s4, s3, s2, s1, s0 }, true).Length == 3, "");
            sources.RemoveAt(3);
            check("来源删除后旧标识不会被其他订阅顶替",
                QuotaSourceSelection.Select(sources, new[] { s3, s1 }, true).Length == 1, "");

            string[] oldIds = Settings.QuotaProviderInstanceIds;
            bool oldSaved = Settings.QuotaProviderSelectionSaved;
            try
            {
                string ccA = ProviderInstanceIdentity.ForCcSwitch("claude", "a");
                string ccB = ProviderInstanceIdentity.ForCcSwitch("claude", "b");
                Settings.ApplyLine("QuotaProviderInstanceIds", ccA + "," + ccA + "," + ccB);
                Settings.ApplyLine("QuotaProviderSelectionSaved", "true");
                bool normalized = Settings.QuotaProviderSelectionSaved && Settings.QuotaProviderInstanceIds.Length == 2
                    && Settings.QuotaProviderInstanceIds[0] == ccA && Settings.QuotaProviderInstanceIds[1] == ccB;
                Settings.ApplyLine("QuotaProviderIds", ccB);
                bool legacyIgnored = Settings.QuotaProviderInstanceIds.Length == 2
                    && Settings.QuotaProviderInstanceIds[0] == ccA;
                Settings.ApplyLine("QuotaProviderInstanceIds", "");
                check("新实例 ID 设置去重并保留显式空选择",
                    normalized && legacyIgnored && Settings.QuotaProviderSelectionSaved
                    && Settings.QuotaProviderInstanceIds.Length == 0, "");

                Settings.QuotaProviderInstanceIds = new[] { ccA, ccB };
                bool written = Settings.TrySave();
                string ini = written ? File.ReadAllText(Settings.FilePath, Encoding.UTF8) : "";
                check("设置文件只序列化新实例键且保留多个同类型账号",
                    written && ini.IndexOf("QuotaProviderInstanceIds=" + ccA + "," + ccB, StringComparison.Ordinal) >= 0
                    && ini.IndexOf("\nQuotaProviderIds=", StringComparison.Ordinal) < 0, "");
            }
            finally
            {
                Settings.QuotaProviderInstanceIds = oldIds;
                Settings.QuotaProviderSelectionSaved = oldSaved;
            }
        }

        private static void CcSwitchDatabaseTests(Action<string, bool, string> check)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ChinaClockSqlite-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string database = Path.Combine(directory, "cc-switch.db");
            try
            {
                string missingError = "";
                try { CcSwitchDatabase.ReadSources(Path.Combine(directory, "missing.db")); }
                catch (Exception ex) { missingError = QuotaService.SafeError(ex); }
                check("CC Switch 数据库不存在时给出可操作的友好提示",
                    missingError.IndexOf("未检测到", StringComparison.Ordinal) >= 0
                    && missingError.IndexOf("启用额度查询", StringComparison.Ordinal) >= 0, missingError);

                using (SqliteFixture fixture = new SqliteFixture(database))
                {
                    fixture.Execute("CREATE TABLE providers(id TEXT,app_type TEXT,name TEXT,settings_config TEXT,meta TEXT,is_current INTEGER,sort_index INTEGER)");
                    fixture.InsertProvider("valid", "Kimi", true, 0);
                    fixture.Execute("INSERT INTO providers VALUES('broken','claude','Broken','{','{}',0,1)");
                    QuotaSourceInfo[] rows = CcSwitchDatabase.ReadSources(database);
                    check("真实 SQLite 自动发现读取正常行并跳过单行损坏 JSON",
                        rows.Length == 1 && rows[0].Name == "Kimi" && rows[0].Protocol == QuotaProtocol.Kimi, "");
                }

                string noTable = Path.Combine(directory, "no-table.db");
                using (SqliteFixture fixture = new SqliteFixture(noTable)) { fixture.Execute("CREATE TABLE other(id TEXT)"); }
                string schemaError = "";
                try { CcSwitchDatabase.ReadSources(noTable); }
                catch (Exception ex) { schemaError = QuotaService.SafeError(ex); }
                check("真实 SQLite 缺表时返回结构不支持而不是误报空来源",
                    schemaError.IndexOf("结构暂不支持", StringComparison.Ordinal) >= 0, schemaError);

                using (SqliteFixture locker = new SqliteFixture(database))
                {
                    locker.Execute("BEGIN EXCLUSIVE");
                    string lockError = "";
                    try { CcSwitchDatabase.ReadSources(database); }
                    catch (Exception ex) { lockError = QuotaService.SafeError(ex); }
                    finally { locker.Execute("ROLLBACK"); }
                    check("真实 SQLite 写锁经过等待后安全报错且连接可继续释放",
                        lockError.IndexOf("正被占用", StringComparison.Ordinal) >= 0
                        || lockError.IndexOf("SQLite 5", StringComparison.Ordinal) >= 0, lockError);
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        private static void ProviderParsingTests(Action<string, bool, string> check, DateTime utc)
        {
            const string claudeKimi = "{\"env\":{\"ANTHROPIC_BASE_URL\":\"https://api.kimi.com/coding\",\"ANTHROPIC_AUTH_TOKEN\":\"dummy\"}}";
            const string kimiMeta = "{\"usage_script\":{\"enabled\":true,\"code\":\"\",\"codingPlanProvider\":\"kimi\"}}";
            QuotaSourceInfo kimi = CcSwitchQuotaSource.ParseProvider("k", "claude", "Kimi", claudeKimi, kimiMeta, true, 0);
            check("CC Switch Claude 凭据与 Kimi 内置模板可识别",
                kimi != null && kimi.Protocol == QuotaProtocol.Kimi
                && kimi.Id == ProviderInstanceIdentity.ForCcSwitch("claude", "k") && kimi.IsSupported, "");

            const string claudeZhipu = "{\"env\":{\"ANTHROPIC_BASE_URL\":\"https://open.bigmodel.cn/api/coding/paas/v4\",\"ANTHROPIC_AUTH_TOKEN\":\"native-dummy\"}}";
            string customCode = "const r = await request('{{baseUrl}}/user/balance', {headers:{Authorization:'Bearer {{apiKey}}'}}); return response.balance;";
            string customMeta = "{\"usage_script\":{\"enabled\":true,\"templateType\":\"token_plan\",\"codingPlanProvider\":\"zhipu\",\"baseUrl\":\"https://ignored.example\",\"apiKey\":\"ignored-dummy\",\"code\":" + Json.Encode(customCode) + "}}";
            QuotaSourceInfo zhipu = CcSwitchQuotaSource.ParseProvider("z", "claude", "Zhipu GLM", claudeZhipu, customMeta, false, 1);
            check("token_plan 优先走智谱原生协议且使用供应商原生凭据",
                zhipu != null && zhipu.Protocol == QuotaProtocol.Zhipu
                && zhipu.BaseUrl == "https://open.bigmodel.cn/api/coding/paas/v4" && zhipu.ApiKey == "native-dummy", "");
            QuotaSourceInfo conflict = CcSwitchQuotaSource.ParseProvider("conflict", "claude", "X", claudeKimi, customMeta, true, 0);
            QuotaSourceInfo proxy = CcSwitchQuotaSource.ParseProvider("proxy", "claude", "P",
                claudeKimi.Replace("api.kimi.com", "proxy.example"), kimiMeta, true, 0);
            check("套餐标记与地址冲突或未经绑定的代理不进入默认及已保存的查询列表",
                !conflict.IsSupported && !proxy.IsSupported && conflict.ApiKey.Length == 0 && proxy.ApiKey.Length == 0
                && QuotaSourceSelection.Select(new[] { conflict, proxy }, null, false).Length == 0
                && QuotaSourceSelection.Select(new[] { conflict, proxy }, new[] { conflict.Id, proxy.Id }, true).Length == 0, "");
            check("官方套餐拒绝其他服务商凭据和非标准地址",
                !CcSwitchQuotaSource.ParseProvider("bad", "claude", "B",
                    claudeKimi.Replace("ANTHROPIC_AUTH_TOKEN", "GOOGLE_API_KEY"), kimiMeta, false, 0).IsSupported
                && !CcSwitchQuotaSource.ParseProvider("port", "claude", "B",
                    claudeKimi.Replace("api.kimi.com", "api.kimi.com:8443"), kimiMeta, false, 0).IsSupported, "");
            string miniMeta = kimiMeta.Replace("kimi", "minimax");
            check("MiniMax 国际和中国区按原始主机匹配",
                CcSwitchQuotaSource.ParseProvider("mm", "claude", "M", claudeKimi.Replace("api.kimi.com", "api.minimax.io"),
                    miniMeta, false, 0).Protocol == QuotaProtocol.MiniMaxGlobal
                && CcSwitchQuotaSource.ParseProvider("mm", "claude", "M", claudeKimi.Replace("api.kimi.com", "api.minimaxi.com"),
                    miniMeta, false, 0).Protocol == QuotaProtocol.MiniMaxCn, "");
            string legacyMeta = "{\"usage_script\":{\"enabled\":true,\"code\":" + Json.Encode(customCode) + "}}";
            check("非原生已知余额静态模板仍可识别且不执行 JavaScript",
                CcSwitchQuotaSource.ParseProvider("legacy", "claude", "Legacy", claudeKimi, legacyMeta, false, 1).Protocol == QuotaProtocol.ZhipuBalance, "");
            using (var local = new TinyHttpServer("HTTP/1.1 200 OK", "{\"balance\":12}"))
            {
                string endpoint = "\"baseUrl\":" + Json.Encode(local.Endpoint.ToString()) + ",";
                string unpaired = legacyMeta.Replace("\"code\":", endpoint + "\"code\":");
                string paired = unpaired.Replace("\"code\":", "\"apiKey\":\"fixture-only\",\"code\":");
                var missing = CcSwitchQuotaSource.ParseProvider("a", "claude", "A", claudeKimi, unpaired, false, 0);
                var complete = CcSwitchQuotaSource.ParseProvider("b", "claude", "B", claudeKimi, paired, false, 1);
                var adapter = new CcSwitchQuotaSource(AgendaStore.DataDir);
                bool rejected = false;
                try { adapter.Query(missing, utc); }
                catch (QuotaQueryException) { rejected = true; }
                check("跨来源的余额地址缺少专用密钥时不发请求",
                    rejected && !missing.IsSupported && missing.ApiKey.Length == 0 && local.RequestCount == 0, "");
                var windows = adapter.Query(complete, utc);
                check("绑定专用密钥的余额地址只使用其配套凭据",
                    local.RequestCount == 1 && local.LastAuthorization == "Bearer fixture-only"
                    && windows.Length == 1 && windows[0].Remaining == 12, "");
            }
            string unknownMeta = "{\"usage_script\":{\"enabled\":true,\"code\":\"return 1\"}}";
            check("未识别的自定义脚本明确禁用而不是猜额度",
                CcSwitchQuotaSource.ParseProvider("x", "claude", "Unknown", claudeKimi, unknownMeta, false, 2).Protocol == QuotaProtocol.Unsupported, "");
            check("未启用额度查询的来源不会进入可选列表",
                CcSwitchQuotaSource.ParseProvider("off", "claude", "Off", claudeKimi, "{}", false, 3) == null, "");
            check("含下划线的未知应用类型被单行跳过而不是产生空身份",
                CcSwitchQuotaSource.ParseProvider("bad", "unknown_app", "Bad", claudeKimi, kimiMeta, false, 4) == null, "");
            QuotaSourceInfo noScript = CcSwitchQuotaSource.ParseProvider("empty", "claude", "Empty", "{}",
                "{\"usage_script\":{\"enabled\":true}}", false, 5);
            check("没有脚本或套餐标识时使用通用未识别提示",
                noScript != null && noScript.UnsupportedReason == "无法识别额度查询方式", "");

            string kimiJson = "{\"limits\":[{\"detail\":{\"limit\":\"100\",\"remaining\":25,\"resetTime\":1800000000000}}],\"usage\":{\"limit\":500,\"remaining\":\"200\",\"resetTime\":\"2027-01-10T00:00:00.611831Z\"}}";
            QuotaSnapshot[] kimiItems = CcSwitchQuotaSource.ParseKimi(kimi, kimiJson, utc);
            check("Kimi 五小时和每周窗口解析为同一来源的两个窗口",
                kimiItems.Length == 2 && kimiItems[0].SourceId == kimiItems[1].SourceId
                && kimiItems[0].RemainingPercent == 25 && kimiItems[1].RemainingPercent == 40, "");
            DateTime expectedKimiReset = new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc).AddTicks(6118310);
            check("Kimi 六位小数 ISO 重置时间不会再被误判成数值零",
                kimiItems.Length == 2 && kimiItems[1].ResetAtUtc == expectedKimiReset
                && kimiItems[1].CountdownText(utc) != "重置时间未提供", "");
            string oldMainZone = Settings.MainTzId;
            bool oldFollowSystem = Settings.MainTzFollowSystem;
            try
            {
                Settings.MainTzFollowSystem = false;
                Settings.MainTzId = "China Standard Time";
                MainClock.ResetForTest();
                using (QuotaService demo = new QuotaService(true))
                {
                    string expectedUpdate = "演示数据 · 更新于 " + MainClock.ConvertFromUtc(demo.LastSuccessUtc)
                        .ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    check("额度重置时间与更新时间都按第一时区而非系统时区显示",
                        kimiItems[1].ResetTimeText(utc) == "2027/01/10 08:00 重置"
                        && demo.StatusText == expectedUpdate, demo.StatusText);
                }
            }
            finally
            {
                Settings.MainTzId = oldMainZone;
                Settings.MainTzFollowSystem = oldFollowSystem;
                MainClock.ResetForTest();
            }
            // F2 回归：不带时区的重置时间按主时区墙钟理解，而不是系统时区；带 Z 的保持原行为。
            string oldResetZone = Settings.MainTzId;
            bool oldResetFollow = Settings.MainTzFollowSystem;
            try
            {
                // 系统时区与候选主时区同偏移时换另一个固定偏移时区，保证口径确实来自主时区。
                string resetZone = "China Standard Time";
                try
                {
                    TimeZoneInfo candidate = TimeZoneInfo.FindSystemTimeZoneById(resetZone);
                    if (candidate.GetUtcOffset(DateTime.UtcNow) == TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow))
                        resetZone = "India Standard Time";
                }
                catch { }
                Settings.MainTzFollowSystem = false;
                Settings.MainTzId = resetZone;
                MainClock.ResetForTest();
                string wallJson = "{\"limits\":[{\"detail\":{\"limit\":\"100\",\"remaining\":25,\"resetTime\":\"2027-01-10T08:00:00\"}}]}";
                QuotaSnapshot[] wall = CcSwitchQuotaSource.ParseKimi(kimi, wallJson, utc);
                DateTime expectedWallUtc = resetZone == "China Standard Time"
                    ? new DateTime(2027, 1, 10, 0, 0, 0, DateTimeKind.Utc)
                    : new DateTime(2027, 1, 10, 2, 30, 0, DateTimeKind.Utc);
                check("不带时区的重置时间按主时区墙钟换算且与界面展示一致",
                    wall.Length == 1 && wall[0].ResetAtUtc == expectedWallUtc
                    && wall[0].ResetTimeText(utc) == "2027/01/10 08:00 重置",
                    resetZone + " -> " + wall[0].ResetAtUtc.ToString("O", CultureInfo.InvariantCulture));
                QuotaSnapshot[] zulu = CcSwitchQuotaSource.ParseKimi(kimi,
                    wallJson.Replace("resetTime\":\"2027-01-10T08:00:00", "resetTime\":\"2027-01-10T08:00:00Z"), utc);
                check("带 Z 的重置时间仍按 UTC 直读",
                    zulu.Length == 1 && zulu[0].ResetAtUtc == new DateTime(2027, 1, 10, 8, 0, 0, DateTimeKind.Utc), "");
            }
            finally
            {
                Settings.MainTzId = oldResetZone;
                Settings.MainTzFollowSystem = oldResetFollow;
                MainClock.ResetForTest();
            }
            QuotaSnapshot[] invalidKimi = CcSwitchQuotaSource.ParseKimi(kimi,
                kimiJson.Replace("\"remaining\":25", "\"remaining\":\"unknown\"")
                    .Replace("2027-01-10T00:00:00.611831Z", "not-a-time"), utc);
            check("非数字额度和非法重置文本保持未知而不是伪造零值",
                invalidKimi.Length == 1 && invalidKimi[0].WindowName == "每周"
                && invalidKimi[0].ResetAtUtc == DateTime.MinValue, "");

            string miniJson = "{\"base_resp\":{\"status_code\":0},\"model_remains\":[{\"model_name\":\"video\",\"current_interval_remaining_percent\":1},{\"model_name\":\"general\",\"current_interval_remaining_percent\":37,\"end_time\":1800000000000,\"current_weekly_status\":1,\"current_weekly_remaining_percent\":\"62\",\"weekly_end_time\":1800000000000}]}";
            QuotaSnapshot[] miniItems = CcSwitchQuotaSource.ParseMiniMax(kimi, miniJson, utc);
            check("MiniMax 只取 general 并解析五小时和激活的周窗口",
                miniItems.Length == 2 && miniItems[0].RemainingPercent == 37 && miniItems[1].RemainingPercent == 62, "");
            string noWeekly = miniJson.Replace("current_weekly_status\":1", "current_weekly_status\":3");
            check("MiniMax 未激活周额度不会误显示",
                CcSwitchQuotaSource.ParseMiniMax(kimi, noWeekly, utc).Length == 1, "");

            string zhipuPlanJson = "{\"success\":true,\"data\":{\"limits\":[{\"type\":\"TOKENS_LIMIT\",\"unit\":6,\"percentage\":60,\"nextResetTime\":1800000000000},{\"type\":\"TOKENS_LIMIT\",\"unit\":3,\"percentage\":25,\"nextResetTime\":1800000050000}]}}";
            QuotaSnapshot[] zhipuItems = CcSwitchQuotaSource.ParseZhipuPlan(zhipu, zhipuPlanJson, utc);
            check("智谱已用百分比转为剩余量并按 unit 区分窗口",
                zhipuItems.Length == 2 && zhipuItems[0].WindowName == "5 小时" && zhipuItems[0].RemainingPercent == 75
                && zhipuItems[1].WindowName == "每周" && zhipuItems[1].RemainingPercent == 40, "");
            string missingFiveHour = zhipuPlanJson.Replace("\"percentage\":25", "\"percentage\":\"invalid\"");
            QuotaSnapshot[] onlyWeekly = CcSwitchQuotaSource.ParseZhipuPlan(zhipu, missingFiveHour, utc);
            string invalidPlanError = "";
            try { CcSwitchQuotaSource.ParseZhipuPlan(zhipu, missingFiveHour.Replace("\"percentage\":60", "\"unexpected\":60"), utc); }
            catch (Exception ex) { invalidPlanError = QuotaService.SafeError(ex); }
            check("智谱缺失或非法百分比拼不过校验且不会伪造百分之百剩余",
                onlyWeekly.Length == 1 && onlyWeekly[0].WindowName == "每周" && onlyWeekly[0].RemainingPercent == 40
                && invalidPlanError.IndexOf("未返回可展示", StringComparison.Ordinal) >= 0, invalidPlanError);

            List<string> zhipuPaths = new List<string>();
            QuotaSnapshot[] fallback = CcSwitchQuotaSource.QueryZhipu(zhipu, utc,
                delegate(Uri url, string key, bool raw)
                {
                    if (!raw || key != "native-dummy") throw new QuotaQueryException("鉴权请求头错误");
                    zhipuPaths.Add(url.AbsolutePath);
                    return zhipuPaths.Count == 1
                        ? "{\"success\":false,\"code\":500,\"msg\":\"当前用户不存在coding plan\"}"
                        : "{\"success\":true,\"data\":{\"balance\":20,\"availableBalance\":14.68}}";
                });
            check("智谱明确无套餐时按 CC Switch 路径回退人民币可用余额",
                zhipuPaths.Count == 2 && zhipuPaths[0] == "/api/monitor/usage/quota/limit"
                && zhipuPaths[1] == "/api/biz/account/query-customer-account-report"
                && fallback.Length == 1 && fallback[0].Remaining == 14.68 && fallback[0].Unit == "CNY", "");
            int otherErrorRequests = 0;
            string planError = "";
            try
            {
                CcSwitchQuotaSource.QueryZhipu(zhipu, utc, delegate(Uri url, string key, bool raw)
                {
                    otherErrorRequests++;
                    return "{\"success\":false,\"code\":500,\"msg\":\"private-error\"}";
                });
            }
            catch (Exception ex) { planError = QuotaService.SafeError(ex); }
            check("智谱其他业务错误不会误触发余额回退或回显正文",
                otherErrorRequests == 1 && planError.IndexOf("500", StringComparison.Ordinal) >= 0
                && planError.IndexOf("private-error", StringComparison.Ordinal) < 0, "");

            QuotaSnapshot[] balances = CcSwitchQuotaSource.ParseZhipuBalance(kimi, "{\"balance\":12.34}", utc, false);
            check("国际站余额保留 USD 单位且不虚构周期百分比",
                balances.Length == 1 && balances[0].Remaining == 12.34 && balances[0].Unit == "USD"
                && !balances[0].RemainingPercent.HasValue, "");
            string balanceError = "";
            try { CcSwitchQuotaSource.ParseZhipuBalance(kimi, "{\"success\":false,\"code\":500,\"msg\":\"redacted\"}", utc, false); }
            catch (Exception ex) { balanceError = QuotaService.SafeError(ex); }
            check("余额业务失败只显示业务码且不回显原始消息",
                balanceError.IndexOf("500", StringComparison.Ordinal) >= 0 && balanceError.IndexOf("redacted", StringComparison.Ordinal) < 0, "");
            QuotaSnapshot noReset = new QuotaSnapshot("n", "N", "套餐", "每周", QuotaEntryKind.QuotaWindow,
                20, 100, "%", DateTime.MinValue, utc, false);
            check("周期额度缺少重置时间不会误标成账户余额",
                noReset.CountdownText(utc) == "重置时间未提供"
                && noReset.ResetTimeText(utc) == "重置时间未提供", "");
            QuotaSnapshot pastReset = new QuotaSnapshot("p", "P", "套餐", "每周", QuotaEntryKind.QuotaWindow,
                20, 100, "%", utc.AddMinutes(-1), utc, false);
            check("已过去的重置时间保留真实日期并明确等待重置",
                pastReset.ResetTimeText(utc).EndsWith("（等待重置）", StringComparison.Ordinal), "");
        }

        private static void FailureIsolationTests(Action<string, bool, string> check)
        {
            FakeQuotaSource fake = new FakeQuotaSource();
            QuotaSourceInfo[] selected = fake.GetSources();
            bool anySuccess;
            QuotaSourceResult[] first = QuotaService.QueryAll(fake, selected, new QuotaSourceResult[0], out anySuccess);
            check("同一订阅多个窗口只占一个订阅行",
                anySuccess && first.Length == 2 && first[0].Items.Length == 2 && first[1].Items.Length == 1, "");
            fake.WrongIdentityA = true;
            QuotaSourceResult[] mismatched = QuotaService.QueryAll(fake, selected, first, out anySuccess);
            check("查询结果携带其他实例 ID 时拒绝混入并保留该实例旧值",
                anySuccess && mismatched[0].Error.IndexOf("实例标识不一致", StringComparison.Ordinal) >= 0
                && mismatched[0].Items.Length == 2 && mismatched[0].Items[0].IsStale
                && mismatched[0].Items[0].ProviderInstanceId == ProviderInstanceIdentity.ForDemo("a")
                && !mismatched[1].Items[0].IsStale && !first[0].Items[0].IsStale, "");
            fake.WrongIdentityA = false;
            fake.FailA = true;
            QuotaSourceResult[] second = QuotaService.QueryAll(fake, selected, first, out anySuccess);
            check("单来源失败保留该来源旧值并标陈旧",
                second[0].Items.Length == 2 && second[0].Items[0].IsStale && !first[0].Items[0].IsStale
                && !ReferenceEquals(first[0].Items, second[0].Items)
                && second[0].Error.IndexOf("401", StringComparison.Ordinal) >= 0, "");
            check("单来源失败不影响其他来源更新和整体成功状态",
                anySuccess && !second[1].Items[0].IsStale && second[1].Error.Length == 0, "");
            string safe = QuotaService.SafeError(new Exception("raw-url-and-secret"));
            check("未知异常只显示安全摘要而不泄漏原始消息", safe.IndexOf("secret", StringComparison.OrdinalIgnoreCase) < 0, "");
            int notified = 0;
            using (QuotaService events = new QuotaService(fake, false))
            {
                events.Changed += delegate { throw new InvalidOperationException("subscriber gone"); };
                events.Changed += delegate { notified++; };
                events.Refresh();
                check("单个额度通知订阅者异常不会阻断后续 UI 通知", notified >= 1, "");
            }

            string[] oldIds = Settings.QuotaProviderInstanceIds;
            bool oldSaved = Settings.QuotaProviderSelectionSaved;
            try
            {
                Settings.QuotaProviderInstanceIds = new string[0];
                Settings.QuotaProviderSelectionSaved = false;
                QuotaService service = new QuotaService(fake, false);
                string discoveryError;
                service.GetAvailableSources(out discoveryError);
                bool waiting = service.StatusText.IndexOf("已选 2 个订阅", StringComparison.Ordinal) >= 0
                    && service.StatusText.IndexOf("等待首次查询", StringComparison.Ordinal) >= 0;
                Settings.QuotaProviderSelectionSaved = true;
                check("首次查询与显式空选择在状态文案中明确区分",
                    waiting && service.StatusText.IndexOf("未选择订阅", StringComparison.Ordinal) >= 0, "");
            }
            finally
            {
                Settings.QuotaProviderInstanceIds = oldIds;
                Settings.QuotaProviderSelectionSaved = oldSaved;
            }
        }

        private static void ConfigurationLifecycleTests(Action<string, bool, string> check)
        {
            MutableQuotaSource source = new MutableQuotaSource();
            source.Current = ConfigSource("old-key", "显示名 A", 0);
            bool anySuccess;
            QuotaSourceResult[] first = QuotaService.QueryAll(source, source.GetSources(), new QuotaSourceResult[0], out anySuccess);
            QuotaSourceInfo renamed = ConfigSource("old-key", "改名并调整排序", 99);
            check("显示名和排序变化不改变查询配置版本",
                first.Length == 1 && first[0].Items.Length == 1
                && renamed.ConfigRevision == source.Current.ConfigRevision, "");

            source.Current = ConfigSource("new-key", "同名订阅", 0);
            source.Failure = new QuotaQueryException("鉴权失败（HTTP 401）");
            QuotaSourceResult[] changed = QuotaService.QueryAll(source, source.GetSources(), first, out anySuccess);
            check("换 Key 后查询失败不复用旧配置快照",
                changed.Length == 1 && changed[0].Items.Length == 0
                && changed[0].ConfigRevision != first[0].ConfigRevision && !anySuccess, "");
            source.Current = ConfigSource("old-key", "同名订阅", 0);
            source.Current = new QuotaSourceInfo(source.Current.Id, source.Current.Name, true, 0,
                QuotaProtocol.Kimi, "https://other.example.com", "old-key", "");
            QuotaSourceResult[] changedUrl = QuotaService.QueryAll(source, source.GetSources(), first, out anySuccess);
            check("换 Base URL 同样隔离旧配置缓存",
                changedUrl.Length == 1 && changedUrl[0].Items.Length == 0
                && changedUrl[0].ConfigRevision != first[0].ConfigRevision, "");

            DiscoveryFailureQuotaSource discovery = new DiscoveryFailureQuotaSource();
            using (QuotaService service = new QuotaService(discovery, false))
            {
                service.Refresh();
                DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                while (service.IsRefreshing && DateTime.UtcNow < deadline) Thread.Sleep(20);
                QuotaSourceResult[] delivered = service.Rows;
                discovery.Failure = new QuotaQueryException("数据库暂不可用");
                service.Refresh();
                deadline = DateTime.UtcNow.AddSeconds(3);
                while (service.IsRefreshing && DateTime.UtcNow < deadline) Thread.Sleep(20);
                QuotaSourceResult[] stale = service.Rows;
                check("发现失败只修改陈旧副本且不改写已交付给 UI 的旧快照",
                    delivered.Length == 1 && stale.Length == 1
                    && !delivered[0].Items[0].IsStale && stale[0].Items[0].IsStale
                    && !ReferenceEquals(delivered[0].Items, stale[0].Items), "");
            }

            using (BlockingQuotaSource blocking = new BlockingQuotaSource())
            {
                blocking.IncludeSecond = true;
                QuotaService service = new QuotaService(blocking, false);
                try
                {
                    service.Refresh();
                    bool entered = blocking.Entered.Wait(3000);
                    service.Invalidate();
                    service.Refresh(); // 旧 Worker 尚未退出，此次刷新必须被单航班守卫拒绝。
                    Thread.Sleep(120);
                    int beforeRelease = blocking.QueryCount;
                    bool stayedBusy = service.IsRefreshing;
                    blocking.Release.Set();
                    bool returned = blocking.QueryReturned.Wait(3000);
                    Thread.Sleep(120);
                    check("停用或选择变化作废旧操作后在途结果不能提交，也不查询下一来源",
                        entered && returned && beforeRelease == 1 && stayedBusy && blocking.QueryCount == 1
                        && service.Rows.Length == 0 && !service.IsRefreshing, "");
                }
                finally { blocking.Release.Set(); service.Dispose(); }
            }

            using (BlockingQuotaSource blocking = new BlockingQuotaSource())
            {
                blocking.IncludeSecond = true;
                QuotaService service = new QuotaService(blocking, false);
                try
                {
                    service.Refresh();
                    bool entered = blocking.Entered.Wait(3000);
                    blocking.IncludeSecond = false;
                    service.RestartRefresh();
                    Thread.Sleep(120);
                    int beforeRelease = blocking.QueryCount;
                    blocking.Release.Set();
                    DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                    while ((blocking.QueryCount < 2 || service.IsRefreshing) && DateTime.UtcNow < deadline) Thread.Sleep(20);
                    check("勾选变化先等待旧请求退出再串行刷新且不提交旧操作",
                        entered && beforeRelease == 1 && blocking.QueryCount == 2
                        && !service.IsRefreshing && service.Rows.Length == 1
                        && service.Rows[0].Items.Length == 1 && !service.Rows[0].Items[0].IsStale, "");
                }
                finally { blocking.Release.Set(); service.Dispose(); }
            }

            using (BlockingQuotaSource blocking = new BlockingQuotaSource())
            using (QuotaService service = new QuotaService(blocking, false))
            {
                blocking.IncludeSecond = true;
                service.Refresh();
                bool entered = blocking.Entered.Wait(3000);
                service.Dispose();
                blocking.Release.Set();
                bool returned = blocking.QueryReturned.Wait(3000);
                bool queriedSecond = SpinWait.SpinUntil(() => blocking.QueryCount > 1, 250);
                check("释放额度服务后队列中的第二个来源不会发起查询",
                    entered && returned && !queriedSecond && service.Rows.Length == 0, "");
            }

            using (BlockingQuotaSource blocking = new BlockingQuotaSource())
            {
                QuotaService service = new QuotaService(blocking, false);
                try
                {
                    service.Refresh();
                    bool entered = blocking.Entered.Wait(3000);
                    blocking.Current = ConfigSource("changed-during-query", "同名订阅", 0);
                    blocking.Release.Set();
                    bool returned = blocking.QueryReturned.Wait(3000);
                    DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                    while (service.IsRefreshing && DateTime.UtcNow < deadline) Thread.Sleep(20);
                    check("网络期间配置版本变化会丢弃整批结果并等待重新查询",
                        entered && returned && !service.IsRefreshing && service.Rows.Length == 0
                        && service.StatusText.IndexOf("配置已变化", StringComparison.Ordinal) >= 0, service.StatusText);
                }
                finally { blocking.Release.Set(); service.Dispose(); }
            }
        }

        private static void OverlayLifecycleTests(Action<string, bool, string> check)
        {
            DesktopOverlayForm companion = new DesktopOverlayForm(DesktopOverlayLayout.CompanionOnly, null);
            FieldInfo renderSurfaceField = typeof(DesktopOverlayForm).GetField("_renderSurface",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo layeredSurfaceField = typeof(DesktopOverlayForm).GetField("_layeredSurface",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo artField = typeof(DesktopOverlayForm).GetField("_art",
                BindingFlags.Instance | BindingFlags.NonPublic);
            CompanionArt companionArt = (CompanionArt)artField.GetValue(companion);
            MethodInfo renderMethod = typeof(DesktopOverlayForm).GetMethod("Render",
                BindingFlags.Instance | BindingFlags.NonPublic);
            bool oldPositionSaved = Settings.OverlayPositionSaved;
            int oldX = Settings.OverlayX, oldY = Settings.OverlayY;
            try
            {
                check("人物单开加载角色资源且不要求额度服务",
                    companion.CompanionResourcesLoaded && companion.OverlayLayout == DesktopOverlayLayout.CompanionOnly, "");
                Settings.OverlayPositionSaved = false;
                Settings.OverlayX = Settings.OverlayY = -1;
                companion.Location = Point.Empty;
                companion.ApplySettings();
                Rectangle work = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                check("清除保存位置后应用设置立即回到主屏右下工作区",
                    companion.Location != Point.Empty && work.Contains(companion.Bounds)
                    && companion.Right <= work.Right && companion.Bottom <= work.Bottom, companion.Bounds.ToString());

                companion.Show();
                companion.Hide(); // 保留已创建句柄，但测试不持续显示或推进动画。
                Bitmap initialSurface = (Bitmap)renderSurfaceField.GetValue(companion);
                object initialLayered = layeredSurfaceField.GetValue(companion);
                FieldInfo memoryField = initialLayered.GetType().GetField("_memory",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                FieldInfo nativeBitmapField = initialLayered.GetType().GetField("_nativeBitmap",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                IntPtr initialMemory = (IntPtr)memoryField.GetValue(initialLayered);
                IntPtr initialNativeBitmap = (IntPtr)nativeBitmapField.GetValue(initialLayered);
                for (int frame = 0; frame < 12; frame++) renderMethod.Invoke(companion, null);
                Bitmap repeatedSurface = (Bitmap)renderSurfaceField.GetValue(companion);
                object repeatedLayered = layeredSurfaceField.GetValue(companion);
                check("同尺寸连续动画重绘复用窗口位图与原生DIB画布",
                    initialSurface != null && ReferenceEquals(initialSurface, repeatedSurface)
                    && ReferenceEquals(initialLayered, repeatedLayered)
                    && initialMemory != IntPtr.Zero && initialNativeBitmap != IntPtr.Zero
                    && initialMemory == (IntPtr)memoryField.GetValue(repeatedLayered)
                    && initialNativeBitmap == (IntPtr)nativeBitmapField.GetValue(repeatedLayered)
                    && repeatedSurface.Width == companion.Width && repeatedSurface.Height == companion.Height, "");
                companion.Size = new Size(companion.Width + 20, companion.Height + 10);
                renderMethod.Invoke(companion, null);
                Bitmap resizedSurface = (Bitmap)renderSurfaceField.GetValue(companion);
                object resizedLayered = layeredSurfaceField.GetValue(companion);
                check("窗口尺寸变化时替换托管与原生复用画布并匹配新尺寸",
                    resizedSurface != null && !ReferenceEquals(initialSurface, resizedSurface)
                    && resizedLayered != null && !ReferenceEquals(initialLayered, resizedLayered)
                    && (IntPtr)memoryField.GetValue(initialLayered) == IntPtr.Zero
                    && (IntPtr)nativeBitmapField.GetValue(initialLayered) == IntPtr.Zero
                    && resizedSurface.Width == companion.Width && resizedSurface.Height == companion.Height, "");

                companion.Location = new Point(work.Right + 500, work.Bottom + 500);
                typeof(DesktopOverlayForm).GetMethod("SavePosition", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(companion, null);
                check("越界拖动保存时窗口本身也立即钳回工作区",
                    companion.Left >= work.Left && companion.Top >= work.Top
                    && companion.Right <= work.Right && companion.Bottom <= work.Bottom, companion.Bounds.ToString());

                FieldInfo playbackField = typeof(DesktopOverlayForm).GetField("_playback", BindingFlags.Instance | BindingFlags.NonPublic);
                CompanionPlayback playback = (CompanionPlayback)playbackField.GetValue(companion);
                playback.Reset(DateTime.UtcNow.Ticks);
                Rectangle avatar = (Rectangle)typeof(DesktopOverlayForm).GetField("_avatarRect", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(companion);
                int calendarRequests = 0;
                companion.OpenCalendarRequested += delegate { calendarRequests++; };
                MethodInfo mouseUp = typeof(DesktopOverlayForm).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic);
                Point head = new Point(avatar.X + avatar.Width / 2, avatar.Y + Math.Max(1, avatar.Height / 5));
                object[] click = { new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, head.X, head.Y, 0) };
                mouseUp.Invoke(companion, click);
                bool firstWaits = playback.Action == CompanionAction.Idle
                    && (bool)typeof(DesktopOverlayForm).GetField("_togglePending", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(companion);
                mouseUp.Invoke(companion, click);
                check("人物双击只打开日历且第一击不会提前摸头或随机互动",
                    firstWaits && calendarRequests == 1 && playback.Action == CompanionAction.Calendar, playback.Action.ToString());

                playback.PlayOnce(CompanionAction.Sit, DateTime.UtcNow.Ticks);
                typeof(DesktopOverlayForm).GetMethod("PlayInteraction", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(companion, null);
                check("点击身体可立即接替待机小动作", playback.Action == CompanionAction.Happy, playback.Action.ToString());

                // 小动作已经到点时，收尾的这次定时器回调就要接上下一动作。
                var advance = typeof(DesktopOverlayForm).GetMethod("AdvanceAnimation",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                playback.PlayOnce(CompanionAction.Lean, DateTime.UtcNow.AddMinutes(3).Ticks);
                for (int i = 0; i < 24; i++)
                    advance.Invoke(companion, new object[] { new DateTime(playback.NextAtUtcTicks, DateTimeKind.Utc) });
                check("已到点的晃脚直接接上侧靠，收尾不插入待机帧",
                    playback.Action == CompanionAction.Sit && playback.FrameIndex == 0, playback.Action.ToString());
            }
            finally
            {
                Settings.OverlayPositionSaved = oldPositionSaved;
                Settings.OverlayX = oldX; Settings.OverlayY = oldY;
                companion.Dispose();
            }
            check("悬浮窗直接 Dispose 同步销毁画布、人物帧和全部共享资源",
                renderSurfaceField.GetValue(companion) == null && layeredSurfaceField.GetValue(companion) == null
                && typeof(CompanionArt).GetField("_frames", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(companionArt) == null, "");

            using (var demo = new QuotaService(true))
            using (var combined = new DesktopOverlayForm(DesktopOverlayLayout.Combined, demo))
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                Type overlay = typeof(DesktopOverlayForm);
                var playing = (CompanionPlayback)overlay.GetField("_playback", flags).GetValue(combined);
                combined.NotifyReminder();
                long due = playing.NextAtUtcTicks;
                overlay.GetField("_wasRefreshing", flags).SetValue(combined, true);
                overlay.GetMethod("ServiceChangedOnUi", flags).Invoke(combined, null);
                check("额度刷新成功反馈不会抢占提醒动画和提示",
                    demo.Rows.Length > 0 && playing.Action == CompanionAction.Reminder
                    && playing.NextAtUtcTicks == due && (bool)overlay.GetProperty("HasCareMessage", flags).GetValue(combined, null), "");
            }

            int oldMinutes = Settings.QuotaRefreshMinutes;
            FakeQuotaSource fake = new FakeQuotaSource();
            QuotaService service = new QuotaService(fake, false);
            DesktopOverlayForm quota = new DesktopOverlayForm(DesktopOverlayLayout.QuotaOnly, service);
            try
            {
                check("额度单开不加载角色帧且窗体不擅自拥有服务生命周期",
                    !quota.CompanionResourcesLoaded && quota.OverlayLayout == DesktopOverlayLayout.QuotaOnly, "");
                Settings.QuotaRefreshMinutes = 60;
                quota.ApplySettings(); // 记录本窗体已经应用的间隔。
                service.ResetSchedule(); // 模拟一次刷新刚完成后的下一次计划。
                DateTime scheduled = service.NextRefreshUtc;
                quota.ApplySettings();
                service.MaybeRefresh();
                check("无关设置变更不推迟计划也不会触发额外额度查询",
                    fake.QueryCount == 0 && service.NextRefreshUtc == scheduled, "");
                Settings.QuotaRefreshMinutes = 15;
                DateTime beforeChange = DateTime.UtcNow;
                quota.ApplySettings();
                DateTime changed = service.NextRefreshUtc;
                service.MaybeRefresh();
                check("修改间隔后按非预设新值重算下一次刷新",
                    fake.QueryCount == 0 && changed >= beforeChange.AddMinutes(14).AddSeconds(50)
                    && changed <= DateTime.UtcNow.AddMinutes(15).AddSeconds(1), changed.ToString("O"));
            }
            finally
            {
                Settings.QuotaRefreshMinutes = oldMinutes;
                quota.Dispose();
            }
            check("关闭悬浮布局不会绕过主时钟直接释放共享额度服务", !service.IsDisposed, "");
            check("直接 Dispose 悬浮窗也会退订共享额度服务事件",
                typeof(QuotaService).GetField("Changed", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service) == null, "");
            service.Dispose();
        }

        // F1 回归：伙伴与额度同开时，单击人物只触发互动，单击能量条只切换额度面板。
        private static void OverlayClickRegionTests(Action<string, bool, string> check)
        {
            using (var demo = new QuotaService(true))
            using (var combined = new DesktopOverlayForm(DesktopOverlayLayout.Combined, demo))
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                Type overlay = typeof(DesktopOverlayForm);
                var playback = (CompanionPlayback)overlay.GetField("_playback", flags).GetValue(combined);
                // 不显示窗口：点击路由只依赖两个区域矩形，按收起布局的绘制坐标直接注入。
                overlay.GetField("_avatarRect", flags).SetValue(combined, new Rectangle(4, 6, 122, 202));
                overlay.GetField("_summaryRect", flags).SetValue(combined, new Rectangle(122, 38, 160, 130));
                MethodInfo mouseUp = overlay.GetMethod("OnMouseUp", flags);
                MethodInfo resolve = overlay.GetMethod("ResolvePendingClick", flags);

                mouseUp.Invoke(combined, new object[] { new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 160, 60, 0) });
                bool barPending = (bool)overlay.GetField("_togglePending", flags).GetValue(combined)
                    && !(bool)overlay.GetField("_pendingAvatarClick", flags).GetValue(combined);
                resolve.Invoke(combined, null);
                bool expanded = (bool)overlay.GetField("_expanded", flags).GetValue(combined);
                check("单击能量条只展开额度面板且不触发人物互动",
                    barPending && expanded && playback.Action == CompanionAction.Idle, playback.Action.ToString());

                // 头部阈值是头像矩形顶部起 42% 高度；身体单击走互动池并保持面板展开。
                mouseUp.Invoke(combined, new object[] { new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 60, 100, 0) });
                bool avatarPending = (bool)overlay.GetField("_togglePending", flags).GetValue(combined)
                    && (bool)overlay.GetField("_pendingAvatarClick", flags).GetValue(combined)
                    && !(bool)overlay.GetField("_pendingHeadClick", flags).GetValue(combined);
                resolve.Invoke(combined, null);
                check("单击人物身体只播放互动且不收起已展开的额度面板",
                    avatarPending && playback.Action == CompanionAction.Happy && expanded
                    && (bool)overlay.GetField("_expanded", flags).GetValue(combined), playback.Action.ToString());

                // 身体单击留下了"上一次头像点击"时间戳，清掉它以模拟真实间隔之后的另一次单击。
                overlay.GetField("_lastAvatarClickUtc", flags).SetValue(combined, DateTime.MinValue);
                for (int i = 0; playback.IsPlayingOnce && i < 64; i++) playback.Advance(playback.NextAtUtcTicks);
                mouseUp.Invoke(combined, new object[] { new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 65, 30, 0) });
                resolve.Invoke(combined, null);
                check("单击头部摸头且同样不切换额度面板展开状态",
                    playback.Action == CompanionAction.Pet
                    && (bool)overlay.GetField("_expanded", flags).GetValue(combined), playback.Action.ToString());
            }
        }

        // F3 回归：外来置顶窗口盖住悬浮窗后，节拍自愈应把悬浮窗抬回上层。
        private static void OverlayTopmostRepairTests(Action<string, bool, string> check)
        {
            using (var demo = new QuotaService(true))
            using (var overlay = new DesktopOverlayForm(DesktopOverlayLayout.QuotaOnly, demo))
            {
                overlay.Show(); // NOACTIVATE 分层窗口，测试结束立即隐藏。
                IntPtr blocker = CreateTopmostTestWindow(new Rectangle(
                    overlay.Left + 8, overlay.Top + 8, Math.Min(96, overlay.Width), Math.Min(64, overlay.Height)));
                try
                {
                    bool covered = ZOrderContainsWindowAbove(overlay.Handle, blocker);
                    typeof(DesktopOverlayForm).GetMethod("Tick", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(overlay, null);
                    bool repaired = !ZOrderContainsWindowAbove(overlay.Handle, blocker);
                    check("外来置顶窗口盖住悬浮窗时节拍自愈恢复层级顺序", covered && repaired, covered + "/" + repaired);
                }
                finally
                {
                    if (blocker != IntPtr.Zero) DestroyWindow(blocker);
                    overlay.Hide();
                }
            }
        }

        // 原生素窗模拟其他应用的置顶窗口。本进程的 WinForms 窗口（时钟、月历面板、桌面
        // 组件）在自愈检查里被视作自己人、不会触发抬升，因此这里的假窗口不能经过
        // WinForms 创建，否则它自己就会挡住自愈路径。
        private static IntPtr CreateTopmostTestWindow(Rectangle bounds)
        {
            const int WS_POPUP = unchecked((int)0x80000000), WS_VISIBLE = 0x10000000;
            const int WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000;
            return CreateWindowExW(WS_EX_TOPMOST | WS_EX_NOACTIVATE, "STATIC", "",
                WS_POPUP | WS_VISIBLE, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }

        private static bool ZOrderContainsWindowAbove(IntPtr hwnd, IntPtr target)
        {
            const int GW_HWNDPREV = 3;
            for (int count = 0; count < 256; count++)
            {
                IntPtr above = GetWindow(hwnd, GW_HWNDPREV);
                if (above == IntPtr.Zero) return false;
                if (above == target) return true;
                hwnd = above;
            }
            return false;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int relation);

        private static void SettingsReloadTests(Action<string, bool, string> check)
        {
            Settings.LoadLines(new[] { "CompanionActivity=2" });
            bool lively = Settings.CompanionActivity == 2;
            Settings.ApplyLine("CompanionActivity", "0");
            bool quiet = Settings.CompanionActivity == 0;
            Settings.ApplyLine("CompanionActivity", "3");
            bool invalid = Settings.CompanionActivity == 1;
            Settings.ApplyLine("CompanionActivity", "2");
            Settings.LoadLines(new[]
            {
                "CompanionEnabled=true", "QuotaEnabled=false",
                "QuotaProviderSelectionSaved=true", "QuotaProviderInstanceIds="
            });
            check("人物与额度独立开关重载且显式空选择保持为空",
                Settings.CompanionEnabled && !Settings.QuotaEnabled
                && Settings.QuotaProviderSelectionSaved && Settings.QuotaProviderInstanceIds.Length == 0, "");
            check("伙伴活跃度支持安静和活泼，非法值与旧设置均回退标准",
                lively && quiet && invalid && Settings.CompanionActivity == 1, "");
            Settings.LoadLines(new[] { "CompanionEnabled=false", "QuotaEnabled=true" });
            check("缺失选择与显式空选择是不同状态",
                !Settings.CompanionEnabled && Settings.QuotaEnabled
                && !Settings.QuotaProviderSelectionSaved && Settings.QuotaProviderInstanceIds.Length == 0, "");
            bool defaultRefresh = Settings.QuotaRefreshMinutes == 1;
            Settings.LoadLines(new[] { "QuotaRefreshMinutes=30" });
            bool customRefresh = Settings.QuotaRefreshMinutes == 30;
            Settings.LoadLines(new[] { "QuotaRefreshMinutes=invalid" });
            check("额度刷新默认一分钟且合法自定义频率保留非法值回退默认",
                defaultRefresh && customRefresh && Settings.QuotaRefreshMinutes == 1, "");
            Settings.LoadLines(new[] { "QuotaAssistantEnabled=true", "QuotaX=20", "QuotaY=30" });
            check("旧总开关和旧位置键不会迁移进新功能",
                !Settings.CompanionEnabled && !Settings.QuotaEnabled
                && !Settings.OverlayPositionSaved && Settings.OverlayX == -1 && Settings.OverlayY == -1, "");
            Settings.Load();
        }

        private static QuotaSourceInfo ConfigSource(string key, string name, int sort)
        {
            return new QuotaSourceInfo(ProviderInstanceIdentity.ForDemo("a"), name, true, sort,
                QuotaProtocol.Kimi, "https://example.com", key, "");
        }

        private sealed class SqliteFixture : IDisposable
        {
            private IntPtr _db;

            internal SqliteFixture(string path)
            {
                int state = sqlite3_open(Utf8(path), out _db);
                if (state != 0 || _db == IntPtr.Zero) throw new InvalidOperationException("SQLite fixture open failed: " + state);
            }

            internal void Execute(string sql)
            {
                IntPtr error;
                int state = sqlite3_exec(_db, Utf8(sql), IntPtr.Zero, IntPtr.Zero, out error);
                if (error != IntPtr.Zero) sqlite3_free(error);
                if (state != 0) throw new InvalidOperationException("SQLite fixture SQL failed: " + state);
            }

            internal void InsertProvider(string id, string name, bool current, int sort)
            {
                const string settings = "{\"env\":{\"ANTHROPIC_BASE_URL\":\"https://api.kimi.com/coding\",\"ANTHROPIC_AUTH_TOKEN\":\"dummy\"}}";
                const string meta = "{\"usage_script\":{\"enabled\":true,\"codingPlanProvider\":\"kimi\"}}";
                Execute("INSERT INTO providers VALUES('" + id + "','claude','" + name + "','"
                    + settings + "','" + meta + "'," + (current ? 1 : 0) + "," + sort + ")");
            }

            public void Dispose()
            {
                if (_db == IntPtr.Zero) return;
                sqlite3_close_v2(_db);
                _db = IntPtr.Zero;
            }

            private static byte[] Utf8(string value) { return Encoding.UTF8.GetBytes(value + "\0"); }

            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_open(byte[] path, out IntPtr db);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr error);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern void sqlite3_free(IntPtr value);
            [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
            private static extern int sqlite3_close_v2(IntPtr db);
        }

        private sealed class MixedValidityQuotaSource : IQuotaDataSource
        {
            public QuotaSourceInfo[] GetSources()
            {
                return new[]
                {
                    QuotaSourceInfo.Demo("valid", "正常来源", true, 0),
                    new QuotaSourceInfo("", "异常来源", false, 1,
                        QuotaProtocol.Unsupported, "", "", "无法识别额度查询方式")
                };
            }

            public QuotaSnapshot[] Query(QuotaSourceInfo info, DateTime utcNow)
            {
                return new[] { new QuotaSnapshot(info.Id, info.Name, "套餐", "5 小时", QuotaEntryKind.QuotaWindow,
                    50, 100, "%", utcNow.AddHours(1), utcNow, false) };
            }
        }

        private sealed class MutableQuotaSource : IQuotaDataSource
        {
            internal QuotaSourceInfo Current;
            internal Exception Failure;

            public QuotaSourceInfo[] GetSources() { return new[] { Current }; }

            public QuotaSnapshot[] Query(QuotaSourceInfo info, DateTime utcNow)
            {
                if (Failure != null) throw Failure;
                return new[] { SampleFor(info, 50, utcNow) };
            }

            private static QuotaSnapshot SampleFor(QuotaSourceInfo source, double remaining, DateTime now)
            {
                return new QuotaSnapshot(source.Id, source.Name, "套餐", "5 小时", QuotaEntryKind.QuotaWindow,
                    remaining, 100, "%", now.AddHours(1), now, false);
            }
        }

        private sealed class DiscoveryFailureQuotaSource : IQuotaDataSource
        {
            internal Exception Failure;
            private readonly QuotaSourceInfo _source = ConfigSource("discovery", "A", 0);

            public QuotaSourceInfo[] GetSources()
            {
                if (Failure != null) throw Failure;
                return new[] { _source };
            }

            public QuotaSnapshot[] Query(QuotaSourceInfo info, DateTime utcNow)
            {
                return new[] { new QuotaSnapshot(info.Id, info.Name, "套餐", "5 小时", QuotaEntryKind.QuotaWindow,
                    50, 100, "%", utcNow.AddHours(1), utcNow, false) };
            }
        }

        private sealed class BlockingQuotaSource : IQuotaDataSource, IDisposable
        {
            internal readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
            internal readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
            internal readonly ManualResetEventSlim QueryReturned = new ManualResetEventSlim(false);
            internal QuotaSourceInfo Current = ConfigSource("initial", "A", 0);
            internal volatile bool IncludeSecond;
            internal int QueryCount;

            public QuotaSourceInfo[] GetSources()
            {
                return IncludeSecond ? new[] { Current, QuotaSourceInfo.Demo("b", "B", false, 1) } : new[] { Current };
            }

            public QuotaSnapshot[] Query(QuotaSourceInfo info, DateTime utcNow)
            {
                Interlocked.Increment(ref QueryCount);
                Entered.Set();
                Release.Wait(5000);
                QuotaSnapshot[] result = new[]
                {
                    new QuotaSnapshot(info.Id, info.Name, "套餐", "5 小时", QuotaEntryKind.QuotaWindow,
                        50, 100, "%", utcNow.AddHours(1), utcNow, false)
                };
                QueryReturned.Set();
                return result;
            }

            public void Dispose()
            {
                Release.Set();
                Entered.Dispose(); Release.Dispose(); QueryReturned.Dispose();
            }
        }

        private static void HttpSecurityTests(Action<string, bool, string> check)
        {
            using (TinyHttpServer unauthorized = new TinyHttpServer("HTTP/1.1 401 Unauthorized", "private-response-body"))
            {
                string error = "";
                try { QuotaHttpClient.GetJson(unauthorized.Endpoint, "dummy-api-key"); }
                catch (Exception ex) { error = QuotaService.SafeError(ex); }
                check("HTTP 401 仅显示状态码且不回显正文或凭据",
                    error.IndexOf("401", StringComparison.Ordinal) >= 0
                    && error.IndexOf("private-response-body", StringComparison.Ordinal) < 0
                    && error.IndexOf("dummy-api-key", StringComparison.Ordinal) < 0, "");
            }

            using (TinyHttpServer target = new TinyHttpServer("HTTP/1.1 200 OK", "{\"balance\":1}"))
            using (TinyHttpServer redirect = new TinyHttpServer("HTTP/1.1 302 Found", "", target.Endpoint.ToString()))
            {
                string error = "";
                try { QuotaHttpClient.GetJson(redirect.Endpoint, "redirect-secret"); }
                catch (Exception ex) { error = QuotaService.SafeError(ex); }
                check("重定向不自动跟随因此不会转发 Authorization",
                    error.IndexOf("302", StringComparison.Ordinal) >= 0 && target.RequestCount == 0, "");
            }

            using (TinyHttpServer raw = new TinyHttpServer("HTTP/1.1 200 OK", "{\"success\":true}"))
            using (TinyHttpServer bearer = new TinyHttpServer("HTTP/1.1 200 OK", "{\"success\":true}"))
            {
                QuotaHttpClient.GetJson(raw.Endpoint, "raw-dummy", true);
                QuotaHttpClient.GetJson(bearer.Endpoint, "bearer-dummy");
                check("智谱 Authorization 不加 Bearer 且其他协议保持 Bearer",
                    raw.LastAuthorization == "raw-dummy" && bearer.LastAuthorization == "Bearer bearer-dummy", "");
                check("额度 HTTP 客户端显式启用 TLS 1.2",
                    (ServicePointManager.SecurityProtocol & SecurityProtocolType.Tls12) == SecurityProtocolType.Tls12, "");
            }
        }

        private sealed class FakeQuotaSource : IQuotaDataSource
        {
            internal bool FailA;
            internal bool WrongIdentityA;
            internal int QueryCount;

            public QuotaSourceInfo[] GetSources()
            {
                return new[]
                {
                    QuotaSourceInfo.Demo("a", "A", true, 0),
                    QuotaSourceInfo.Demo("b", "B", false, 1)
                };
            }

            public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow)
            {
                Interlocked.Increment(ref QueryCount);
                if (source.Id == ProviderInstanceIdentity.ForDemo("a") && FailA) throw new QuotaQueryException("鉴权失败（HTTP 401）");
                if (source.Id == ProviderInstanceIdentity.ForDemo("a") && WrongIdentityA)
                    return new[]
                    {
                        new QuotaSnapshot(ProviderInstanceIdentity.ForDemo("other"), source.Name, "套餐", "5 小时",
                            QuotaEntryKind.QuotaWindow, 10, 100, "%", utcNow.AddHours(1), utcNow, false)
                    };
                if (source.Id == ProviderInstanceIdentity.ForDemo("a")) return new[] { SampleFor(source, 30, utcNow), SampleFor(source, 70, utcNow) };
                return new[] { SampleFor(source, 80, utcNow) };
            }

            private static QuotaSnapshot SampleFor(QuotaSourceInfo source, double remaining, DateTime now)
            {
                return new QuotaSnapshot(source.Id, source.Name, "套餐", "5 小时", QuotaEntryKind.QuotaWindow,
                    remaining, 100, "%", now.AddHours(1), now, false);
            }
        }

        private sealed class TinyHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly string _status, _body, _location;
            private readonly Thread _thread;
            internal volatile int RequestCount;
            internal string LastAuthorization { get; private set; }
            internal Uri Endpoint { get; private set; }

            internal TinyHttpServer(string status, string body) : this(status, body, "") { }

            internal TinyHttpServer(string status, string body, string location)
            {
                _status = status;
                _body = body;
                _location = location;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Endpoint = new Uri("http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/");
                _thread = new Thread(Run);
                _thread.IsBackground = true;
                _thread.Start();
            }

            private void Run()
            {
                try
                {
                    using (TcpClient client = _listener.AcceptTcpClient())
                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.ReadTimeout = 3000;
                        StringBuilder headers = new StringBuilder();
                        byte[] one = new byte[1];
                        while (headers.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
                        {
                            int read = stream.Read(one, 0, 1);
                            if (read == 0) return;
                            headers.Append((char)one[0]);
                            if (headers.Length > 16384) return;
                        }
                        foreach (string line in headers.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                                LastAuthorization = line.Substring("Authorization:".Length).Trim();
                        RequestCount++;
                        byte[] body = Encoding.UTF8.GetBytes(_body);
                        string header = _status + "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: "
                            + body.Length + "\r\nConnection: close\r\n"
                            + (_location.Length > 0 ? "Location: " + _location + "\r\n" : "") + "\r\n";
                        byte[] head = Encoding.ASCII.GetBytes(header);
                        stream.Write(head, 0, head.Length);
                        stream.Write(body, 0, body.Length);
                    }
                }
                catch { }
            }

            public void Dispose()
            {
                try { _listener.Stop(); } catch { }
                _thread.Join(1000);
            }
        }

        private static void CompanionAnimations(Action<string, bool, string> check)
        {
            int[] expected = { 6, 6, 6, 4, 4, 9, 9, 9, 8, 9, 7, 9, 7, 8,
                10, 10, 9, 8, 8, 10, 8, 8, 8, 8, 12, 10 };
            using (CompanionArt art = CompanionArt.Load(""))
            {
                bool complete = CompanionArt.ActionCount == 26 && art.AvailableActionCount == 26
                    && art.LoadedClipCount == 3;
                for (int action = 0; action < CompanionArt.ActionCount; action++)
                {
                    if (!art.IsAvailable((CompanionAction)action))
                    {
                        complete &= action >= expected.Length && art.FrameCount((CompanionAction)action) == 0;
                        continue;
                    }
                    int count = art.FrameCount((CompanionAction)action);
                    complete &= count == expected[action];
                    for (int frame = 0; frame < count; frame++)
                    {
                        Bitmap image = art.Frame((CompanionAction)action, frame);
                        complete &= image.Width == CompanionArt.FrameWidth
                            && image.Height == CompanionArt.FrameHeight
                            && image.GetPixel(0, 0).A == 0
                            && image.GetPixel(image.Width - 1, image.Height - 1).A == 0
                            && art.Duration((CompanionAction)action, frame) >= 50;
                    }
                }
                check("刻豆二十六个内置动作共 210 帧完整，启动时仅三组核心动作常驻", complete, "");
                int idleDuration = 0, workingDuration = 0;
                for (int frame = 0; frame < art.FrameCount(CompanionAction.Idle); frame++)
                    idleDuration += art.Duration(CompanionAction.Idle, frame);
                for (int frame = 0; frame < art.FrameCount(CompanionAction.Working); frame++)
                    workingDuration += art.Duration(CompanionAction.Working, frame);
                check("待机和工作循环缩短长停顿但保留完整眨眼节奏",
                    idleDuration == 1900 && workingDuration == 1660, idleDuration + "/" + workingDuration);

                Rectangle fit = CompanionArt.Fit(new Rectangle(10, 20, 120, 200),
                    CompanionArt.FrameWidth, CompanionArt.FrameHeight);
                check("角色等比缩放且所有画布共用脚底基线",
                    fit.Bottom == 220 && fit.X >= 10 && fit.Right <= 130
                    && Math.Abs(fit.Width / (double)fit.Height -
                        CompanionArt.FrameWidth / (double)CompanionArt.FrameHeight) < 0.01, fit.ToString());

                bool dateFrames = !DesktopOverlayForm.IsCalendarDateFrame(CompanionAction.Calendar, 6)
                    && DesktopOverlayForm.IsCalendarDateFrame(CompanionAction.Calendar, 7)
                    && DesktopOverlayForm.IsCalendarDateFrame(CompanionAction.Calendar, 8)
                    && DesktopOverlayForm.IsCalendarDateFrame(CompanionAction.Calendar, 9)
                    && !DesktopOverlayForm.IsCalendarDateFrame(CompanionAction.Idle, 8)
                    && DesktopOverlayForm.ShouldDrawCalendarDate(false, CompanionAction.Calendar, 8)
                    && !DesktopOverlayForm.ShouldDrawCalendarDate(true, CompanionAction.Calendar, 8);
                int dateInk = 0;
                using (Bitmap dateFrame = new Bitmap(CompanionArt.FrameWidth, CompanionArt.FrameHeight))
                using (Graphics graphics = Graphics.FromImage(dateFrame))
                {
                    graphics.Clear(Color.Transparent);
                    DesktopOverlayForm.DrawCalendarDate(graphics,
                        new Rectangle(0, 0, CompanionArt.FrameWidth, CompanionArt.FrameHeight), 16);
                    graphics.Flush();
                    for (int y = 150; y < 205; y++)
                        for (int x = 100; x < 160; x++) if (dateFrame.GetPixel(x, y).A > 0) dateInk++;
                }
                check("翻日历第 8 至 10 帧按主时钟日期叠字且其他动作不绘制",
                    dateFrames && dateInk > 20, "dateInk=" + dateInk);

                long now = DateTime.UtcNow.Ticks;
                CompanionPlayback playback = new CompanionPlayback(art);
                playback.Sync(true, false, now);
                check("刷新动作优先于待机", playback.Action == CompanionAction.Working, "");
                playback.PlayOnce(CompanionAction.Happy, now);
                playback.Sync(true, false, now);
                bool interacting = playback.Action == CompanionAction.Happy;
                for (int i = 0; playback.IsPlayingOnce && i < 64; i++)
                    playback.Advance(playback.NextAtUtcTicks);
                check("刷新中可以互动，互动结束后继续显示仍在进行的刷新",
                    interacting && playback.Action == CompanionAction.Working, "");
                playback.Sync(false, false, now);
                playback.PlayOnce(CompanionAction.Reminder, now);
                playback.Advance(playback.NextAtUtcTicks);
                long reminderDue = playback.NextAtUtcTicks;
                playback.Sync(true, false, now + 300 * TimeSpan.TicksPerMillisecond);
                playback.Sync(false, true, now + 350 * TimeSpan.TicksPerMillisecond);
                check("后台查询开始和结束均不打断提醒或重置帧时钟",
                    playback.Action == CompanionAction.Reminder && playback.FrameIndex == 1
                    && playback.NextAtUtcTicks == reminderDue, "");
                for (int i = 0; playback.IsPlayingOnce && i < 64; i++)
                    playback.Advance(playback.NextAtUtcTicks);
                check("刷新完成后低额度警告生效", playback.Action == CompanionAction.Warning, "");
                for (int i = 0; i < art.FrameCount(CompanionAction.Warning) - 1; i++)
                {
                    int frame = playback.FrameIndex;
                    long advance = playback.NextAtUtcTicks;
                    playback.Advance(advance - 1);
                    bool waits = playback.FrameIndex == frame;
                    playback.Advance(advance);
                    check("低额度预警第 " + (i + 1) + " 帧严格按自身时长推进", waits && playback.FrameIndex != frame, "");
                }
                int warningLast = playback.FrameIndex;
                long warningRestUntil = playback.NextAtUtcTicks;
                bool warningRedraw = playback.Advance(warningRestUntil - 1);
                check("低额度预警在末帧安静停留且不进行无效重绘",
                    !warningRedraw && playback.Action == CompanionAction.Warning && playback.FrameIndex == warningLast, "");
                warningRedraw = playback.Advance(warningRestUntil);
                check("低额度预警停留约四秒后轻柔重复而不是卡住",
                    warningRedraw && playback.Action == CompanionAction.Warning && playback.FrameIndex == 0
                    && warningRestUntil - now >= TimeSpan.TicksPerSecond * 4, "");
                playback.PlayOnce(CompanionAction.Success, now);
                playback.Sync(false, true, now);
                check("成功反馈完整播放后才会回落警告", playback.Action == CompanionAction.Success, "");
                for (int i = 0; i < art.FrameCount(CompanionAction.Success); i++)
                    playback.Advance(playback.NextAtUtcTicks);
                check("单次动作结束恢复当前额度状态", playback.Action == CompanionAction.Warning
                    && playback.FrameIndex == 0, "");
                playback.Sync(false, false, now);
                check("额度恢复后回到待机动作", playback.Action == CompanionAction.Idle, "");
                playback.Reset(now);
                long idleDue = playback.NextAtUtcTicks;
                long lateTicks = 30 * TimeSpan.TicksPerMillisecond;
                playback.Advance(idleDue + lateTicks);
                check("偶发 UI 延迟不会累积到后续动画帧",
                    playback.FrameIndex == 1 && playback.NextAtUtcTicks ==
                    idleDue + art.Duration(CompanionAction.Idle, 1) * TimeSpan.TicksPerMillisecond, "");

                bool oneShots = true;
                var elapsed = new Dictionary<CompanionAction, long>();
                var petFrames = new List<int>();
                for (int action = 0; action < CompanionArt.ActionCount; action++)
                {
                    CompanionAction candidate = (CompanionAction)action;
                    if (!CompanionPlayback.IsOneShot(candidate)) continue;
                    if (!art.IsAvailable(candidate))
                    {
                        oneShots &= !playback.PlayOnce(candidate, now);
                        continue;
                    }
                    playback.PlayOnce(candidate, now);
                    playback.Sync(false, false, now);
                    oneShots &= playback.Action == candidate && playback.IsPlayingOnce;
                    long tick = now;
                    int steps = 0;
                    while (playback.IsPlayingOnce && steps < 64)
                    {
                        if (candidate == CompanionAction.Pet) petFrames.Add(playback.FrameIndex);
                        oneShots &= playback.CurrentFrame == art.Frame(candidate, playback.FrameIndex);
                        long due = playback.NextAtUtcTicks;
                        oneShots &= due > tick && !playback.Advance(due - 1);
                        playback.Advance(due);
                        tick = due;
                        steps++;
                    }
                    elapsed[candidate] = (tick - now) / TimeSpan.TicksPerMillisecond;
                    oneShots &= playback.Action == CompanionAction.Idle && steps >= art.FrameCount(candidate);
                }
                check("二十一个内置单次动作完整播放，所有动作结束后回到待机", oneShots && elapsed.Count == 21, "");
                check("摸头只往返中间帧且互动时长与试验一致",
                    string.Join(",", petFrames) == "0,1,2,3,4,5,4,3,4,5,4,3,4,5,6,7"
                    && elapsed[CompanionAction.Pet] == 4730 && elapsed[CompanionAction.Happy] == 4920, "");
                check("晃脚与侧靠持续三轮后自然结束",
                    elapsed[CompanionAction.Sit] == 7830 && elapsed[CompanionAction.Lean] == 10050, "");
                check("翻日历、写日程和提醒的动画时长与提示一致",
                    elapsed[CompanionAction.Calendar] == 4000 && elapsed[CompanionAction.Writing] == 5000
                    && elapsed[CompanionAction.Reminder] == 8000, "");

                playback.PlayOnce(CompanionAction.Pet, now);
                for (int i = 0; i < petFrames.Count - 1; i++) playback.Advance(playback.NextAtUtcTicks);
                playback.Advance(playback.NextAtUtcTicks, true);
                bool pending = playback.Action == CompanionAction.Pet && playback.FrameIndex == 6;
                playback.Advance(playback.NextAtUtcTicks, true);
                pending &= playback.Action == CompanionAction.Pet && playback.FrameIndex == 7;
                playback.PlayOnce(CompanionAction.Calendar, playback.NextAtUtcTicks);
                check("单击待确认时延续收势，双击直接切到日历",
                    pending && playback.Action == CompanionAction.Calendar && playback.FrameIndex == 0, "");
                long end = 0;
                for (int i = 0; playback.IsPlayingOnce && i < 64; i++)
                {
                    end = playback.NextAtUtcTicks;
                    playback.Advance(end);
                }
                bool shortEntry = playback.Action == CompanionAction.Idle && playback.FrameIndex == 2
                    && playback.NextAtUtcTicks - end <= 100 * TimeSpan.TicksPerMillisecond;
                playback.Advance(playback.NextAtUtcTicks);
                check("回到内置待机后百毫秒内开始眨眼，跳过重复站姿",
                    shortEntry && playback.FrameIndex == 3, "");
                check("相同的侧靠首尾合并停留不超过六百毫秒",
                    art.Duration(CompanionAction.Lean, 7) + art.Duration(CompanionAction.Lean, 0) <= 600, "");
            }
            using (CompanionArt warmed = CompanionArt.Load(""))
            {
                warmed.Prewarm();
                CompanionPlayback cachedPlayback = new CompanionPlayback(warmed);
                long now = DateTime.UtcNow.Ticks;
                cachedPlayback.PlayOnce(CompanionAction.Happy, now);
                for (int frame = 0; cachedPlayback.IsPlayingOnce && frame < 64; frame++)
                    cachedPlayback.Advance(cachedPlayback.NextAtUtcTicks);
                check("全部动作可后台预热且单次播放结束后保留帧缓存",
                    warmed.LoadedClipCount == CompanionArt.ActionCount
                    && cachedPlayback.Action == CompanionAction.Idle, "");
            }

            ExternalCompanionTests(check);
            OptionalCompanionTests(check);
            NewCompanionActionTests(check);
            NightReminderTests(check);
        }

        private static void ExternalCompanionTests(Action<string, bool, string> check)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ChinaClockCompanion-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                SaveCompanionFrame(Path.Combine(directory, "frames", "idle", "01.png"), true);
                SaveCompanionFrame(Path.Combine(directory, "frames", "warning", "01.png"), false);
                File.WriteAllText(Path.Combine(directory, "manifest.json"),
                    "{\"animations\":{\"idle\":{\"frames\":[\"frames/idle/01.png\"],\"frameDurationsMs\":[321]},"
                    + "\"warning\":{\"frames\":[\"frames/warning/01.png\"],\"frameDurationsMs\":[100]},"
                    + "\"happy\":{\"frames\":[\"../outside.png\"],\"frameDurationsMs\":[100]}}}", Encoding.UTF8);
                using (CompanionArt art = CompanionArt.Load(directory))
                {
                    check("外部资源可只替换 idle 且保留其他内置动作",
                        art.FrameCount(CompanionAction.Idle) == 1 && art.Duration(CompanionAction.Idle, 0) == 321
                        && art.FrameCount(CompanionAction.Love) == 8 && art.ExternalActionCount == 1, "");
                    var custom = new CompanionPlayback(art);
                    custom.PlayOnce(CompanionAction.Love, DateTime.UtcNow.Ticks);
                    long finish = 0;
                    for (int i = 0; custom.IsPlayingOnce && i < 64; i++)
                    {
                        finish = custom.NextAtUtcTicks;
                        custom.Advance(finish);
                    }
                    check("回到自定义待机不跳帧、不改变原时长", custom.Action == CompanionAction.Idle
                        && custom.FrameIndex == 0 && custom.NextAtUtcTicks == finish + 321 * TimeSpan.TicksPerMillisecond, "");
                    check("空图片与目录跳转只回退对应动作并计数",
                        art.ExternalErrorCount == 2 && art.FrameCount(CompanionAction.Warning) == 4
                        && art.FrameCount(CompanionAction.Happy) == 6, "");
                    CompanionArt.EnsureExternalDirectory(directory);
                    check("资源目录自动生成用户可读的替换指引",
                        File.Exists(Path.Combine(directory, "README.txt"))
                        && File.ReadAllText(Path.Combine(directory, "README.txt")).IndexOf("manifest.json", StringComparison.Ordinal) >= 0, "");

                    File.WriteAllText(Path.Combine(directory, "manifest.json"),
                        "{\"animations\":{\"idle\":{\"frames\":[\"frames/idle/01.png\",\"frames/idle/01.png\"],\"frameDurationsMs\":[100,200]}}}");
                    string summary = art.ReloadExternal();
                    check("无需重编译即可重新加载修改后的动作时长和帧数",
                        art.FrameCount(CompanionAction.Idle) == 2 && art.Duration(CompanionAction.Idle, 1) == 200
                        && art.ExternalErrorCount == 0 && summary.IndexOf("1", StringComparison.Ordinal) >= 0, "");
                    SaveCompanionFrame(Path.Combine(directory, "frames", "calendar", "01.png"), true);
                    File.WriteAllText(Path.Combine(directory, "manifest.json"),
                        "{\"animations\":{\"calendar\":{\"frames\":[\"frames/calendar/01.png\"],\"frameDurationsMs\":[100]}}}");
                    art.ReloadExternal();
                    check("外部单帧日历正常加载且不会套用内置日期帧坐标",
                        art.FrameCount(CompanionAction.Calendar) == 1
                        && art.UsesExternalOverride(CompanionAction.Calendar)
                        && !art.UsesExternalOverride(CompanionAction.Idle)
                        && !DesktopOverlayForm.ShouldDrawCalendarDate(true, CompanionAction.Calendar, 0), "");
                    SaveCompanionFrame(Path.Combine(directory, "frames", "happy", "01.png"), false);
                    File.WriteAllText(Path.Combine(directory, "manifest.json"),
                        "{\"animations\":{\"happy\":{\"frames\":[\"frames/happy/01.png\"],\"frameDurationsMs\":[100]}}}");
                    art.ReloadExternal();
                    bool deferred = art.LoadedClipCount == 3 && art.ExternalErrorCount == 0;
                    bool emptyFallback = art.FrameCount(CompanionAction.Happy) == 6
                        && !art.UsesExternalOverride(CompanionAction.Happy) && art.ExternalErrorCount == 1;
                    check("非核心外部动作延迟完整解码，全透明图片首次使用时回退内置",
                        deferred && emptyFallback && art.LoadedClipCount == 4, "");
                    SaveCornerCompanionFrame(Path.Combine(directory, "frames", "happy", "01.png"));
                    art.ReloadExternal();
                    check("非透明角图片同样在按需解码校验后只回退当前动作",
                        art.FrameCount(CompanionAction.Happy) == 6 && !art.UsesExternalOverride(CompanionAction.Happy)
                        && art.IsAvailable(CompanionAction.Idle), "");
                    File.Delete(Path.Combine(directory, "manifest.json"));
                    art.ReloadExternal();
                    check("删除外部清单即可恢复全部内置资源",
                        art.FrameCount(CompanionAction.Idle) == 6 && art.ExternalActionCount == 0 && art.ExternalErrorCount == 0, "");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        private static void OptionalCompanionTests(Action<string, bool, string> check)
        {
            using (CompanionArt art = CompanionArt.Load("", CompanionResourcesWithout("working", "warning", "happy")))
            {
                CompanionPlayback playback = new CompanionPlayback(art);
                long now = DateTime.UtcNow.Ticks;
                bool skipped = !playback.PlayOnce(CompanionAction.Happy, now)
                    && playback.Action == CompanionAction.Idle;
                playback.Sync(true, true, now);
                skipped &= playback.Action == CompanionAction.Idle;
                playback.Sync(false, true, now);
                skipped &= playback.Action == CompanionAction.Idle;
                check("内置可选动作缺图时互动与状态动作跳过且待机不受影响",
                    skipped && art.IsAvailable(CompanionAction.Idle) && !art.IsAvailable(CompanionAction.Happy)
                    && !art.IsAvailable(CompanionAction.Working) && !art.IsAvailable(CompanionAction.Warning)
                    && art.FrameCount(CompanionAction.Happy) == 0, "");
                check("其他可选动作资源完整时仍可正常播放",
                    playback.PlayOnce(CompanionAction.Love, now) && playback.Action == CompanionAction.Love, "");
            }

            bool idleRejected = false;
            try
            {
                using (CompanionArt invalid = CompanionArt.Load("", CompanionResourcesWithout("idle"))) { }
            }
            catch (InvalidOperationException) { idleRejected = true; }
            check("唯一必需的 idle 缺图会拒绝资源包而不是显示空白人物", idleRejected, "");

            string directory = Path.Combine(Path.GetTempPath(), "ChinaClockOptionalCompanion-" + Guid.NewGuid().ToString("N"));
            try
            {
                SaveCompanionFrame(Path.Combine(directory, "frames", "happy", "01.png"), true);
                string manifest = Path.Combine(directory, "manifest.json");
                File.WriteAllText(manifest,
                    "{\"animations\":{\"happy\":{\"frames\":[\"frames/happy/01.png\"],\"frameDurationsMs\":[100]}}}", Encoding.UTF8);
                using (CompanionArt art = CompanionArt.Load(directory, CompanionResourcesWithout("happy")))
                {
                    check("没有内置帧的可选动作可仅由外部图片提供",
                        art.IsAvailable(CompanionAction.Happy) && art.FrameCount(CompanionAction.Happy) == 1
                        && art.ExternalActionCount == 1 && art.ExternalErrorCount == 0, "");
                    File.WriteAllText(manifest, "{\"animations\":{\"happy\":{\"enabled\":false}}}", Encoding.UTF8);
                    string summary = art.ReloadExternal();
                    CompanionPlayback playback = new CompanionPlayback(art);
                    check("enabled false 可主动跳过可选动作且不会阻塞状态机",
                        !art.IsAvailable(CompanionAction.Happy) && art.ExternalSkippedCount == 1
                        && !playback.PlayOnce(CompanionAction.Happy, DateTime.UtcNow.Ticks)
                        && playback.Action == CompanionAction.Idle
                        && summary.IndexOf("跳过", StringComparison.Ordinal) >= 0, "");
                    File.WriteAllText(manifest, "{\"animations\":{\"idle\":{\"enabled\":false}}}", Encoding.UTF8);
                    art.ReloadExternal();
                    check("idle 不允许被外部清单停用", art.IsAvailable(CompanionAction.Idle)
                        && art.ExternalErrorCount == 1, "");
                }
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        private static void NewCompanionActionTests(Action<string, bool, string> check)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ChinaClockNewActions-" + Guid.NewGuid().ToString("N"));
            string[] names = { "drag", "sleep", "reminder", "sit", "lean", "peek" };
            try
            {
                StringBuilder json = new StringBuilder("{\"animations\":{");
                for (int i = 0; i < names.Length; i++)
                {
                    SaveCompanionFrame(Path.Combine(directory, "frames", names[i], "01.png"), true);
                    if (i > 0) json.Append(',');
                    json.Append('"').Append(names[i]).Append("\":{\"frames\":[\"frames/")
                        .Append(names[i]).Append("/01.png\"],\"frameDurationsMs\":[100]}");
                }
                json.Append("}}");
                File.WriteAllText(Path.Combine(directory, "manifest.json"), json.ToString(), Encoding.UTF8);
                using (CompanionArt art = CompanionArt.Load(directory))
                {
                    check("新动作可由外部单帧覆盖且未使用时只有核心三组常驻",
                        CompanionArt.ActionCount == 26 && art.AvailableActionCount == 26
                        && art.LoadedClipCount == 3 && art.ExternalActionCount == 6, "");
                    int resident = art.LoadedClipCount;
                    bool loaded = art.FrameCount(CompanionAction.Peek) == 1
                        && art.LoadedClipCount == resident + 1;
                    art.Release(CompanionAction.Peek);
                    check("非核心动作释放后仍保持可用并可在下次按需重载",
                        loaded && art.LoadedClipCount == resident && art.IsAvailable(CompanionAction.Peek)
                        && art.FrameCount(CompanionAction.Peek) == 1, "");
                    art.Release(CompanionAction.Peek);

                    long now = DateTime.UtcNow.Ticks;
                    CompanionPlayback playback = new CompanionPlayback(art);
                    playback.SetDragging(true, now);
                    bool dragging = playback.Action == CompanionAction.Drag && !playback.IsPlayingOnce;
                    dragging &= playback.PlayOnce(CompanionAction.Reminder, now)
                        && playback.Action == CompanionAction.Drag;
                    playback.SetDragging(false, now);
                    check("拖动持续循环且提醒暂存后在松开时补播",
                        dragging && playback.Action == CompanionAction.Reminder, "");
                    playback.Advance(playback.NextAtUtcTicks);
                    check("单次提醒结束后保留非核心动作缓存并回到待机",
                        playback.Action == CompanionAction.Idle && art.LoadedClipCount == 5, "");

                    playback.SetSleeping(true, now);
                    bool sleeping = playback.Action == CompanionAction.Sleep && !playback.IsPlayingOnce;
                    playback.Sync(true, false, now);
                    sleeping &= playback.Action == CompanionAction.Working;
                    playback.Sync(false, true, now);
                    sleeping &= playback.Action == CompanionAction.Warning;
                    playback.Sync(false, false, now);
                    sleeping &= playback.Action == CompanionAction.Sleep;
                    playback.SetSleeping(false, now);
                    check("睡眠持续循环且刷新与全部低额度优先，醒来后恢复待机",
                        sleeping && playback.Action == CompanionAction.Idle, "");

                    playback.SetDragging(true, now);
                    bool latest = playback.PlayOnce(CompanionAction.Reminder, now)
                        && playback.PlayOnce(CompanionAction.Sit, now);
                    playback.SetDragging(false, now);
                    latest &= playback.Action == CompanionAction.Sit;
                    playback.Reset(now);
                    check("连续暂存只保留最新动作且重置状态但不清空帧缓存",
                        latest && playback.Action == CompanionAction.Idle && art.LoadedClipCount == 7, "");
                }

                DateTime created = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
                CompanionAmbientScheduler scheduler = new CompanionAmbientScheduler(created, 1);
                CompanionAction ambient;
                bool early = scheduler.TryGetAmbient(created.AddSeconds(14),
                    delegate(CompanionAction action) { return true; }, out ambient);
                bool lean = scheduler.TryGetAmbient(created.AddSeconds(15),
                    delegate(CompanionAction action) { return action == CompanionAction.Lean; }, out ambient)
                    && ambient == CompanionAction.Lean;
                scheduler.SetActivity(1, created.AddSeconds(20));
                bool cooling = scheduler.TryGetAmbient(created.AddSeconds(59),
                    delegate(CompanionAction action) { return true; }, out ambient);
                bool sit = scheduler.TryGetAmbient(created.AddSeconds(60),
                    delegate(CompanionAction action) { return action == CompanionAction.Sit; }, out ambient)
                    && ambient == CompanionAction.Sit;
                check("标准档启动十五秒后展示，按可用资源轮播且间隔四十五秒",
                    !early && lean && !cooling && sit, "");
                Func<CompanionAction, bool> all = delegate { return true; };
                scheduler.SetActivity(0, created.AddSeconds(61));
                bool quiet = !scheduler.TryGetAmbient(created.AddSeconds(100), all, out ambient)
                    && scheduler.TryGetAmbient(created.AddSeconds(101), all, out ambient)
                    && !scheduler.TryGetAmbient(created.AddSeconds(220), all, out ambient)
                    && scheduler.TryGetAmbient(created.AddSeconds(221), all, out ambient);
                scheduler.SetActivity(2, created.AddSeconds(222));
                bool lively = scheduler.TryGetAmbient(created.AddSeconds(232), all, out ambient)
                    && !scheduler.TryGetAmbient(created.AddSeconds(261), all, out ambient)
                    && scheduler.TryGetAmbient(created.AddSeconds(262), all, out ambient);
                check("运行中切换安静与活泼档，间隔分别变为两分钟和三十秒", quiet && lively, "");
                scheduler = new CompanionAmbientScheduler(created, 1);
                bool peek = scheduler.TryPeek(created);
                bool repeatedPeek = scheduler.TryPeek(created.AddSeconds(44));
                bool nextPeek = scheduler.TryPeek(created.AddSeconds(45));
                bool earlySleep = scheduler.ShouldSleep(new DateTime(2026, 12, 17, 1, 0, 0),
                    created.AddHours(1), created.AddHours(1).AddMinutes(-9));
                bool sleep = scheduler.ShouldSleep(new DateTime(2026, 12, 17, 1, 0, 0),
                    created.AddHours(1), created.AddHours(1).AddMinutes(-10));
                bool daySleep = scheduler.ShouldSleep(new DateTime(2026, 12, 17, 12, 0, 0),
                    created.AddHours(2), created.AddHours(1));
                check("探头按四十五秒冷却且睡眠只在零点到六点安静十分钟后进入",
                    peek && !repeatedPeek && nextPeek && !earlySleep && sleep && !daySleep, "");
            }
            finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        }

        private static Func<string, Stream> CompanionResourcesWithout(params string[] omitted)
        {
            System.Reflection.Assembly assembly = typeof(CompanionArt).Assembly;
            return delegate(string resource)
            {
                foreach (string action in omitted)
                    if (resource == "ChinaClock.Companion." + action + ".png") return null;
                return assembly.GetManifestResourceStream(resource);
            };
        }

        private static void NightReminderTests(Action<string, bool, string> check)
        {
            CompanionCareScheduler scheduler = new CompanionCareScheduler("");
            string night;
            bool daytime = scheduler.TryGetNightReminder(new DateTime(2026, 12, 16, 22, 30, 0), out night);
            bool first = scheduler.TryGetNightReminder(new DateTime(2026, 12, 16, 23, 30, 0), out night);
            bool afterMidnight = scheduler.TryGetNightReminder(new DateTime(2026, 12, 17, 0, 30, 0), out night);
            bool nextNight = scheduler.TryGetNightReminder(new DateTime(2026, 12, 17, 23, 0, 0), out night);
            check("深夜提醒跨午夜不重复且下一晚可再次触发",
                !daytime && first && !afterMidnight && nextNight && night == "2026-12-17", "");
            CompanionCareScheduler restored = new CompanionCareScheduler("2026-12-17");
            check("已提醒日期在程序重启后仍能阻止重复打扰",
                !restored.TryGetNightReminder(new DateTime(2026, 12, 18, 1, 0, 0), out night), "");

            string old = Settings.CompanionLastNightReminder;
            try
            {
                Settings.ApplyLine("CompanionLastNightReminder", "2026-12-16");
                check("深夜提醒日期可通过设置持久化", Settings.CompanionLastNightReminder == "2026-12-16", "");
            }
            finally { Settings.CompanionLastNightReminder = old; }

            string oldBirthday = Settings.CompanionLastBirthdayReminder;
            try
            {
                Settings.ApplyLine("CompanionLastBirthdayReminder", "2026-12-16");
                check("生日动作日期可持久化以避免重启后重复播放",
                    Settings.CompanionLastBirthdayReminder == "2026-12-16", "");
            }
            finally { Settings.CompanionLastBirthdayReminder = oldBirthday; }
        }

        private static void SaveCompanionFrame(string path, bool visible)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (Bitmap bitmap = new Bitmap(512, 768))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                if (visible) using (Brush brush = new SolidBrush(Color.MediumPurple)) g.FillEllipse(brush, 180, 160, 150, 400);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void SaveCornerCompanionFrame(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (Bitmap bitmap = new Bitmap(512, 768))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.MediumPurple);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static QuotaSourceResult EnergyRow(string id, double remaining)
        {
            return new QuotaSourceResult(QuotaSourceInfo.Demo(id, id, false, 0), new[] { Sample(remaining, 100) }, "");
        }

        private static QuotaSnapshot Sample(double remaining, double total)
        {
            DateTime now = DateTime.UtcNow;
            return new QuotaSnapshot("Test", "Test", "5 小时", QuotaEntryKind.QuotaWindow,
                remaining, total, "%", now.AddHours(1), now, true);
        }
    }
}
