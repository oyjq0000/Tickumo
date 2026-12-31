// 刻豆 · Tickumo — 任务栏时钟 + 中国农历与日程面板（TaskbarChinaClock）
// 原理：Windows 11 不允许修改任务栏时钟的渲染内容，所以用一个外观一致、
//       置顶且不抢焦点的小窗口精确覆盖在系统时钟上方，背景色取自任务栏
//       本身，视觉上就像系统时钟被换成了中国时间（默认北京时间 UTC+8，
//       主时区下拉列表也可选择「跟随系统」），时钟、日历和提醒共用主时区。
//       不修改系统时区。用户确认开机自启时会写入当前用户的启动项。
// 交互：左键单击时钟 = 打开/关闭日历面板（月历：农历、节气、节日、
//       干支纪年月日、法定假日"休"角标）；右键 = 菜单。
// 自测：命令行 --selftest 可校验农历/干支/节气算法，结果写入 selftest-result.txt。
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle(ChinaClock.Brand.FullName)]
[assembly: System.Reflection.AssemblyProduct(ChinaClock.Brand.FullName)]
[assembly: System.Reflection.AssemblyDescription(ChinaClock.Brand.Description)]
[assembly: System.Reflection.AssemblyMetadata("SolarTermData", ChinaClock.SolarTermDates.Attribution)]

namespace ChinaClock
{
    // 用户可见品牌集中维护；ChinaClock 的数据目录、协议及启动标识保持升级兼容。
    internal static class Brand
    {
        public const string DisplayName = "刻豆";
        public const string EnglishName = "Tickumo";
        public const string FullName = DisplayName + " · " + EnglishName;
        public const string Description = "时钟 · 农历 · 日程";
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            string[] a = args ?? new string[0];
            if (a.Length > 0 && a[0] == "--apply-update") { UpdateJob.RunHelper(a); return; }
            if (Array.IndexOf(a, "--selftest") >= 0)
            {
                RunSelfTest();
                return;
            }
            if (Array.IndexOf(a, "--caldav-selftest") >= 0)
            {
                CalDavSelfTest.Run();
                return;
            }
            if (Array.IndexOf(a, "--feishu-selftest") >= 0)
            {
                FeishuSelfTest.Run();
                return;
            }
            string customDirectory = Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(customDirectory))
            {
                // Validate before the first reference to AgendaStore runs its static initializer.
                try { AgendaFile.NormalizeDir(customDirectory); }
                catch (Exception ex)
                {
                    if (!(ex is ArgumentException || ex is NotSupportedException || ex is IOException ||
                        ex is System.Security.SecurityException || ex is UnauthorizedAccessException)) throw;
                    Environment.ExitCode = 1;
                    MessageBox.Show("自定义数据目录无效，请检查 CHINA_CLOCK_DATA_DIR 后重新启动刻豆。",
                        Brand.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            RunMain(a);
        }

        private static void RunSelfTest()
        {
            const string key = "CHINA_CLOCK_DATA_DIR";
            string old = Environment.GetEnvironmentVariable(key);
            string directory = Path.Combine(Path.GetTempPath(), "tickumo-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                Environment.SetEnvironmentVariable(key, directory);
                AgendaFileLock.IsolateSelfTest();
                RunCoreTests(directory);
            }
            catch (Exception ex)
            {
                // WinExe 没有控制台，构建机也看不到未处理异常的对话框。
                Environment.ExitCode = 1;
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest-result.txt"),
                    "[FAIL] 主程序自测异常\r\n" + ex);
            }
            finally
            {
                Environment.SetEnvironmentVariable(key, old);
                try { Directory.Delete(directory, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunCoreTests(string directory)
        {
            if (!string.Equals(AgendaStore.DataDir, directory, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest-result.txt"),
                    "[FAIL] 测试数据目录隔离失败。");
                Environment.ExitCode = 1;
                return;
            }
            SelfTest.Run();
        }

        // Keep normal config/data initialization outside all isolated self-test paths.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunMain(string[] a)
        {
            if (Array.IndexOf(a, "--fetch-holidays") >= 0)
            {
                // 测试入口：同步拉取 holiday-cn 并把结果写入 fetch-result.txt（winexe 无控制台）
                Settings.Load();
                bool ok = HolidayFeed.FetchOnce();
                string report = "ok=" + ok + " count=" + (HolidayFeed.Data != null ? HolidayFeed.Data.Count : 0);
                if (HolidayFeed.Data != null)
                {
                    List<DateTime> ks = new List<DateTime>(HolidayFeed.Data.Keys);
                    ks.Sort();
                    foreach (DateTime k in ks)
                        report += "\r\n" + k.ToString("yyyy-MM-dd") + " " + HolidayFeed.Data[k];
                }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fetch-result.txt"), report);
                return;
            }
            if (Array.IndexOf(a, "--feishu-nettest") >= 0)
            {
                // 网络冒烟：真实飞书端点 + 假凭据 → 应返回业务错误码 JSON
                // （验证 TLS/POST/JSON 解析通路；只写内存字段，不落盘设置）
                Settings.FeishuAppId = "cli_a000000000000000";
                Settings.FeishuSecretEnc = DpCred.Protect("dummy-secret");
                string tk = FeishuApi.GetToken(true);
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "feishu-nettest.txt"),
                    "token=" + (tk ?? "(null)") + "\r\nerr=" + FeishuApi.LastError);
                return;
            }
            bool openPanel = Array.IndexOf(a, "--show-panel") >= 0;
            bool quotaDemo = Array.IndexOf(a, "--quota-demo") >= 0;
            int openSettings = Array.IndexOf(a, "--settings") >= 0 ? 0 : -1; // Z5：--settings 或 --settings:N 直开设置窗（-1=不开；N=页号，最后一页是「关于与更新」）
            foreach (string x in a)
                if (x.StartsWith("--settings:", StringComparison.OrdinalIgnoreCase))
                {
                    int pg;
                    if (int.TryParse(x.Substring("--settings:".Length).Trim(), out pg)
                        && pg >= 0 && pg <= SettingsForm.AboutPage) openSettings = pg;
                }
            bool agendaDemo = Array.IndexOf(a, "--agenda-demo") >= 0;
            bool listDemo = Array.IndexOf(a, "--list-demo") >= 0;
            bool pickerDemo = Array.IndexOf(a, "--picker-demo") >= 0;
            bool dayDemo = Array.IndexOf(a, "--day-detail") >= 0;
            bool feishuDemo = false;                 // U6：飞书弹窗视觉验证入口（feishu-shots.ps1 用）
            bool feishuDemoMore = false;             // V2：--feishu-demo:more 附加展开「更多」折叠区
            foreach (string x in a)
                if (x.StartsWith("--feishu-demo", StringComparison.OrdinalIgnoreCase))
                {
                    feishuDemo = true;
                    if (x.EndsWith(":more", StringComparison.OrdinalIgnoreCase)) feishuDemoMore = true;
                }
            // 调试入口：--pretend-dock:left|top|right 强制按指定停靠边定位（无需真的挪任务栏）
            foreach (string x in a)
                if (x.StartsWith("--pretend-dock:", StringComparison.OrdinalIgnoreCase))
                {
                    string v = x.Substring("--pretend-dock:".Length).Trim();
                    if (v.Equals("left", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Left;
                    else if (v.Equals("right", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Right;
                    else if (v.Equals("top", StringComparison.OrdinalIgnoreCase)) TaskbarLayout.PretendDock = DockEdge.Top;
                    else TaskbarLayout.PretendDock = DockEdge.Bottom;
                }

            bool createdNew;
            // 单实例互斥体（审查 R11）：默认名保持不变；CHINA_CLOCK_DATA_DIR 隔离的
            // 测试/便携实例用独立名字——否则正式时钟运行时测试实例直接退出，
            // 交互脚本拿不到窗口、截图全废
            using (new System.Threading.Mutex(true, InstanceMutexName(), out createdNew))
            {
                if (!createdNew) return; // 已有实例
                try { NativeMethods.SetProcessDPIAware(); } catch { }
                if (!quotaDemo && !TaskbarLayout.PretendDock.HasValue) ClockForm.RecoverWideClock();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (a.Length == 0 && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR"))
                    && FirstRunDialog.TryBegin(AgendaStore.DataDir) && !ClockForm.IsAutoStart())
                {
                    using (var welcome = new FirstRunDialog())
                    {
                        welcome.ShowDialog();
                        if (welcome.EnableAutoStart) ClockForm.SetAutoStart(true);
                    }
                }
                var clock = new ClockForm(openPanel, openSettings, agendaDemo, listDemo, pickerDemo, dayDemo, feishuDemo, feishuDemoMore, quotaDemo);
                clock.CheckForUpdates = !quotaDemo && !agendaDemo && !listDemo && !pickerDemo && !dayDemo &&
                    !feishuDemo && !feishuDemoMore && !TaskbarLayout.PretendDock.HasValue;
                if (clock.CheckForUpdates) System.Threading.ThreadPool.QueueUserWorkItem(delegate { UpdateJob.CleanCompleted(); });
                clock.Shown += delegate { clock.BeginInvoke((MethodInvoker)delegate { UpdateJob.Ready(a); }); };
                try { Application.Run(clock); }
                finally { clock.RestoreWideClock(); }
            }
        }

        // 实例互斥体名：默认数据目录 → 固定名（与历史一致）；其他目录 → 按"规范化后的
        // 绝对实际目录"派生（审查 S07：此前用环境变量原文做 MD5，"C:\A" 与 "C:\A\" 会
        // 派生出两个名字，同一份数据能跑出多个时钟与提醒逻辑）
        private static string InstanceMutexName()
        {
            string dir = NormalizeDir(AgendaStore.DataDir);
            string def = NormalizeDir(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock"));
            if (string.Equals(dir, def, StringComparison.OrdinalIgnoreCase)) return "ChinaClock_SingleInstance";
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] h = md5.ComputeHash(new UTF8Encoding(false).GetBytes(dir.ToLowerInvariant()));
                var sb = new StringBuilder(32);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return "ChinaClock_SingleInstance_" + sb.ToString();
            }
        }

        // 目录规范化：绝对路径 + 去掉尾部分隔符（Windows 上 "C:\A" 与 "C:\A\" 视为同一目录）
        internal static string NormalizeDir(string dir)
        {
            return AgendaStore.NormalizeDir(dir);
        }
    }
}
