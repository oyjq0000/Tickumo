using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace ChinaClock
{
    internal static class UpdateTests
    {
        private static bool Reject(Action action)
        {
            try { action(); return false; }
            catch (InvalidDataException) { return true; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        private static string Hash(byte[] bytes)
        {
            using (var s = new MemoryStream(bytes)) return AppRelease.Hash(s);
        }

        internal static void Run(Action<string, bool, string> check)
        {
            var v = new AppRelease("v1.14", null);
            check("版本按数字比较，正式版可替换同号预览版", v.NewerThan("1.9") && v.NewerThan("1.14-preview")
                && !v.NewerThan("1.14") && !v.NewerThan("1.14.1") && !v.NewerThan("2.0-preview")
                && new AppRelease("v1.14.1", null).NewerThan("1.14"), "");
            var patch = new AppRelease("v1.14.1", null);
            check("修复版可替换同号预览版，不覆盖更新的修复版或功能版", patch.NewerThan("1.14.1-preview") &&
                !patch.NewerThan("1.14.1") && !patch.NewerThan("1.14.2") && !patch.NewerThan("1.15-preview") &&
                !v.NewerThan("1.14.1-preview"), "");
            check("第三位按数字排序，跨功能版本时从两段版本号开始",
                new AppRelease("v1.14.10", null).NewerThan("1.14.9") &&
                !new AppRelease("v1.14.9", null).NewerThan("1.14.10") &&
                new AppRelease("v1.15", null).NewerThan("1.14.10") &&
                AppRelease.ParseTag("v1.14.10") == new Version(1, 14, 10, 0), "");
            check("省略零修复位，拒绝重复版本写法及四段发布号", AppRelease.ParseTag("v1.14.0") == null &&
                AppRelease.ParseTag("v1.14.01") == null && AppRelease.ParseTag("v1.14.1.0") == null, "");
            check("拒绝带路径、预发布或异常版本号", AppRelease.ParseTag("v01.2") == null &&
                AppRelease.ParseTag("v1.5-beta") == null && AppRelease.ParseTag("v1.1/../x") == null &&
                AppRelease.ParseTag("v1.2\n") == null && AppRelease.ParseTag("v99999.3") == null, "");
            check("两个版本属性可核对", Assembly.GetExecutingAssembly().GetName().Version ==
                AppRelease.ParseTag("v" + BuildVersion.Number) &&
                System.Diagnostics.FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).ProductVersion == BuildVersion.Label, "");
            string hash = new string('a', 64);
            string feed = "{\"tag_name\":\"v1.14\",\"draft\":false,\"prerelease\":false,\"html_url\":\"" + v.Notes +
                "\",\"assets\":[{\"name\":\"" + v.FileName + "\",\"digest\":\"sha256:" + hash +
                "\",\"browser_download_url\":\"" + v.Package + "\"},{\"name\":\"" + v.FileName +
                ".sha256\",\"browser_download_url\":\"" + v.Package + ".sha256\"}]}";
            var release = AppRelease.Parse(feed);
            string log = "## 刻豆 · Tickumo v1.14\n\n### 改进\n- **更流畅**，支持 [快捷键](https://example.org/)\n" +
                "### 升级\n手动解压\n### 修复\n- 修复闪烁\n**Full Changelog**: https://example.org/compare";
            string withNotes = feed.Insert(1, "\"body\":" + Json.Encode(log) + ",");
            var notes = AppRelease.Parse(withNotes);
            check("更新页直接显示纯文本更新日志，略去重复标题和手动步骤", notes.Digest == hash &&
                notes.ChangeLog == "改进\r\n\r\n•  更流畅，支持 快捷键\r\n\r\n修复\r\n\r\n•  修复闪烁" &&
                AppRelease.Parse(withNotes.Replace(hash, "1234")).ChangeLog == notes.ChangeLog, "");
            check("无日志时仍可检查，超长日志有边界", release.ChangeLog == "" &&
                AppRelease.Parse(feed.Insert(1, "\"body\":null,")).ChangeLog == "" &&
                AppRelease.Parse(feed.Insert(1, "\"body\":\"" + new string('a', 20000) + "\",")).ChangeLog.Length < 16100, "");
            check("固定发布资产及摘要", release.Digest == hash && AppRelease.Parse(feed.Replace(hash, "1234")).Digest == null &&
                AppRelease.Parse(feed.Replace(v.Package, "https://example.org/pkg")).Digest == null &&
                AppRelease.Parse(feed.Replace(".sha256", ".txt")).Digest == null, "");
            check("排除草稿、预发布及其他仓库", Reject(delegate { AppRelease.Parse(feed.Replace("false", "true")); }) &&
                Reject(delegate { AppRelease.Parse(feed.Replace("oyjq0000", "other")); }) &&
                Reject(delegate { AppRelease.Parse("{}"); }), "");
            check("不跨域下载或降级到 HTTP", AppRelease.AllowedAssetRedirect(new Uri("https://release-assets.githubusercontent.com/asset")) &&
                !AppRelease.AllowedAssetRedirect(new Uri("http://release-assets.githubusercontent.com/asset")) &&
                !AppRelease.AllowedAssetRedirect(new Uri("https://release-assets.githubusercontent.com.example.org/asset")) &&
                !AppRelease.AllowedAssetRedirect(new Uri("https://example.org@objects.githubusercontent.com/asset")), "");
            release.CheckSidecar(hash + "  " + release.FileName + "\n");
            check("拒绝同名错误哈希及错误文件名", Reject(delegate { release.CheckSidecar(hash + "  wrong.zip"); }) &&
                Reject(delegate { release.CheckSidecar(new string('b', 64) + "  " + release.FileName); }), "");
            check("限制响应大小", Reject(delegate { AppRelease.CopyLimited(new MemoryStream(new byte[20]), Stream.Null, 10); }), "");

            string dir = Path.Combine(AgendaStore.DataDir, "update-tests");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "preferences.json");
            var state = new UpdateState(path);
            long now = DateTime.UtcNow.Ticks;
            check("默认不自动检查，用户打开后才每天检查", !state.Due(now), "");
            state.SetAutomatic(true);
            check("打开自动检查后首次允许检查", state.Due(now), "");
            state.CheckedAt = now;
            state.Known = "v99.1";
            state.Later = state.Known;
            state.RemindAt = now + TimeSpan.TicksPerDay;
            check("跨进程记录检查时间", state.Save(), "");
            state = new UpdateState(path);
            check("静默检查和稍后提醒均等待一天", !state.Due(now + 1) && state.Due(state.RemindAt)
                && !state.Notify(now) && state.Notify(state.RemindAt), "");
            state.Automatic = false;
            state.Skipped = "v99.1";
            state.Save();
            state = new UpdateState(path);
            bool skip = !state.Notify(state.RemindAt);
            state.Known = "v99.2";
            check("关闭自动检查，跳过只针对指定版本", skip && !state.Due(state.RemindAt) && state.Notify(now), "");
            // 旧版本不问用户就写入 auto:true：升级后按默认关闭，用户再次打开才恢复。
            File.WriteAllText(path, "{\"auto\":true,\"checked\":\"" + now + "\",\"known\":\"v99.2\"}");
            state = new UpdateState(path);
            check("旧版本留下的自动检查在升级后关闭，已知新版本仍会提示", !state.Automatic && !state.Due(now) && state.Notify(now), "");
            string zip = Path.Combine(dir, "payload.zip");
            string digest = Package(zip, false, false);
            check("ZIP 摘要错误时不释放文件", Reject(delegate { UpdateJob.Extract(zip, hash, dir); })
                && !File.Exists(Path.Combine(dir, UpdateJob.MainFile)), "");
            var extracted = UpdateJob.Extract(zip, digest, dir);
            byte[] receipt = File.ReadAllBytes(Path.Combine(dir, UpdateJob.Manifest));
            check("合法安装包暂存两个程序和原始校验清单，配置示例只做校验",
                extracted[UpdateJob.Manifest] == Hash(receipt) &&
                Encoding.ASCII.GetString(receipt) == Receipt(UpdateJob.MainFile, UpdateJob.Bridge) &&
                File.Exists(Path.Combine(dir, UpdateJob.Bridge)) && !File.Exists(Path.Combine(dir, "mcp-config-sample.json")), "");
            string bad = Directory.CreateDirectory(Path.Combine(dir, "bad")).FullName;
            digest = Package(zip, true, false);
            check("压缩包完整但内部清单错误时拒绝", Reject(delegate { UpdateJob.Extract(zip, digest, bad); }), "");
            digest = Package(zip, false, true);
            check("拒绝额外路径和目录穿越", Reject(delegate { UpdateJob.Extract(zip, digest, bad); }) &&
                !File.Exists(Path.Combine(dir, "injected")), "");
            check("MCP 被占用时停止", Locked(dir), "");
            check("激活前清单同步就位，保留主程序、桥接程序和清单的备份", Swap(dir, true, true, false), "");
            check("主程序替换失败恢复已替换的 MCP 和清单", Swap(dir, true, true, true), "");
            check("启动未就绪时程序与校验清单一起回滚", Swap(dir, true, false, false), "");
            check("单程序更新不添加 MCP", Swap(dir, false, true, false), "");
            check("未安装校验清单的便携版不新增清单", Swap(dir, false, true, false, null), "");
            check("保留共享目录里不属于刻豆的清单", Swap(dir, true, true, false, "custom"), "");
            check("暂存清单被改动时不替换任何程序", Swap(dir, true, true, false, "tampered"), "");
            check("清单被占用时恢复桥接程序且不启动新版", Swap(dir, true, true, false, "locked"), "");
            CheckLegacyRepair(dir, check);
            CheckCheckTimeDisplay(check);
            CheckStageSweep(dir, check);
        }

        private static void Write(ZipArchive archive, string name, byte[] data)
        {
            using (var sink = archive.CreateEntry(name).Open()) sink.Write(data, 0, data.Length);
        }

        private static string Package(string path, bool changed, bool extra)
        {
            using (var file = File.Create(path))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                string manifest = "";
                foreach (string name in new[] { UpdateJob.MainFile, UpdateJob.Bridge, "mcp-config-sample.json" })
                {
                    byte[] payload = Encoding.ASCII.GetBytes(name);
                    manifest += Hash(payload) + "  " + name + "\n";
                    if (changed && name == UpdateJob.MainFile) payload[0]++;
                    Write(zip, name, payload);
                }
                Write(zip, "SHA256SUMS.txt", Encoding.ASCII.GetBytes(manifest));
                if (extra) Write(zip, "../injected", new byte[1]);
            }
            return Hash(File.ReadAllBytes(path));
        }

        private static bool Locked(string path)
        {
            using (File.OpenRead(Path.Combine(path, UpdateJob.Bridge)))
                return Reject(delegate { UpdateJob.BridgePresent(path); });
        }

        private static string Receipt(string main, string bridge)
        {
            const string sample = "mcp-config-sample.json";
            return Hash(Encoding.ASCII.GetBytes(main)) + "  " + UpdateJob.MainFile + "\n" +
                Hash(Encoding.ASCII.GetBytes(bridge)) + "  " + UpdateJob.Bridge + "\n" +
                Hash(Encoding.ASCII.GetBytes(sample)) + "  " + sample + "\n";
        }

        private static void CheckCheckTimeDisplay(Action<string, bool, string> check)
        {
            DateTime utc = new DateTime(2026, 1, 2, 3, 4, 0, DateTimeKind.Utc);
            string expected = TimeZoneInfo.ConvertTimeFromUtc(utc, MainClock.Zone)
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            string bySystem = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            check("上次检查时间按主时区显示，与界面其他时间戳一致，无记录或越界时仍显示未检查",
                AppUpdates.FormatCheckTime(utc.Ticks) == expected &&
                (MainClock.Zone.Id == TimeZoneInfo.Local.Id || expected != bySystem) &&
                AppUpdates.FormatCheckTime(0) == "尚未检查" && AppUpdates.FormatCheckTime(-1) == "尚未检查" &&
                AppUpdates.FormatCheckTime(long.MaxValue) == "尚未检查", "");
        }

        // Stage directories left by a process killed before the helper could act must be
        // swept, while committed jobs, recovery backups and live helpers stay untouched.
        private static void CheckStageSweep(string dir, Action<string, bool, string> check)
        {
            string root = Directory.CreateDirectory(Path.Combine(dir, "sweep")).FullName;
            string[] payload = { UpdateJob.MainFile, UpdateJob.Bridge, UpdateJob.Manifest, UpdateJob.Helper, "package.zip" };
            string leftover = NewStage(root), committed = NewStage(root), backedMain = NewStage(root),
                backedManifest = NewStage(root), busy = NewStage(root), discarded = NewStage(root);
            string foreign = Directory.CreateDirectory(Path.Combine(root, ".tickumo-update-not-hex")).FullName;
            foreach (string path in new[] { leftover, committed, backedMain, backedManifest, busy, discarded })
                foreach (string name in payload) File.WriteAllText(Path.Combine(path, name), "staged");
            File.WriteAllText(Path.Combine(committed, "commit"), "ok");
            File.WriteAllText(Path.Combine(backedMain, UpdateJob.MainFile + ".bak"), "old");
            File.WriteAllText(Path.Combine(backedManifest, UpdateJob.Manifest + ".bak"), "old");
            File.WriteAllText(Path.Combine(discarded, "discard"), "ok");
            using (File.Open(Path.Combine(busy, UpdateJob.Helper), FileMode.Open, FileAccess.Read, FileShare.None))
                UpdateJob.CleanCompleted(root);
            check("更新残留：无标记、无备份且未被占用的暂存目录启动时清除，带 discard 的正常清理不变",
                !Directory.Exists(leftover) && !Directory.Exists(discarded) && Directory.Exists(foreign), "");
            check("更新残留：待提交、带恢复备份或辅助程序占用中的目录一律保留",
                Directory.Exists(committed) && File.Exists(Path.Combine(committed, UpdateJob.MainFile)) &&
                Directory.Exists(backedMain) && File.Exists(Path.Combine(backedMain, UpdateJob.MainFile + ".bak")) &&
                Directory.Exists(backedManifest) && File.Exists(Path.Combine(backedManifest, UpdateJob.Manifest + ".bak")) &&
                Directory.Exists(busy) && File.Exists(Path.Combine(busy, UpdateJob.MainFile)), "");
        }

        private static string NewStage(string root)
        {
            return Directory.CreateDirectory(Path.Combine(root, ".tickumo-update-" + Guid.NewGuid().ToString("N"))).FullName;
        }

        private static void CheckLegacyRepair(string dir, Action<string, bool, string> check)
        {
            string root = Directory.CreateDirectory(Path.Combine(dir, "legacy")).FullName;
            string manifest = Path.Combine(root, UpdateJob.Manifest);
            string old = Receipt("old", "old"), next = Receipt("new", "new");
            File.WriteAllText(Path.Combine(root, UpdateJob.MainFile), "new");
            File.WriteAllText(Path.Combine(root, UpdateJob.Bridge), "new");
            File.WriteAllText(manifest, old);
            check("旧更新器补清单时拒绝不匹配的主程序或桥接摘要",
                Reject(delegate { UpdateJob.RepairLegacyManifest(root, () => Receipt("bad", "new")); }) &&
                Reject(delegate { UpdateJob.RepairLegacyManifest(root, () => Receipt("new", "bad")); }) &&
                File.ReadAllText(manifest) == old, "");
            check("补清单遇到网络错误时保留旧文件",
                Reject(delegate { UpdateJob.RepairLegacyManifest(root, delegate { throw new IOException(); }); }) &&
                File.ReadAllText(manifest) == old, "");
            int requests = 0;
            Func<string> fetch = delegate { requests++; return next; };
            UpdateJob.RepairLegacyManifest(root, fetch);
            UpdateJob.RepairLegacyManifest(root, fetch);
            check("从旧更新器升级后补齐正式清单，已同步时不重复联网",
                requests == 1 && File.ReadAllText(manifest) == next, "");
            File.WriteAllText(manifest, old);
            check("补清单期间发生外部修改时不覆盖", Reject(delegate {
                UpdateJob.RepairLegacyManifest(root, delegate { File.WriteAllText(manifest, "edited"); return next; });
            }) && File.ReadAllText(manifest) == "edited", "");
        }

        private static bool Swap(string dir, bool bridge, bool ready, bool failMain, string mode = "installed")
        {
            string root = Directory.CreateDirectory(Path.Combine(dir, Guid.NewGuid().ToString("N"))).FullName;
            string stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
            string main = Path.Combine(root, UpdateJob.MainFile), mcp = Path.Combine(root, UpdateJob.Bridge);
            File.WriteAllText(main, "old");
            if (bridge) File.WriteAllText(mcp, "old");
            File.WriteAllText(Path.Combine(stage, UpdateJob.MainFile), "new");
            File.WriteAllText(Path.Combine(stage, UpdateJob.Bridge), "new");
            File.WriteAllText(Path.Combine(root, "agenda.txt"), "untouched");
            string manifest = Path.Combine(root, UpdateJob.Manifest);
            string sample = Path.Combine(root, "mcp-config-sample.json");
            File.WriteAllText(sample, "user settings");
            string old = mode == "custom" ? "other project's checksums" : Receipt("old", "old");
            string next = Receipt("new", "new");
            if (mode != null) File.WriteAllText(manifest, old);
            File.WriteAllText(Path.Combine(stage, UpdateJob.Manifest), mode == "tampered" ? old : next);
            string digest = Hash(Encoding.ASCII.GetBytes(next));
            bool manage = mode != null && mode != "custom";
            bool started = false, failed;
            using (failMain ? File.OpenRead(main) : mode == "locked" ? File.OpenRead(manifest) : null)
                failed = Reject(delegate { UpdateJob.ReplaceInstallation(root, stage, bridge, digest, delegate {
                    started = true;
                    if (manage && File.ReadAllText(manifest) != next) throw new Exception("Stale manifest during activation");
                    return ready;
                }); });
            string expected = failed ? "old" : "new";
            bool blocked = failMain || mode == "tampered" || mode == "locked";
            return failed == (blocked || !ready) && started == !blocked && File.ReadAllText(main) == expected &&
                (bridge ? File.ReadAllText(mcp) == expected : !File.Exists(mcp)) &&
                (mode == null ? !File.Exists(manifest) : File.ReadAllText(manifest) == (failed || !manage ? old : next)) &&
                (failed || !manage || File.ReadAllText(Path.Combine(stage, UpdateJob.Manifest + ".bak")) == old) &&
                File.ReadAllText(sample) == "user settings" &&
                (failed || (File.ReadAllText(Path.Combine(stage, UpdateJob.MainFile + ".bak")) == "old" &&
                (!bridge || File.ReadAllText(Path.Combine(stage, UpdateJob.Bridge + ".bak")) == "old"))) &&
                File.ReadAllText(Path.Combine(root, "agenda.txt")) == "untouched";
        }
    }
}
