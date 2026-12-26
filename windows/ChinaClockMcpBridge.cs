// ChinaClockMcpBridge.cs — 刻豆 / Tickumo 日程 MCP bridge（stdio，Model Context Protocol）
//
// 定位（README「MCP 接入」）：AI 宿主（ZCode / Claude Desktop / Cursor…）把本程序作为 stdio
// MCP server 拉起，让本地 AI 读取刻豆托盘时钟的日程/倒数日。文件为中心的架构：
//   读 = 直接读 <数据目录>\agenda.txt（主程序没运行也可用）；
//   写(M2) = 校验→去重→原子写同一文件；主程序提醒扫描（15s）检测 LastWriteTime 变化后自动
//   Reload——全程无 IPC，Windows/macOS 语义一致（macOS 数据目录 ~/Library/Application Support/ChinaClock）。
//
// 协议实现为 MCP 最小子集：initialize / notifications/*（忽略）/ tools/list / tools/call / ping，
// JSON-RPC 2.0，按行分帧（\n），UTF-8 无 BOM。未知方法回 -32601，坏帧回 -32700 后继续服务；
// 2025-03-26 批量数组逐条回包，非对象/数组的合法 JSON 回 -32600（ResponsesFor）。
// 工具入参一律结构化（yyyy-MM-dd / HH:mm），不接受自然语言日期——解析交给调用方 AI。
//
// 使用 scripts/build.ps1 编译主程序、共用代码和 Bridge。
//
// 自测：ChinaClockMcpBridge.exe --selftest（镜像解析/窗口展开/协议编解码/路径解析，结果打印 stdout）
using ChinaClock;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

internal static class Program
{
    private const string ServerName = "china-clock-agenda";
    private const string ServerVersion = BuildVersion.Label;
    // 支持的协议版本：客户端请求已知版本则原样回，否则用最新已知（官方兼容规则）
    private static readonly string[] KnownProtocolVersions = { "2024-11-05", "2025-03-26", "2025-06-18" };
    private static readonly string LatestProtocolVersion = "2025-06-18";

    static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--selftest") >= 0)
        {
            AgendaFileLock.IsolateSelfTest();
            return BridgeSelfTest.Run();
        }
        return Serve();
    }

    // ============================ stdio 服务循环 ============================

    private static int Serve()
    {
        Stream stdin = Console.OpenStandardInput();
        Stream stdout = Console.OpenStandardOutput();
        while (true)
        {
            string line;
            try { line = ReadLine(stdin); }
            catch (InvalidDataException ex)
            {
                Send(stdout, ErrResp(null, -32700, ex.Message));
                continue;
            }
            if (line == null) break; // EOF → 正常退出（宿主关闭进程）
            if (line.Length == 0) continue;

            object msg = Json.Parse(line);
            if (msg == null) { Send(stdout, ErrResp(null, -32700, "Parse error: 不是合法的 JSON")); continue; }
            foreach (string resp in ResponsesFor(msg)) Send(stdout, resp);
        }
        return 0;
    }

    // 一帧已解析的 JSON → 依次输出的响应列表（自测直调入口）。
    // C3：initialize 已声明支持协议版本 2025-03-26，该版本允许批量——数组逐条处理，
    // 每个元素按普通消息回包（通知无 id 不回包，协议禁止对通知回包）；批量元素本身
    // 不是请求对象时按 JSON-RPC 2.0 逐条回 -32600；空数组回单条 -32600；
    // 合法 JSON 但既非对象也非数组（字符串/数字/布尔）回单条 -32600。
    internal static List<string> ResponsesFor(object msg)
    {
        var responses = new List<string>();
        if (msg == null) { responses.Add(ErrResp(null, -32700, "Parse error: 不是合法的 JSON")); return responses; }
        var batch = msg as List<object>;
        if (batch == null)
        {
            var single = Json.Obj(msg);
            if (single == null)
            { responses.Add(ErrResp(null, -32600, "Invalid Request: 请求必须是 JSON-RPC 对象或批量数组")); return responses; }
            AddResponse(responses, ResponseFor(single));
            return responses;
        }
        if (batch.Count == 0) { responses.Add(ErrResp(null, -32600, "Invalid Request: 批量数组不能为空")); return responses; }
        foreach (object elem in batch)
        {
            var d = Json.Obj(elem);
            AddResponse(responses, d != null ? ResponseFor(d)
                : ErrResp(null, -32600, "Invalid Request: 批量元素必须是 JSON-RPC 请求对象"));
        }
        return responses;
    }

    private static void AddResponse(List<string> responses, string resp) { if (resp != null) responses.Add(resp); }

    // 单条消息 → 响应；通知（无 id）不回包，未知通知静默忽略（协议要求向前兼容）→ null
    private static string ResponseFor(Dictionary<string, object> d)
    {
        bool hasId = d.ContainsKey("id");
        object id = hasId ? d["id"] : null;

        string method = Json.Str(d, "method");
        if (method == null) return hasId ? ErrResp(id, -32600, "Invalid Request: 缺少 method") : null;
        if (!hasId) return null;

        var p = Json.Obj(Json.Val(d, "params"));
        switch (method)
        {
            case "initialize":
                string want = Json.Str(p, "protocolVersion");
                string ver = Array.IndexOf(KnownProtocolVersions, want) >= 0 ? want : LatestProtocolVersion;
                var result = new Dictionary<string, object>();
                result["protocolVersion"] = ver;
                result["capabilities"] = P("tools", P("listChanged", false));
                var info = new Dictionary<string, object>();
                info["name"] = ServerName;
                info["version"] = ServerVersion;
                result["serverInfo"] = info;
                result["instructions"] = "刻豆（Tickumo）托盘时钟日程桥：读侧工具查询 agenda.txt 里的日程/倒数日；"
                    + "行格式 日期|内容，支持 每年/农历/倒数/提前N 前缀与 HH:mm 时间前缀（详见各工具描述）";
                return OkResp(id, result);

            case "ping":
                return OkResp(id, new Dictionary<string, object>());

            case "tools/list":
                return OkResp(id, P("tools", AgendaTools.Descriptors()));

            case "tools/call":
                return OkResp(id, AgendaTools.Call(p));

            default:
                return ErrResp(id, -32601, "Method not found: " + method);
        }
    }

    // 按行读 stdin：MCP stdio = 行分帧 JSON，UTF-8。手动按字节读再解码，
    // 避免重定向流走系统控制台代码页（中文 Windows GBK 会烂中文）
    private const int MaxFrameBytes = 1024 * 1024;

    private static string ReadLine(Stream s)
    {
        var buf = new List<byte>(512);
        int c = s.ReadByte();
        if (c < 0) return null;
        // Drain an invalid frame through LF so the next request starts at a known boundary.
        bool overLimit = false;
        while (c >= 0 && c != '\n')
        {
            if (buf.Count < MaxFrameBytes) buf.Add((byte)c);
            else overLimit = true;
            c = s.ReadByte();
        }
        if (overLimit) throw new InvalidDataException("MCP 单条请求不能超过 1 MiB。");
        try { return LocalDataFile.Utf8.GetString(buf.ToArray()).Trim(' ', '\ufeff', '\r'); }
        catch (DecoderFallbackException) { throw new InvalidDataException("MCP 请求必须为有效的 UTF-8。"); }
    }

    private static void Send(Stream s, string json)
    {
        byte[] b = new UTF8Encoding(false).GetBytes(json + "\n");
        s.Write(b, 0, b.Length);
        s.Flush();
    }

    // ---- JSON-RPC 信封 ----

    private static string OkResp(object id, object result) { return Serialize(Envelop(id, "result", result)); }
    private static string ErrResp(object id, int code, string message)
    {
        var e = new Dictionary<string, object>();
        e["code"] = code; e["message"] = message;
        return Serialize(Envelop(id, "error", e));
    }

    private static Dictionary<string, object> Envelop(object id, string key, object val)
    {
        var m = new Dictionary<string, object>();
        m["jsonrpc"] = "2.0";
        m["id"] = id;
        m[key] = val;
        return m;
    }

    // 极小序列化器：Dictionary/List/string/bool/数值/null（响应拼装用；字符串转义复用 Json.Encode）
    internal static string Serialize(object o)
    {
        var sb = new StringBuilder();
        WriteVal(sb, o);
        return sb.ToString();
    }

    private static void WriteVal(StringBuilder sb, object o)
    {
        if (o == null) { sb.Append("null"); return; }
        if (o is string) { sb.Append(Json.Encode((string)o)); return; }
        if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
        if (o is int) { sb.Append(((int)o).ToString(CultureInfo.InvariantCulture)); return; } // JSON-RPC code 等整数必须是 number（审查 T13）
        if (o is long) { sb.Append(((long)o).ToString(CultureInfo.InvariantCulture)); return; }
        if (o is double)
        {
            double v = (double)o;
            // 整数值去掉小数点（id/枚举数字保持整洁；JSON number 无 int/double 之分）
            if (v == Math.Floor(v) && Math.Abs(v) < 9e15) sb.Append(((long)v).ToString(CultureInfo.InvariantCulture));
            else sb.Append(v.ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        if (o is Dictionary<string, object>)
        {
            sb.Append('{');
            bool first = true;
            foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)o)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Json.Encode(kv.Key)).Append(':');
                WriteVal(sb, kv.Value);
            }
            sb.Append('}');
            return;
        }
        if (o is List<object>)
        {
            sb.Append('[');
            bool first = true;
            foreach (object v in (List<object>)o)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteVal(sb, v);
            }
            sb.Append(']');
            return;
        }
        // 其余类型兜底转字符串
        sb.Append(Json.Encode(o.ToString()));
    }

    // 单键对象快捷构造
    internal static Dictionary<string, object> Obj(string key, object val)
    {
        var d = new Dictionary<string, object>();
        d[key] = val;
        return d;
    }
    internal static Dictionary<string, object> P(string key, object val) { return Obj(key, val); }

    // ============================ agenda.txt 读取与 MCP 日程操作============================

    // 行格式（同主程序，含英文别名——写侧仍输出中文规范形，别名供 AI/跨平台脚本生成）：
    //   2026-11-05|提交周报            一次性
    //   每年 05-20|结婚纪念日          公历每年重复（别名 yearly/solar）
    //   农历 08-15|妈妈生日            农历每年重复（别名 lunar）
    //   倒数 2027-06-07|高考           倒数日（别名 countdown）
    //   2026-01-01 2026-01-05|出差     跨天日程
    //   提前 3 2027-06-07|高考         提前 N 天提醒（别名 advance）
    //   内容开头可带时间：2026-11-05|15:00 例会
    internal static class AgendaCore
    {
        private static readonly ChineseLunisolarCalendar Lunar = new ChineseLunisolarCalendar();

        public sealed class Item : AgendaLine
        {
            public int Seq;                     // 文件顺序
            public string Raw;                  // agenda.txt 原始行（Trim 后）= ref
        }

        // 数据目录解析（环境变量 > 平台标准目录）。CHINA_CLOCK_DATA_DIR 供测试/便携/双端共享。
        // 审查 S07：环境变量给的相对路径会随工作目录漂移——统一取绝对路径，
        // 与主程序的规范化规则一致
        public static string DataDir()
        {
            string env = Environment.GetEnvironmentVariable("CHINA_CLOCK_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return AgendaFile.NormalizeDir(env);
            if (IsMac())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "ChinaClock");
            if (Environment.OSVersion.Platform == PlatformID.Unix)
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".config", "ChinaClock");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChinaClock");
        }

        public static string AgendaPath() { return Path.Combine(DataDir(), "agenda.txt"); }

        // 跨平台探测（审查 T18）：此前把 PlatformID.Unix 一律当 macOS，Linux 分支不可达，
        // 数据目录错落到 ~/Library/Application Support。Unix 上按 macOS 系统标识文件区分
        private static bool IsMac()
        {
            PlatformID p = Environment.OSVersion.Platform;
            if (p == PlatformID.MacOSX) return true;
            if (p != PlatformID.Unix && (int)p != 6 && (int)p != 4) return false; // 128/4/6 为 Mono 历史值
            try { return File.Exists("/System/Library/CoreServices/SystemVersion.plist"); }
            catch { return false; }
        }

        // 按文件顺序读取受支持的日程，保留但跳过注释、坏行和桌面专属规则。
        public static List<Item> LoadAll()
        {
            return ParseLines(ReadRawLines());
        }

        public static List<Item> ParseLines(IEnumerable<string> raw)
        {
            var list = new List<Item>();
            var seen = new HashSet<string>();
            int seq = 0;
            foreach (string r in raw)
            {
                string t = r.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                Item it = ParseLine(t);
                if (it == null) continue;
                if (!seen.Add(t)) continue; // 与主程序 FilterLines 同语义：逐字去重
                it.Raw = t; // 原始行 = ref（写操作定位用）
                it.Seq = seq++;
                list.Add(it);
            }
            return list;
        }

        // 查询、预览和写入使用相同范围，桌面专属规则不允许通过 ref 操作。
        public static Item ParseLine(string line)
        {
            return AgendaLine.Parse<Item>(line, false);
        }

        // 日期是否在底层农历支持范围内（1901-02-19 ~ 2101-01-28 附近，以 BCL 实例常量为准）。
        // 与主程序 CalendarData.InLunarRange 同语义：范围外日期不换算农历
        public static bool InLunarRange(DateTime d)
        {
            return d >= Lunar.MinSupportedDateTime.Date && d <= Lunar.MaxSupportedDateTime.Date;
        }

        // 农历换算（与主程序 CalendarData.ToLunar 同语义，BCL 实现；调用方须先确认 InLunarRange）
        public static void LunarOf(DateTime d, out int y, out int m, out bool leap, out int day)
        {
            y = Lunar.GetYear(d);
            m = Lunar.GetMonth(d);
            day = Lunar.GetDayOfMonth(d);
            int lm = Lunar.GetLeapMonth(y);
            leap = lm != 0 && m == lm;
            if (lm != 0 && m > lm) m--;
        }

        // 条目在 [from,to] 内的发生日（镜像主程序 OccursOn：农历条目不匹配闰月、倒数日不算日程）
        public static List<DateTime> Occurrences(Item it, DateTime from, DateTime to)
        {
            var list = new List<DateTime>();
            if (it.Countdown) return list;
            for (DateTime d = from.Date; d <= to; d = d.AddDays(1))
            {
                if (OccursOn(it, d)) list.Add(d.Date);
                if (list.Count > 400) break; // 防御：跨天区间异常超长
            }
            return list;
        }

        private static bool OccursOn(Item it, DateTime d)
        {
            if (it.Countdown) return false;
            if (it.Yearly)
            {
                if (it.SolarMonth > 0) return d.Month == it.SolarMonth && d.Day == it.SolarDay;
                if (!InLunarRange(d)) return false; // 农历支持范围外视为不发生（C1，与主程序 OccursOn 一致）
                int ly, lm, ld; bool leap;
                LunarOf(d, out ly, out lm, out leap, out ld);
                return !leap && lm == it.LunarMonth && ld == it.LunarDay;
            }
            DateTime end = it.EndDate > it.Date ? it.EndDate : it.Date;
            return d >= it.Date && d <= end;
        }

        // 下一次未开始的发生日（agenda_next 用）：d>today 命中；d==today 时全天条目命中，
        // 带时间条目仅当未到点（HH:mm 转分钟比较，避免 "9:30" 字典序误判）；370 天找不到返回 false
        public static bool NextOccurrence(Item it, DateTime today, DateTime now, out DateTime hit)
        {
            int nowMin = now.Hour * 60 + now.Minute;
            for (DateTime d = today.Date; d <= today.Date.AddDays(370); d = d.AddDays(1))
            {
                if (!OccursOn(it, d)) continue;
                if (d > today.Date) { hit = d; return true; }
                if (it.Time == null) { hit = d; return true; }
                int colon = it.Time.IndexOf(':');
                int hh, mm;
                if (!int.TryParse(it.Time.Substring(0, colon), out hh) || !int.TryParse(it.Time.Substring(colon + 1), out mm))
                {
                    hit = d; return true; // 时间串异常（理论上不会）→ 保守按未开始
                }
                if (hh * 60 + mm > nowMin) { hit = d; return true; }
            }
            hit = DateTime.MinValue;
            return false;
        }

        // 时间前缀正文（与主程序 LineText 对称）
        public static string LineText(Item it) { return it.Time != null ? it.Time + " " + it.Text : it.Text; }

        // yyyy-MM-dd（InvariantCulture 机器可读格式统一入口）
        public static string ItDate(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        // ============================ 写侧（M2）============================

        // Main application and bridge use the same on-disk representation.
        public static string BuildLine(Item it)
        {
            return it.Build();
        }

        // 去重身份：语义相同即重复（别名/补位差异不算新日程）；AdvanceDays 参与身份
        // （提醒策略不同）。时间已校验为 H:mm 或 HH:mm，按两位小时比较，标题保留大小写。
        public static string Identity(Item it)
        {
            var sb = new StringBuilder();
            if (it.Countdown) sb.Append("cd:").Append(it.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            else if (it.LunarMonth > 0) sb.Append("lu:").Append(it.LunarMonth).Append('-').Append(it.LunarDay);
            else if (it.SolarMonth > 0) sb.Append("yr:").Append(it.SolarMonth).Append('-').Append(it.SolarDay);
            else sb.Append("on:").Append(it.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('~')
                   .Append(it.IsMultiDay ? it.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "");
            sb.Append('|').Append(it.Time == null ? "" : it.Time.PadLeft(5, '0')).Append('|').Append(it.Text).Append('|').Append(it.AdvanceDays);
            return sb.ToString();
        }

        // 原始行读取（保留注释/空行——写操作只动目标行）。
        // 审查 T02：区分"文件不存在"（合法新装，返回空集由写入方建目录）与
        // "读取失败"（文件在但被占用/IO 错误——必须中止写操作，不得把读失败
        // 当成空文件去覆盖真实数据）。失败返回 null
        public static List<string> TryReadRawLines(out byte[] original, out string error)
        {
            original = null;
            error = null;
            try
            {
                original = LocalDataFile.ReadOptional(AgendaPath());
                return AgendaFile.Lines(original);
            }
            catch (DecoderFallbackException) { error = "文件编码错误，请先检查 agenda.txt 并保存为 UTF-8。"; }
            catch (Exception ex) { error = ex.Message; }
            return null;
        }

        public static List<string> ReadRawLines()
        {
            byte[] original; string err;
            List<string> lines = TryReadRawLines(out original, out err);
            if (lines == null) throw new IOException("读取 agenda.txt 失败，请检查文件占用或权限后重试：" + err);
            return lines;
        }

        public static IDisposable TryAcquireFileLock(out bool acquired)
        {
            bool abandoned;
            return AgendaFileLock.TryAcquire(out acquired, out abandoned);
        }

        // 调用方在同一次持锁操作中读取原始字节、合并并提交。
        public static void WriteRawLines(List<string> lines, byte[] original)
        {
            AgendaFile.ReplaceLines(AgendaPath(), lines, original);
        }

        // 新文件表头（镜像主程序 EnsureFile 注释）
        public static readonly string[] FreshFileHeader = {
            "# 日程备忘（每行一条）：",
            "#   2026-11-05|提交周报        一次性日程",
            "#   每年 05-20|结婚纪念日      公历每年重复",
            "#   农历 08-15|妈妈生日        农历每年重复",
            "#   倒数 2027-06-07|高考       倒数日（卡片/清单显示倒计时，当天弹提醒）",
            "#   2026-01-01 2026-01-05|出差 跨天日程（区间内每天显示，可带时间提醒）",
            "#   提前 3 2027-06-07|高考     提前 3 天弹提醒（也可加在 倒数/每年 前面）",
            "# 内容开头可带时间：2026-11-05|15:00 例会 → 当天 15:00 弹提醒",
        };
    }

    // ============================ 主时区（审查 T12）============================

    // 与桌面端对齐的"今天/现在"：读 settings.ini 的 MainTzId + MainTzFollowSystem
    // （60s 节流），失效/缺失回退北京时间——此前 bridge 用系统 DateTime.Now，跨日
    // 时区下默认窗口与桌面差一天。Z4：跟随桌面端的主时区「跟随系统」选项（旧版
    // MainTzId=Local 别名同样支持），且节流窗口过期后强制重新解析时区，长驻的
    // bridge 进程也能跟上 Windows 运行中改时区
    internal static class MainTz
    {
        private static TimeZoneInfo _zone;
        private static string _requested;
        private static string _idCache;
        private static bool _followCache;               // Z4：MainTzFollowSystem 的解析缓存
        private static DateTime _idReadAt = DateTime.MinValue;

        internal static DateTime Now
        {
            get
            {
                TimeZoneInfo z = Zone;
                return z != null ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, z) : DateTime.Now;
            }
        }

        // 响应标注时区来源，AI 与用户能看到列表按哪个"今天"展开
        internal static string Label
        {
            get
            {
                string id = EffectiveId();
                return id == "Local" ? "本机时区" : id;
            }
        }

        // Z4：生效时区 Id 访问器（自测断言用——跟随模式下应等于本机时区 Id）
        internal static string ZoneId
        {
            get { TimeZoneInfo z = Zone; return z != null ? z.Id : ""; }
        }

        // 生效的时区 Id：未配置时与桌面端同默认（审查 R08——此前 bridge 回退系统时区、
        // GUI 回退北京时间，同一台机器两边"今天"可能差一天）
        private static string EffectiveId()
        {
            string id = ReadMainTzId();
            // Z4：跟随系统或旧版 "Local" 别名 → 与桌面 MainClock 一致走本机时区
            if (_followCache || id == "Local") return "Local";
            return string.IsNullOrEmpty(id) ? "China Standard Time" : id;
        }

        private static TimeZoneInfo Zone
        {
            get
            {
                string id = EffectiveId();
                if (_zone == null || _requested != id) { _requested = id; _zone = Resolve(id); }
                return _zone;
            }
        }

        // 缺少设定键表示使用默认时区。临时读取失败则保留上次成功加载的整组选择。
        private static string ReadMainTzId()
        {
            if ((DateTime.UtcNow - _idReadAt).TotalSeconds < 60 && _idCache != null) return _idCache;
            _idReadAt = DateTime.UtcNow;
            _requested = null;
            try
            {
                string ini = Path.Combine(AgendaCore.DataDir(), "settings.ini");
                string id = "";
                bool follow = false;
                foreach (string raw in AgendaFile.Lines(LocalDataFile.ReadOptional(ini)))
                {
                    int split = raw.IndexOf('=');
                    if (split <= 0) continue;
                    string key = raw.Substring(0, split).Trim();
                    string value = raw.Substring(split + 1).Trim();
                    if (key == "MainTzId") id = value;
                    else if (key == "MainTzFollowSystem")
                        follow = value.Equals("True", StringComparison.OrdinalIgnoreCase) || value == "1";
                }
                _idCache = id;
                _followCache = follow;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (DecoderFallbackException) { }
            return _idCache ?? "";
        }

        internal static void ExpireForTest() { _idReadAt = DateTime.MinValue; }
        internal static void ResetForTest() { ExpireForTest(); _idCache = null; _requested = null; _zone = null; _followCache = false; }

        private static TimeZoneInfo Resolve(string id)
        {
            if (id == "Local")
            {
                // Z4：.NET 进程内缓存 TimeZoneInfo.Local，先清缓存才能读到运行中被改的
                // Windows 时区
                try { TimeZoneInfo.ClearCachedData(); return TimeZoneInfo.Local; } catch { return null; }
            }
            // 与桌面 MainClock 同策略（审查 R08）：配置的 Id 失效 → 北京时间 → UTC，
            // 不再各自回退不同时区
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
            try { return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"); } catch { }
            try { return TimeZoneInfo.Utc; } catch { return TimeZoneInfo.Local; }
        }
    }

    // ============================ MCP 工具（M1 读侧三个）============================

    internal static class AgendaTools
    {
        // tools/list 静态描述（JSON 字面量；inputSchema 供宿主 UI/AI 生成结构化入参）
        private const string ToolsJson =
            "[" +
            "{" +
            "\"name\":\"agenda_list\"," +
            "\"description\":\"查询刻豆日程。返回日期窗口内的全部日程（一次性/跨天区间/公历每年/农历每年自动展开到发生日）与全部未来倒数日；窗口超过 60 天自动截断到 60 天并提示。每条附 ref（agenda.txt 原始行），供写入类工具精确定位。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{" +
            "\"from\":{\"type\":\"string\",\"description\":\"起始日期，格式 yyyy-MM-dd，默认今天\"}," +
            "\"to\":{\"type\":\"string\",\"description\":\"结束日期（含当天），格式 yyyy-MM-dd，默认 from+6 天\"}," +
            "\"kind\":{\"type\":\"string\",\"enum\":[\"all\",\"once\",\"yearly\",\"lunar\",\"countdown\"],\"description\":\"类型过滤，默认 all\"}" +
            "}}}," +
            "{" +
            "\"name\":\"agenda_search\"," +
            "\"description\":\"在全部日程/倒数日里按关键词搜索（匹配内容文本，不分大小写）。每条附 ref（agenda.txt 原始行）。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{" +
            "\"query\":{\"type\":\"string\",\"description\":\"关键词\"}" +
            "},\"required\":[\"query\"]}}," +
            "{" +
            "\"name\":\"agenda_next\"," +
            "\"description\":\"下一条未开始的日程（今天带时间且时间已过的不算，全天条目今天即算）。倒数日不参与本工具。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}," +
            "{" +
            "\"name\":\"agenda_add\"," +
            "\"description\":\"新增日程/倒数日到刻豆。语义重复（同日期+同时间+同内容）会拒绝并返回现有条目 ref；dry_run=true 只预览规范行不写入。写入后主程序 15 秒内自动感知并参与提醒。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{" +
            "\"date\":{\"type\":\"string\",\"description\":\"日期 yyyy-MM-dd（必填）；倒数日=目标日\"}," +
            "\"text\":{\"type\":\"string\",\"description\":\"内容（必填），不可含 | 或换行；提醒时刻请用 time 参数\"}," +
            "\"time\":{\"type\":\"string\",\"description\":\"提醒时刻 HH:mm（可选），如 15:00\"}," +
            "\"end_date\":{\"type\":\"string\",\"description\":\"结束日期 yyyy-MM-dd（可选，跨天日程）；传与 date 相同值=单日\"}," +
            "\"recurrence\":{\"type\":\"string\",\"enum\":[\"none\",\"solar_yearly\",\"lunar_yearly\"],\"description\":\"重复：none=一次性（默认），solar_yearly=公历每年，lunar_yearly=农历每年\"}," +
            "\"countdown\":{\"type\":\"boolean\",\"description\":\"true=倒数日（目标日弹提醒+显示倒计时），与 recurrence 互斥\"}," +
            "\"advance_days\":{\"type\":\"integer\",\"description\":\"提前 N 天提醒 1~30（可选，0=无）\"}," +
            "\"dry_run\":{\"type\":\"boolean\",\"description\":\"true=只返回将写入的规范行，不落盘\"}" +
            "},\"required\":[\"date\",\"text\"]}}," +
            "{" +
            "\"name\":\"agenda_delete\"," +
            "\"description\":\"删除日程。优先用 ref（读侧工具返回的原始行）精确定位；或用 query 关键词——命中多条时拒绝并列出候选。同内容重复行一并移除。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{" +
            "\"ref\":{\"type\":\"string\",\"description\":\"agenda.txt 原始行（来自读侧工具的 ref 字段）\"}," +
            "\"query\":{\"type\":\"string\",\"description\":\"内容关键词（仅命中 1 条时执行）\"}," +
            "\"dry_run\":{\"type\":\"boolean\",\"description\":\"true=只返回将删除的行，不落盘\"}" +
            "}}}," +
            "{" +
            "\"name\":\"agenda_update\"," +
            "\"description\":\"修改日程：先用 ref 或唯一命中的 query 定位，再传入要改的字段（未传字段保持不变）。改后若与另一条语义重复会拒绝。time 传空串清除时间；advance_days 传 0 清除提前提醒；跨天改单日传 end_date=date 或 end_date=空串；每年/农历日程转倒数或一次性日程时需给 date。\",\"inputSchema\":{\"type\":\"object\",\"properties\":{" +
            "\"ref\":{\"type\":\"string\",\"description\":\"agenda.txt 原始行（来自读侧工具）\"}," +
            "\"query\":{\"type\":\"string\",\"description\":\"内容关键词（仅命中 1 条时执行）\"}," +
            "\"date\":{\"type\":\"string\",\"description\":\"新日期 yyyy-MM-dd\"}," +
            "\"time\":{\"type\":\"string\",\"description\":\"新提醒时刻 HH:mm；空串=清除\"}," +
            "\"text\":{\"type\":\"string\",\"description\":\"新内容，不可含 | 或换行\"}," +
            "\"end_date\":{\"type\":\"string\",\"description\":\"新结束日期 yyyy-MM-dd（跨天）；空串=改为单日；未传=保持不变\"}," +
            "\"recurrence\":{\"type\":\"string\",\"enum\":[\"none\",\"solar_yearly\",\"lunar_yearly\"],\"description\":\"新重复规则\"}," +
            "\"countdown\":{\"type\":\"boolean\",\"description\":\"true=改为倒数日（与 recurrence 互斥）\"}," +
            "\"advance_days\":{\"type\":\"integer\",\"description\":\"提前 N 天 1~30；0=清除\"}," +
            "\"dry_run\":{\"type\":\"boolean\",\"description\":\"true=只返回新旧行对照，不落盘\"}" +
            "}}}" +
            "]";

        public static object Descriptors()
        {
            object parsed = Json.Parse(ToolsJson); // 复用 Json.Parse 预检字面量合法性
            return parsed is List<object> ? (List<object>)parsed : new List<object>();
        }

        // tools/call 入口：永远返回 MCP result（{"content":[text],"isError":bool}），
        // 输入错误也走 isError:true 的文本——调用方 AI 能读着错误自行修正，协议层不抛异常
        public static object Call(Dictionary<string, object> p)
        {
            string name = Json.Str(p, "name");
            var args = Json.Obj(Json.Val(p, "arguments"));
            string text;
            bool err = false;
            try
            {
                if (p != null && p.ContainsKey("arguments") && args == null)
                { text = "参数错误：arguments 需要对象。"; err = true; }
                else if (!ValidArgumentTypes(args, out text)) err = true;
                else if (name == "agenda_list") text = ToolList(args, out err);
                else if (name == "agenda_search") text = ToolSearch(args, out err);
                else if (name == "agenda_next") text = ToolNext();
                else if (name == "agenda_add") text = ToolAdd(args, out err);
                else if (name == "agenda_delete") text = ToolDelete(args, out err);
                else if (name == "agenda_update") text = ToolUpdate(args, out err);
                else { text = "未知工具：" + (name ?? "(null)") + "。可用工具：agenda_list / agenda_search / agenda_next / agenda_add / agenda_delete / agenda_update"; err = true; }
            }
            catch (Exception ex)
            {
                text = "工具执行失败：" + ex.Message;
                err = true;
            }
            var item = new Dictionary<string, object>();
            item["type"] = "text";
            item["text"] = text;
            var content = new List<object>();
            content.Add(item);
            var r = new Dictionary<string, object>();
            r["content"] = content;
            r["isError"] = err;
            return r;
        }

        // Json.Str 对类型错误和缺省都会返回 null。写入前先区分两者，避免误用默认值。
        private static bool ValidArgumentTypes(Dictionary<string, object> args, out string error)
        {
            error = null;
            if (args == null) return true;
            foreach (var field in args)
                switch (field.Key)
                {
                    case "date": case "time": case "end_date": case "recurrence": case "text":
                    case "from": case "to": case "kind": case "query": case "ref":
                        if (field.Value is string) break;
                        error = "参数错误：" + field.Key + " 需要字符串。";
                        return false;
                    case "advance_days":
                        if (field.Value is double) break;
                        error = "参数错误：advance_days 需要 0 到 30 的整数。";
                        return false;
                }
            return true;
        }

        // 自测直调薄封装：绕过 MCP 信封只看文本
        public static string CallText(string name, Dictionary<string, object> args)
        {
            var p = new Dictionary<string, object>();
            p["name"] = name;
            p["arguments"] = args;
            var rd = (Dictionary<string, object>)Call(p);
            var content = (List<object>)rd["content"];
            return (string)((Dictionary<string, object>)content[0])["text"];
        }

        // ---- agenda_list ----
        // 参数错误走 err=true（isError:true，调用方 AI 读文本自行修正）；空结果不算错误

        private static string ToolList(Dictionary<string, object> args, out bool err)
        {
            err = false;
            DateTime today = MainTz.Now.Date; // 主时区（审查 T12：与桌面端同源，不再用系统 DateTime.Today）
            DateTime from = today, to = today.AddDays(6);
            string fromErr;
            bool fromGiven = !string.IsNullOrEmpty(Json.Str(args, "from"));
            bool toGiven = !string.IsNullOrEmpty(Json.Str(args, "to"));
            if (!TryArgDate(args, "from", ref from, out fromErr)) { err = true; return fromErr; }
            if (!TryArgDate(args, "to", ref to, out fromErr)) { err = true; return fromErr; }
            if (fromGiven && !toGiven) to = from.AddDays(6); // 缺省窗口跟随显式 from
            if (to < from) { err = true; return "参数错误：to(" + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ") 早于 from(" + from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")。"; }
            string clipped = null;
            if ((to - from).TotalDays > 59) { to = from.AddDays(59); clipped = "（窗口超 60 天，已截断至 " + to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "）"; }

            string kind = Json.Str(args, "kind");
            if (string.IsNullOrEmpty(kind)) kind = "all";
            if (kind != "all" && kind != "once" && kind != "yearly" && kind != "lunar" && kind != "countdown")
            {
                err = true;
                return "参数错误：kind 只支持 all/once/yearly/lunar/countdown，收到 \"" + kind + "\"。";
            }

            List<AgendaCore.Item> items = AgendaCore.LoadAll();
            var sb = new StringBuilder();

            if (kind == "countdown")
            {
                AppendCountdowns(sb, items, true);
                return sb.Length == 0 ? "无未来倒数日。" : sb.ToString();
            }

            sb.Append("日程 ").Append(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(" ~ ").Append(to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
              .Append("（kind=").Append(kind).Append("，时区=").Append(MainTz.Label).Append("）").AppendLine(clipped ?? "");
            int n = 0;
            foreach (AgendaCore.Item it in items)
            {
                if (it.Countdown) continue;
                if (kind == "once" && it.Yearly) continue; // once 含跨天（同属一次性日程家族）
                if (kind == "yearly" && it.SolarMonth <= 0) continue;
                if (kind == "lunar" && it.LunarMonth <= 0) continue;
                List<DateTime> occ = AgendaCore.Occurrences(it, from, to);
                foreach (DateTime d in occ) { AppendRow(sb, ++n, it, d); }
            }
            if (n == 0) sb.Append("窗口内无日程。");
            if (kind == "all") AppendCountdowns(sb, items, false);
            return sb.ToString();
        }

        // 倒数日段（不限窗口，未来目标全部列出；showTitle=false 时仅在有内容时输出）
        private static void AppendCountdowns(StringBuilder sb, List<AgendaCore.Item> items, bool standalone)
        {
            DateTime today = MainTz.Now.Date; // 主时区（审查 T12）
            var hit = new List<AgendaCore.Item>();
            foreach (AgendaCore.Item it in items)
                if (it.Countdown && it.Date >= today) hit.Add(it);
            if (hit.Count == 0) return;
            if (standalone) sb.Append("倒数日（剩余天数）：");
            else sb.Append("倒数日：");
            sb.AppendLine();
            foreach (AgendaCore.Item it in hit)
            {
                int left = (int)(it.Date - today).TotalDays;
                sb.Append("- ").Append(it.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(" ").Append(it.Text)
                  .Append("（剩余 ").Append(left).Append(left == 1 ? " 天）" : " 天）");
                if (it.AdvanceDays > 0) sb.Append(" [提前").Append(it.AdvanceDays).Append("天提醒]");
                sb.AppendLine();
                sb.Append("  ref=").Append(it.Raw).AppendLine();
            }
        }

        // 单行条目渲染：日期(星期) 时间 内容 [类型标记] + ref
        private static void AppendRow(StringBuilder sb, int n, AgendaCore.Item it, DateTime d)
        {
            sb.Append(n).Append(". ");
            if (it.IsMultiDay)
                sb.Append(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append("~").Append(it.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            else
                sb.Append(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            sb.Append('(').Append(WeekCn(d)).Append(") ");
            if (it.Time != null) sb.Append(it.Time).Append(' ');
            sb.Append(it.Text);
            sb.Append(" [");
            if (it.Yearly) sb.Append(it.LunarMonth > 0 ? "农历每年 " + it.LunarMonth.ToString("00-") + it.LunarDay.ToString("00")
                                                     : "每年公历 " + it.SolarMonth.ToString("00-") + it.SolarDay.ToString("00"));
            else if (it.IsMultiDay) sb.Append("跨天");
            else sb.Append("一次性");
            sb.Append(']');
            if (it.AdvanceDays > 0) sb.Append(" [提前").Append(it.AdvanceDays).Append("天提醒]");
            sb.AppendLine();
            sb.Append("   ref=").Append(it.Raw).AppendLine();
        }

        private static string WeekCn(DateTime d) { return "日一二三四五六"[(int)d.DayOfWeek].ToString(); }

        // HH:mm → 分钟（null/异常按当天最末，供同日排序；全天条目排在带时间条目之后）
        private static int TimeMinutes(string t)
        {
            if (t == null) return 24 * 60;
            int colon = t.IndexOf(':');
            int hh, mm;
            if (colon <= 0 || !int.TryParse(t.Substring(0, colon), out hh) || !int.TryParse(t.Substring(colon + 1), out mm)) return 24 * 60;
            return hh * 60 + mm;
        }

        private static bool TryArgDate(Dictionary<string, object> args, string key, ref DateTime val, out string err)
        {
            err = null;
            string s = Json.Str(args, key);
            if (string.IsNullOrEmpty(s)) return true; // 缺省 → 保持调用方默认
            DateTime d;
            if (!DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            {
                err = "参数错误：" + key + " 需为 yyyy-MM-dd 格式（如 2026-12-01），收到 \"" + s + "\"。不接受自然语言日期。";
                return false;
            }
            val = d;
            return true;
        }

        // ---- agenda_search ----

        private static string ToolSearch(Dictionary<string, object> args, out bool err)
        {
            err = false;
            // C2：query 与 agenda_delete/agenda_update 的选择器同语义——缺省报必填，
            // 去除首尾空白后为空报参数错误（此前纯空白会匹配全部标题返回整表）
            string selErr;
            string q;
            if (!Selector(args, "query", out q, out selErr)) { err = true; return selErr; }
            if (q == null) { err = true; return "参数错误：query 必填（关键词）。"; }
            List<AgendaCore.Item> items = AgendaCore.LoadAll();
            var sb = new StringBuilder();
            int n = 0;
            foreach (AgendaCore.Item it in items)
            {
                if (it.Text.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                n++;
                if (it.Countdown)
                {
                    int left = (int)(it.Date - MainTz.Now.Date).TotalDays;
                    sb.Append(n).Append(". ").Append(it.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(" ").Append(it.Text)
                      .Append(" [倒数日").Append(left >= 0 ? " 剩余" + left + "天" : " 已过期]").AppendLine("]");
                }
                else
                {
                    List<DateTime> occ = AgendaCore.Occurrences(it, MainTz.Now.Date, MainTz.Now.Date.AddDays(370));
                    string when = occ.Count > 0 ? occ[0].ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : it.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    sb.Append(n).Append(". ").Append(when);
                    if (it.IsMultiDay) sb.Append("~").Append(it.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (it.Time != null) sb.Append(' ').Append(it.Time);
                    sb.Append(' ').Append(it.Text).Append(" [").Append(it.Yearly ? (it.LunarMonth > 0 ? "农历每年" : "每年公历") : (it.IsMultiDay ? "跨天" : "一次性")).AppendLine("]");
                }
                sb.Append("   ref=").Append(it.Raw).AppendLine();
            }
            return n == 0 ? "无匹配日程：\"" + q + "\"。" : sb.ToString();
        }

        // ---- agenda_next ----

        private static string ToolNext()
        {
            DateTime now = MainTz.Now; // 主时区（审查 T12）
            DateTime today = now.Date;
            AgendaCore.Item best = null;
            DateTime bestD = DateTime.MinValue;
            foreach (AgendaCore.Item it in AgendaCore.LoadAll())
            {
                if (it.Countdown) continue;
                DateTime hit;
                if (!AgendaCore.NextOccurrence(it, today, now, out hit)) continue;
                // 同日多条比较时刻（审查 T12：此前只比日期+文件序号，18:00 排在 09:00 前）；
                // 全天条目按当天最末（9999 分钟）排在带时间条目之后，再按文件顺序稳定
                if (best == null || hit < bestD
                    || (hit == bestD && TimeMinutes(it.Time) < TimeMinutes(best.Time))
                    || (hit == bestD && TimeMinutes(it.Time) == TimeMinutes(best.Time) && it.Seq < best.Seq))
                { best = it; bestD = hit; }
            }
            if (best == null) return "近期（370 天内）没有日程。";
            var sb = new StringBuilder("下一条日程：");
            sb.AppendLine();
            AppendRow(sb, 1, best, bestD);
            int days = (int)(bestD - today).TotalDays;
            sb.Append("距今天 ").Append(days == 0 ? "0（今天）" : days.ToString());
            if (best.Time != null) sb.Append("，").Append(best.Time).Append(" 开始");
            sb.Append("。");
            return sb.ToString();
        }

        // ============================ 写侧（M2）============================
        // 全部写操作走：参数校验 → 规范行 → 语义去重 → 原子写。输入错误一律 err=true 的
        // 可读文本（调用方 AI 自行修正），成功返回 ref 供后续 update/delete。

        private static readonly Regex TimeArgRx = new Regex("^(\\d{1,2}):(\\d{2})$", RegexOptions.Compiled);

        // 必填日期
        private static bool NeedDate(Dictionary<string, object> args, string key, ref DateTime val, out string err)
        {
            err = null;
            string s = Json.Str(args, key);
            if (string.IsNullOrEmpty(s)) { err = "参数错误：" + key + " 必填，格式 yyyy-MM-dd（如 2026-12-01）。不接受自然语言日期。"; return false; }
            DateTime d;
            if (!DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            {
                err = "参数错误：" + key + " 需为 yyyy-MM-dd 格式，收到 \"" + s + "\"。不接受自然语言日期。";
                return false;
            }
            val = d;
            return true;
        }

        // 内容：必填、无 |、无换行、长度上限 200
        private static bool NeedText(Dictionary<string, object> args, string key, string fallback, out string val, out string err)
        {
            err = null;
            string s = Json.Str(args, key);
            if (s == null) { val = fallback; return true; }        // update 未传 → 继承旧值
            s = s.Trim();
            if (s.Length == 0) { err = "参数错误：" + key + " 必填（日程内容）。"; val = null; return false; }
            if (s.IndexOf('|') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0)
            {
                err = "参数错误：" + key + " 不能包含 | 或换行（agenda.txt 以 | 分隔日期与内容，一行一条）。";
                val = null; return false;
            }
            if (s.Length > 200) { err = "参数错误：" + key + " 过长（上限 200 字符）。"; val = null; return false; }
            val = s;
            return true;
        }

        // HH:mm（规范化两位；空串=清除）
        private static bool TimeArg(Dictionary<string, object> args, string fallback, out string val, out string err)
        {
            err = null;
            string s = Json.Str(args, "time");
            if (s == null) { val = fallback; return true; }        // 未传 → 继承
            s = s.Trim();
            if (s.Length == 0) { val = null; return true; }        // 显式空串 → 清除
            Match m = TimeArgRx.Match(s);
            int hh, mm;
            if (!m.Success || !int.TryParse(m.Groups[1].Value, out hh) || !int.TryParse(m.Groups[2].Value, out mm)
                || hh > 23 || mm > 59)
            {
                err = "参数错误：time 需为 HH:mm 24 小时制（如 09:30 / 15:00），收到 \"" + s + "\"。";
                val = null; return false;
            }
            val = hh.ToString("00") + ":" + mm.ToString("00");
            return true;
        }

        // advance_days：1~30；0=清除；缺省=继承
        private static bool AdvanceArg(Dictionary<string, object> args, int fallback, out int val, out string err)
        {
            err = null;
            object o = Json.Val(args, "advance_days");
            if (o == null) { val = fallback; return true; }
            double d = o is double ? (double)o : -1;
            if (d < 0 || d > 30 || d != Math.Floor(d)) { err = "参数错误：advance_days 需为 0~30 的整数（0=清除提前提醒）。"; val = 0; return false; }
            val = (int)d;
            return true;
        }

        // recurrence/countdown → 条目形态字段（更新基项）
        private static bool ShapeArg(Dictionary<string, object> args, AgendaCore.Item it, bool hasDate, out string err)
        {
            bool? countdown;
            if (!OptionalBool(args, "countdown", out countdown, out err)) return false;
            string rec = Json.Str(args, "recurrence");
            bool wasRecurring = it.Yearly;

            if (countdown == true && rec != null && rec != "none")
            { err = "参数错误：countdown 与 recurrence 互斥（倒数日本身就是一次性目标日）。"; return false; }
            if (rec != null && rec != "none" && rec != "solar_yearly" && rec != "lunar_yearly")
            { err = "参数错误：recurrence 只支持 none/solar_yearly/lunar_yearly，收到 \"" + rec + "\"。"; return false; }

            // 应用 countdown
            if (countdown.HasValue) it.Countdown = countdown.Value;
            if (it.Countdown)
            {
                if (wasRecurring && (!hasDate || it.Date == DateTime.MinValue))
                {
                    err = "参数错误：每年或农历重复日程转为倒数日时，必须明确提供有效目标日 date（yyyy-MM-dd）。";
                    return false;
                }
                it.LunarMonth = it.SolarMonth = -1;
                it.EndDate = DateTime.MinValue;
                return true;
            }

            // 应用 recurrence
            string eff = rec;
            if (eff == null) eff = it.LunarMonth > 0 ? "lunar_yearly" : (it.SolarMonth > 0 ? "solar_yearly" : "none");
            if (eff == "none")
            {
                if (wasRecurring && !hasDate)
                { err = "参数错误：从每年/农历/倒数转为一次性日程需同时提供 date（重复条目无具体日期可继承）。"; return false; }
                it.LunarMonth = it.SolarMonth = -1;
            }
            else if (eff == "solar_yearly")
            {
                if (!hasDate && it.SolarMonth <= 0)
                { err = "参数错误：solar_yearly 需提供 date（取其月/日）。"; return false; }
                if (hasDate) { it.SolarMonth = it.Date.Month; it.SolarDay = it.Date.Day; }
                it.LunarMonth = -1; it.Countdown = false;
            }
            else // lunar_yearly
            {
                if (!hasDate && it.LunarMonth <= 0)
                { err = "参数错误：lunar_yearly 需提供 date（按其公历日期换算当年农历月/日）。"; return false; }
                if (hasDate)
                {
                    int ly, lm, ld; bool leap;
                    AgendaCore.LunarOf(it.Date, out ly, out lm, out leap, out ld);
                    if (leap) { err = "参数错误：date 落在闰月，农历每年条目不支持闰月（闰月当天不匹配）。"; return false; }
                    it.LunarMonth = lm; it.LunarDay = ld;
                }
                it.SolarMonth = -1; it.Countdown = false;
            }
            return true;
        }

        private static bool OptionalBool(Dictionary<string, object> args, string key, out bool? value, out string error)
        {
            object raw;
            value = null;
            error = null;
            if (args == null || !args.TryGetValue(key, out raw)) return true;
            if (raw is bool) { value = (bool)raw; return true; }
            error = "参数错误：" + key + " 需为 JSON 布尔值 true 或 false。";
            return false;
        }

        // end_date 局部更新语义（审查 T12）：未传 → 保留旧值（跨天事件只改 text 不再
        // 误报"end_date 须为 yyyy-MM-dd"）；空串 → 清除跨天变单日；传值 → 校验后生效
        private static bool EndDateArg(Dictionary<string, object> args, AgendaCore.Item it, out string err)
        {
            err = null;
            string s = Json.Str(args, "end_date");
            if (s == null) return true;                                   // 未传 → 继承
            if (s.Trim().Length == 0) { it.EndDate = DateTime.MinValue; return true; } // 空串 → 清除
            DateTime d;
            if (!DateTime.TryParseExact(s.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            { err = "参数错误：end_date 需为 yyyy-MM-dd（传与 date 相同值或空串表示单日）。"; return false; }
            if (it.Countdown || it.Yearly) { err = "参数错误：end_date 仅用于一次性/跨天日程。"; return false; }
            if (d < it.Date) { err = "参数错误：end_date(" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ") 早于 date。"; return false; }
            it.EndDate = d;
            return true;
        }

        // ref / query → 定位原始行（Trim 精确匹配 ref；query 仅唯一命中时通过）。
        // 返回 null 表示已通过 err 返回失败原因；命中多条时 errText 带候选清单
        private static List<string> ResolveTargets(Dictionary<string, object> args, List<string> raw, out string err)
        {
            string reft, query;
            if (!Selector(args, "ref", out reft, out err) || !Selector(args, "query", out query, out err)) return null;
            if (reft != null && query != null)
            { err = "参数错误：ref 与 query 二选一（ref 精确、query 模糊）。"; return null; }
            if (reft == null && query == null)
            { err = "参数错误：需要 ref（读侧工具返回的原始行）或 query（内容关键词）。"; return null; }

            if (reft != null)
            {
                if (AgendaCore.ParseLine(reft) == null)
                { err = "该行不是 MCP 可管理的日程，请使用 agenda_list 或 agenda_search 返回的 ref。"; return null; }
                List<string> hits = raw.FindAll(delegate(string l) { return l.Trim() == reft; });
                if (hits.Count == 0)
                { err = "未找到该行（可能已被删除或改动）。当前相近行可用 agenda_list / agenda_search 重新获取。"; return null; }
                return hits;
            }
            // query：在解析后的条目里按内容找（含倒数日）
            List<AgendaCore.Item> items = AgendaCore.ParseLines(raw);
            List<AgendaCore.Item> cand = items.FindAll(delegate(AgendaCore.Item it2) { return it2.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; });
            if (cand.Count == 0) { err = "无匹配日程：\"" + query + "\"。"; return null; }
            if (cand.Count > 1)
            {
                var sb = new StringBuilder("query 命中 ").Append(cand.Count).Append(" 条，为防误删请改用 ref 精确定位其一：");
                sb.AppendLine();
                foreach (AgendaCore.Item it2 in cand) sb.Append("- ref=").Append(it2.Raw).AppendLine();
                err = sb.ToString();
                return null;
            }
            string target = cand[0].Raw;
            return raw.FindAll(delegate(string l) { return l.Trim() == target; });
        }

        private static bool Selector(Dictionary<string, object> args, string key, out string value, out string error)
        {
            value = null;
            error = null;
            object raw;
            if (args == null || !args.TryGetValue(key, out raw)) return true;
            string text = raw as string;
            if (text != null && (value = text.Trim()).Length > 0) return true;
            error = "参数错误：" + key + " 需为去除首尾空白后仍非空的字符串。";
            return false;
        }

        // ---- agenda_add ----

        private static string ToolAdd(Dictionary<string, object> args, out bool err)
        {
            err = false;
            var it = new AgendaCore.Item();
            string e;
            bool? dry;
            if (!OptionalBool(args, "dry_run", out dry, out e)) { err = true; return e; }
            if (!NeedDate(args, "date", ref it.Date, out e)) { err = true; return e; }
            string text;
            if (!NeedText(args, "text", null, out text, out e)) { err = true; return e; }
            it.Text = text;
            if (!TimeArg(args, null, out it.Time, out e)) { err = true; return e; }
            if (!AdvanceArg(args, 0, out it.AdvanceDays, out e)) { err = true; return e; }
            if (!ShapeArg(args, it, true, out e)) { err = true; return e; }
            if (!EndDateArg(args, it, out e)) { err = true; return e; }
            if (it.Text == null || it.Text.Length == 0) { err = true; return "参数错误：text 不能为空。"; }

            string line;
            if (!it.TryBuild(AgendaCore.ParseLine, out line, out e)) { err = true; return "参数错误：" + e; }

            // 读-改-写事务全程持锁（审查 R01）：此前读取在锁外，两个并发 add 各自
            // 基于同一旧版本追加再依次写入，后写覆盖先写（丢日程）
            bool lockOk;
            using (IDisposable lk = AgendaCore.TryAcquireFileLock(out lockOk))
            {
                if (!lockOk) { err = true; return "agenda.txt 正被其他写入方占用，本次操作未执行，请稍后重试。"; }

                byte[] original; string readErr;
                List<string> raw = AgendaCore.TryReadRawLines(out original, out readErr);
                if (raw == null) { err = true; return "读取 agenda.txt 失败，未写入：" + readErr; }
                // 语义去重（别名/补位差异视为同一条）
                string id = AgendaCore.Identity(it);
                foreach (AgendaCore.Item old in AgendaCore.ParseLines(raw))
                {
                    if (AgendaCore.Identity(old) == id)
                    {
                        err = true;
                        return "已存在语义相同的日程，未重复写入。\n现有条目 ref=" + old.Raw
                            + "\n如需修改请用 agenda_update(ref=...)。";
                    }
                }

                if (dry == true) return "dry_run 预览（未写入）：\n行：" + line + "\nref=" + line;

                bool fresh = original == null;
                if (fresh) raw.AddRange(AgendaCore.FreshFileHeader);
                raw.Add(line);
                AgendaCore.WriteRawLines(raw, original);
                return "已写入。" + (fresh ? "（原文件不存在，已按格式规范新建）" : "")
                    + "\n行：" + line + "\nref=" + line
                    + "\n主程序若在运行，15 秒内自动感知并参与提醒。";
            }
        }

        // ---- agenda_delete ----

        private static string ToolDelete(Dictionary<string, object> args, out bool err)
        {
            err = false;
            string e;
            bool? dry;
            if (!OptionalBool(args, "dry_run", out dry, out e)) { err = true; return e; }
            bool lockOk;
            using (IDisposable lk = AgendaCore.TryAcquireFileLock(out lockOk))
            {
                if (!lockOk) { err = true; return "agenda.txt 正被其他写入方占用，本次操作未执行，请稍后重试。"; } // 审查 R01：全程持锁
                byte[] original; string readErr;
                List<string> raw = AgendaCore.TryReadRawLines(out original, out readErr);
                if (raw == null) { err = true; return "读取 agenda.txt 失败，未删除：" + readErr; } // 审查 T02：不把读失败当空文件
                List<string> hits = ResolveTargets(args, raw, out e);
                if (e != null) { err = true; return e; }
                string preview = string.Join("\n", hits.ToArray());

                if (dry == true) return "dry_run 预览（未删除）：\n" + preview;
                raw.RemoveAll(delegate(string l) { return hits.Contains(l.Trim()) || hits.Contains(l); });
                AgendaCore.WriteRawLines(raw, original);
                return "已删除 " + hits.Count + " 条：\n" + preview
                    + "\n主程序若在运行，15 秒内自动感知。";
            }
        }

        // ---- agenda_update ----

        private static string ToolUpdate(Dictionary<string, object> args, out bool err)
        {
            err = false;
            string e;
            bool? dry;
            if (!OptionalBool(args, "dry_run", out dry, out e)) { err = true; return e; }
            bool lockOk;
            using (IDisposable lk = AgendaCore.TryAcquireFileLock(out lockOk))
            {
                if (!lockOk) { err = true; return "agenda.txt 正被其他写入方占用，本次操作未执行，请稍后重试。"; } // 审查 R01：全程持锁
                byte[] original; string readErr;
                List<string> raw = AgendaCore.TryReadRawLines(out original, out readErr);
                if (raw == null) { err = true; return "读取 agenda.txt 失败，未更新：" + readErr; } // 审查 T02
                List<string> hits = ResolveTargets(args, raw, out e);
                if (e != null) { err = true; return e; }
                string oldLine = hits[0].Trim();

                AgendaCore.Item old = AgendaCore.ParseLine(oldLine);
                if (old == null) { err = true; return "定位行已无法解析（可能被手工改动），请用 agenda_list 重新获取。"; }

                // 基于旧行构造新条目：显式参数覆盖，未传字段继承
                var it = new AgendaCore.Item();
                it.Date = old.Date; it.EndDate = old.EndDate;
                it.LunarMonth = old.LunarMonth; it.LunarDay = old.LunarDay;
                it.SolarMonth = old.SolarMonth; it.SolarDay = old.SolarDay;
                it.Countdown = old.Countdown; it.AdvanceDays = old.AdvanceDays;
                it.Text = old.Text; it.Time = old.Time;

                bool hasDate = args.ContainsKey("date");
                if (hasDate && !NeedDate(args, "date", ref it.Date, out e)) { err = true; return e; }
                if (it.Countdown || it.Yearly) it.EndDate = DateTime.MinValue; // 形态转换后旧区间失效，待 EndDateArg 重设
                string text;
                if (!NeedText(args, "text", old.Text, out text, out e)) { err = true; return e; }
                if (text != null && text.Length > 0) it.Text = text;
                if (!TimeArg(args, old.Time, out it.Time, out e)) { err = true; return e; }
                if (!AdvanceArg(args, old.AdvanceDays, out it.AdvanceDays, out e)) { err = true; return e; }
                if (!ShapeArg(args, it, hasDate, out e)) { err = true; return e; }
                if (!EndDateArg(args, it, out e)) { err = true; return e; }
                if (it.Text == null || it.Text.Length == 0) { err = true; return "参数错误：text 不能为空（空串仅用于清除 time）。"; }
                // 开始日期越过原结束日期时不再静默清空跨天（复审小项）——要求显式确认语义
                if (!it.Countdown && !it.Yearly && it.EndDate != DateTime.MinValue && it.EndDate < it.Date)
                {
                    err = true;
                    return "参数错误：新 date(" + AgendaCore.ItDate(it.Date) + ") 晚于原 end_date("
                        + AgendaCore.ItDate(it.EndDate) + ")。请传 end_date=新结束日期保持跨天，或传 end_date=\"\" 明确改为单日。";
                }

                string newLine;
                if (!it.TryBuild(AgendaCore.ParseLine, out newLine, out e)) { err = true; return "参数错误：" + e; }

                // 与“其他”条目的语义去重（自己除外）
                string id = AgendaCore.Identity(it);
                foreach (AgendaCore.Item other in AgendaCore.ParseLines(raw))
                {
                    if (other.Raw == oldLine) continue;
                    if (AgendaCore.Identity(other) == id)
                    { err = true; return "修改后与现有条目语义重复，未写入。\n现有条目 ref=" + other.Raw; }
                }

                if (dry == true) return "dry_run 预览（未写入）：\n旧行：" + oldLine + "\n新行：" + newLine;
                if (newLine == oldLine) return "内容无变化（新行与旧行相同），未写入。";

                bool replaced = false;
                List<string> next = new List<string>();
                foreach (string l in raw)
                {
                    if (!replaced && hits.Contains(l)) { next.Add(newLine); replaced = true; continue; } // 重复行合并为一条
                    if (!hits.Contains(l)) next.Add(l);
                }
                AgendaCore.WriteRawLines(next, original);
                return "已更新。\n旧行：" + oldLine + "\n新行：" + newLine + "\nref=" + newLine
                    + "\n主程序若在运行，15 秒内自动感知并参与提醒。";
            }
        }
    }

    // ============================ bridge 自测 ============================

    // 镜像主程序 --selftest 风格：Check 累计、ALL PASS 收口。覆盖：
    // 别名解析 / 有效行过滤 / 窗口展开（一次性/跨天/公历每年/农历每年）/ 倒数日 /
    // agenda_next 未开始语义 / JSON 往返与序列化 / 数据目录环境变量覆盖
    internal static class BridgeSelfTest
    {
        private static readonly List<string> Lines = new List<string>();

        public static int Run()
        {
            int fails = 0;

            // ---- 解析镜像（含别名，与主程序自测同组样例）----
            AgendaCore.Item p1 = AgendaCore.ParseLine("countdown 2027-06-07|高考");
            Check(ref fails, "别名 countdown=倒数", p1 != null && p1.Countdown && p1.Date == new DateTime(2027, 6, 7) && p1.Text == "高考",
                p1 == null ? "(null)" : p1.Text);
            AgendaCore.Item p2 = AgendaCore.ParseLine("lunar 08-15|妈妈生日");
            Check(ref fails, "别名 lunar=农历每年", p2 != null && p2.LunarMonth == 8 && p2.LunarDay == 15 && p2.Yearly,
                p2 == null ? "(null)" : p2.LunarMonth + "/" + p2.LunarDay);
            AgendaCore.Item p3 = AgendaCore.ParseLine("yearly 05-20|15:00 纪念日");
            Check(ref fails, "别名 yearly=公历每年+时间", p3 != null && p3.SolarMonth == 5 && p3.SolarDay == 20 && p3.Time == "15:00",
                p3 == null ? "(null)" : p3.SolarMonth + "/" + p3.SolarDay + " " + (p3.Time ?? ""));
            AgendaCore.Item p4 = AgendaCore.ParseLine("solar 05-20|纪念日");
            Check(ref fails, "别名 solar=公历每年", p4 != null && p4.SolarMonth == 5 && p4.SolarDay == 20,
                p4 == null ? "(null)" : p4.SolarMonth + "/" + p4.SolarDay);
            AgendaCore.Item p5 = AgendaCore.ParseLine("advance 3 2027-06-07|高考");
            Check(ref fails, "别名 advance=提前", p5 != null && p5.AdvanceDays == 3 && p5.Date == new DateTime(2027, 6, 7),
                p5 == null ? "(null)" : "advance" + p5.AdvanceDays);
            AgendaCore.Item p6 = AgendaCore.ParseLine("Advance 2 Countdown 2028-06-07|高考");
            Check(ref fails, "别名 组合且大小写不敏感", p6 != null && p6.AdvanceDays == 2 && p6.Countdown && p6.Text == "高考",
                p6 == null ? "(null)" : (p6.Countdown ? "countdown" : "") + "advance" + p6.AdvanceDays);
            AgendaCore.Item p7 = AgendaCore.ParseLine("2026-01-01 2026-01-05|出差");
            Check(ref fails, "跨天区间解析", p7 != null && p7.IsMultiDay && p7.EndDate == new DateTime(2026, 1, 5),
                p7 == null ? "(null)" : "跨天");
            Check(ref fails, "非法行=null", AgendaCore.ParseLine("随便一行") == null, "");
            Check(ref fails, "注释行=null", AgendaCore.ParseLine("# 注释") == null, "");

            Check(ref fails, "MCP 忽略无效日期与无效时间",
                AgendaCore.ParseLine("每年 02-31|坏行") == null &&
                AgendaCore.ParseLine("提前 ３ 2027-01-20|坏行") == null &&
                AgendaCore.ParseLine("2027-01-20|24:00 越界") == null, "");
            Check(ref fails, "MCP 比较时间时忽略小时补零",
                AgendaCore.Identity(AgendaCore.ParseLine("2027-01-20|9:00 标题")) ==
                AgendaCore.Identity(AgendaCore.ParseLine("2027-01-20|09:00 标题")), "");
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Check(ref fails, "数据目录盘根路径规范化", AgendaFile.NormalizeDir(@"C:\") == @"C:\", "");

            // ---- 窗口展开（农历锚点对齐主程序自测：2026-08-15 农历 = 2026-09-25 中秋）----
            AgendaCore.Item once = AgendaCore.ParseLine("2026-12-01|站会");
            Check(ref fails, "一次性 窗口内命中", AgendaCore.Occurrences(once, new DateTime(2026, 11, 29), new DateTime(2026, 12, 5))
                .Contains(new DateTime(2026, 12, 1)), "");
            Check(ref fails, "一次性 窗口外不命中", AgendaCore.Occurrences(once, new DateTime(2026, 12, 2), new DateTime(2026, 12, 5)).Count == 0, "");
            AgendaCore.Item multi = AgendaCore.ParseLine("2026-01-01 2026-01-05|出差");
            Check(ref fails, "跨天 区间逐日=5", AgendaCore.Occurrences(multi, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31)).Count == 5, "");
            AgendaCore.Item solar = AgendaCore.ParseLine("yearly 01-01|元旦值班");
            List<DateTime> so = AgendaCore.Occurrences(solar, new DateTime(2026, 12, 15), new DateTime(2027, 1, 15));
            Check(ref fails, "公历每年 跨年窗口命中 2027-01-01", so.Count == 1 && so[0] == new DateTime(2027, 1, 1), "");
            AgendaCore.Item lunar = AgendaCore.ParseLine("lunar 08-15|中秋家宴");
            List<DateTime> lu = AgendaCore.Occurrences(lunar, new DateTime(2026, 9, 20), new DateTime(2026, 9, 30));
            Check(ref fails, "农历每年 08-15 = 2026-09-25", lu.Count == 1 && lu[0] == new DateTime(2026, 9, 25),
                lu.Count > 0 ? lu[0].ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "(无)");
            AgendaCore.Item cd = AgendaCore.ParseLine("倒数 2027-06-07|高考");
            Check(ref fails, "倒数日不产生日程发生日", AgendaCore.Occurrences(cd, new DateTime(2027, 6, 1), new DateTime(2027, 6, 30)).Count == 0, "");

            // ---- 有效行过滤（注释/非法/去重）----
            var raw = new List<string>();
            raw.Add("# 头注释");
            raw.Add("2026-12-01|站会");
            raw.Add("2026-12-01|站会");
            raw.Add("坏行");
            raw.Add("");
            var valid = new List<string>();
            var seenRaw = new HashSet<string>();
            foreach (string r in raw)
            {
                string t = r.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                if (AgendaCore.ParseLine(t) == null) continue;
                if (seenRaw.Add(t)) valid.Add(t);
            }
            Check(ref fails, "有效行过滤 注释/非法/去重", valid.Count == 1, "");

            // ---- agenda_next 未开始语义（14:00 时点：15:00 算、09:00 不算，全天算）----
            AgendaCore.Item eve = AgendaCore.ParseLine("2026-11-29|15:00 发布评审");
            DateTime hitD;
            bool got = AgendaCore.NextOccurrence(eve, new DateTime(2026, 11, 29), new DateTime(2026, 11, 29, 14, 0, 0), out hitD);
            Check(ref fails, "next 今天时间未到 命中", got && hitD == new DateTime(2026, 11, 29), "");
            bool skipped = AgendaCore.NextOccurrence(eve, new DateTime(2026, 11, 29), new DateTime(2026, 11, 29, 16, 0, 0), out hitD);
            Check(ref fails, "next 今天时间已过 跳过", !skipped, "");
            AgendaCore.Item allday = AgendaCore.ParseLine("2026-11-29|全天的事");
            Check(ref fails, "next 全天今天即算", AgendaCore.NextOccurrence(allday, new DateTime(2026, 11, 29), new DateTime(2026, 11, 29, 23, 0, 0), out hitD), "");

            // ---- JSON 往返与序列化 ----
            object j = Json.Parse("{\"a\":[1,2.5,\"x\\n中文\",true,null],\"b\":{\"c\":\"\\u4e2d\"}}");
            var jd = Json.Obj(j);
            Check(ref fails, "JSON 解析 嵌套/转义/unicode", jd != null && Json.Str(Json.Obj(Json.Val(jd, "b")), "c") == "中"
                && ((List<object>)Json.Val(jd, "a")).Count == 5, "");
            Check(ref fails, "JSON 非法输入=null", Json.Parse("{\"a\":}") == null, "");
            Check(ref fails, "JSON 序列化往返", Serialize(Json.Parse("{\"k\":\"值\\n\"}")) == "{\"k\":\"值\\n\"}", "");
            Check(ref fails, "JSON 整数不带小数点", Serialize(Obj("id", 3.0)) == "{\"id\":3}", "");
            Check(ref fails, "tools/list 字面量可解析且=6工具", ((List<object>)AgendaTools.Descriptors()).Count == 6, "");

            // ---- 数据目录环境变量覆盖 ----
            string tmp = Path.Combine(Path.GetTempPath(), "chinaclock-mcp-selftest-" + Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", tmp);
            Check(ref fails, "数据目录 env 覆盖", AgendaCore.AgendaPath() == Path.Combine(tmp, "agenda.txt"), AgendaCore.AgendaPath());

            // ---- 端到端（直接调工具层，不经 stdio；倒数日样例=今天+300 天，不锚死真实日期）----
            string cdDate = DateTime.Today.AddDays(300).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Directory.CreateDirectory(tmp);
            File.WriteAllLines(Path.Combine(tmp, "agenda.txt"), new[]
            {
                "# 日程备忘",
                "2026-12-01|15:00 发布评审",
                "countdown " + cdDate + "|高考",
                "lunar 08-15|妈妈生日",
            });
            string outList = AgendaTools.CallText("agenda_list", Obj("from", "2026-11-29"));
            Check(ref fails, "agenda_list 含一次性+时间", outList.Contains("2026-12-01") && outList.Contains("15:00 发布评审"), "");
            Check(ref fails, "agenda_list 含倒数日剩余天数", outList.Contains("高考") && outList.Contains("倒数日"), "");
            Check(ref fails, "agenda_list 含 ref 原始行", outList.Contains("ref=2026-12-01|15:00 发布评审"), "");
            string outNext = AgendaTools.CallText("agenda_next", new Dictionary<string, object>());
            Check(ref fails, "agenda_next 返回最近一条", outNext.Contains("发布评审") || outNext.Contains("妈妈生日") || outNext.Contains("下一条"), "");
            string outSearch = AgendaTools.CallText("agenda_search", Obj("query", "高考"));
            Check(ref fails, "agenda_search 命中", outSearch.Contains(cdDate) && outSearch.Contains("ref=countdown " + cdDate + "|高考"), "");
            string badKind = AgendaTools.CallText("agenda_list", Obj("kind", "xxx"));
            Check(ref fails, "坏 kind → isError 提示", badKind.Contains("kind 只支持"), "");
            string badDate = AgendaTools.CallText("agenda_list", Obj("from", "明天"));
            Check(ref fails, "自然语言日期被拒绝", badDate.Contains("yyyy-MM-dd") && badDate.Contains("不接受自然语言"), "");
            string badTool = AgendaTools.CallText("agenda_xxx", new Dictionary<string, object>());
            Check(ref fails, "未知工具 → 提示可用工具", badTool.Contains("可用工具"), "");

            // ---- 写侧（M2）：add/去重/dry_run/update/delete/原子写 ----
            File.WriteAllLines(Path.Combine(tmp, "agenda.txt"), new[]
            {
                "# 日程备忘",
                "2026-12-01|15:00 发布评审",
            });
            string w1 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-01", "text", "发布 2.0", "time", "10:00"));
            Check(ref fails, "add 写入成功返回规范行 ref", w1.Contains("已写入") && w1.Contains("ref=2027-03-01|10:00 发布 2.0"), w1);
            string w2 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-01", "text", "发布 2.0", "time", "10:00"));
            Check(ref fails, "add 语义去重拒绝并给出现有 ref", w2.Contains("已存在语义相同") && w2.Contains("ref=2027-03-01|10:00 发布 2.0"), w2);
            File.AppendAllText(Path.Combine(tmp, "agenda.txt"), "\r\nyearly 05-20|15:00 别名重复\r\n");
            string w3 = AgendaTools.CallText("agenda_add",
                Multi("date", "2027-05-20", "text", "别名重复", "time", "15:00", "recurrence", "solar_yearly"));
            Check(ref fails, "add 别名语义去重（英文别名=中文规范形）", w3.Contains("已存在语义相同"), w3);
            string w4 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-05", "text", "预览不落盘", "dry_run", true));
            Check(ref fails, "add dry_run 预览且不落盘", w4.Contains("未写入") && w4.Contains("2027-03-05|预览不落盘")
                && !AgendaCore.ReadRawLines().Contains("2027-03-05|预览不落盘"), w4);
            string w5 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-05", "text", "a|b"));
            Check(ref fails, "add 拒绝含 | 内容", w5.Contains("不能包含 |"), w5);
            string w6 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-05", "text", "x", "time", "25:00"));
            Check(ref fails, "add 拒绝非法 time", w6.Contains("HH:mm"), w6);
            string w7 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-05", "text", "x", "advance_days", 31.0));
            Check(ref fails, "add 拒绝 advance_days>30", w7.Contains("0~30"), w7);
            string w8 = AgendaTools.CallText("agenda_add", Multi("date", "2027-03-10", "end_date", "2027-03-08", "text", "x"));
            Check(ref fails, "add 拒绝 end_date<date", w8.Contains("早于 date"), w8);
            string w9 = AgendaTools.CallText("agenda_add",
                Multi("date", "2027-03-05", "text", "x", "countdown", true, "recurrence", "solar_yearly"));
            Check(ref fails, "add 拒绝 countdown+recurrence 互斥", w9.Contains("互斥"), w9);
            string w10 = AgendaTools.CallText("agenda_add", Multi("date", "2028-06-07", "text", "AI倒数", "countdown", true));
            Check(ref fails, "add 倒数日规范行", w10.Contains("已写入") && w10.Contains("ref=倒数 2028-06-07|AI倒数"), w10);
            string w11 = AgendaTools.CallText("agenda_update", Multi("ref", "2027-03-01|10:00 发布 2.0", "time", "11:30"));
            Check(ref fails, "update 改时间返回新行", w11.Contains("已更新") && w11.Contains("新行：2027-03-01|11:30 发布 2.0"), w11);
            List<string> afterUp = AgendaCore.ReadRawLines();
            Check(ref fails, "update 落盘旧行消失且注释保留", afterUp.Contains("2027-03-01|11:30 发布 2.0")
                && !afterUp.Contains("2027-03-01|10:00 发布 2.0") && afterUp.Contains("# 日程备忘"), "");
            string w12 = AgendaTools.CallText("agenda_update",
                Multi("ref", "2027-03-01|11:30 发布 2.0", "text", "别名重复", "date", "2027-05-20",
                      "recurrence", "solar_yearly", "time", "15:00"));
            Check(ref fails, "update 与现有条目语义重复拒绝", w12.Contains("修改后与现有条目语义重复"), w12);
            string w13 = AgendaTools.CallText("agenda_update", Multi("ref", "yearly 05-20|15:00 别名重复", "recurrence", "none"));
            Check(ref fails, "update 转一次性需提供 date", w13.Contains("需同时提供 date"), w13);
            string w14 = AgendaTools.CallText("agenda_delete", Obj("ref", "倒数 2028-06-07|AI倒数"));
            Check(ref fails, "delete 按 ref 删除", w14.Contains("已删除 1 条") && w14.Contains("倒数 2028-06-07|AI倒数"), w14);
            string w15 = AgendaTools.CallText("agenda_delete", Obj("ref", "倒数 2028-06-07|AI倒数"));
            Check(ref fails, "delete 再删同 ref → 未找到", w15.Contains("未找到该行"), w15);
            AgendaTools.CallText("agenda_add", Multi("date", "2027-04-01", "text", "晨会站会"));
            AgendaTools.CallText("agenda_add", Multi("date", "2027-04-02", "text", "晚会站会"));
            string w16 = AgendaTools.CallText("agenda_delete", Obj("query", "站会"));
            Check(ref fails, "delete query 多条命中拒绝并列候选", w16.Contains("命中 2 条") && w16.Contains("ref="), w16);
            string w17 = AgendaTools.CallText("agenda_delete", Obj("query", "晨会站会"));
            Check(ref fails, "delete query 唯一命中执行", w17.Contains("已删除 1 条") && w17.Contains("2027-04-01|晨会站会"), w17);
            Check(ref fails, "写后文件仍整体可解析", AgendaCore.LoadAll().Count >= 3
                && AgendaCore.ReadRawLines().Contains("# 日程备忘"), "");
            string tmp2 = tmp + "-fresh";
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", tmp2);
            var emptyRead = (Dictionary<string, object>)AgendaTools.Call(Multi("name", "agenda_list"));
            Check(ref fails, "日程文件缺失时查询仍成功", !(bool)emptyRead["isError"], "");
            string w18 = AgendaTools.CallText("agenda_add", Multi("date", "2027-07-01", "text", "首条"));
            List<string> freshLines = AgendaCore.ReadRawLines();
            Check(ref fails, "缺文件自动新建带表头", w18.Contains("已按格式规范新建")
                && freshLines.Count > 0 && freshLines[0].StartsWith("# 日程备忘")
                && freshLines.Contains("2027-07-01|首条"), w18);

            // ---- 审查修复回归（T02/T12/T13）----

            // T13：JSON-RPC 错误码必须是 number（此前 int 落到字符串兜底输出 "-32601"）
            Check(ref fails, "JSON 序列化 int 为 number", Serialize(Obj("code", -32601)) == "{\"code\":-32601}", Serialize(Obj("code", -32601)));
            // 与 ErrResp 同构造：错误对象 code 以 int 进 Serialize，必须输出 number
            var errObj = new Dictionary<string, object>();
            errObj["code"] = -32601; errObj["message"] = "m";
            string errRespJson = Serialize(errObj);
            Check(ref fails, "ErrResp code 走 number 序列化", errRespJson.Contains("\"code\":-32601"), errRespJson);

            // T13：th-TH 区域（佛历）下规范行日期仍是公历 yyyy-MM-dd
            {
                CultureInfo savedTh = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = new CultureInfo("th-TH");
                    AgendaCore.Item thIt = AgendaCore.ParseLine("2027-06-01|测试");
                    Check(ref fails, "th-TH 下 BuildLine 仍为公历",
                        thIt != null && AgendaCore.BuildLine(thIt) == "2027-06-01|测试",
                        thIt == null ? "(null)" : AgendaCore.BuildLine(thIt));
                }
                catch (Exception ex) { Check(ref fails, "th-TH 下 BuildLine 仍为公历", false, ex.Message); }
                finally { CultureInfo.CurrentCulture = savedTh; }
            }

            // T02：独占锁下读取失败返回 null，add 中止且原文件不被覆盖
            string tmp3 = tmp + "-lock";
            Directory.CreateDirectory(tmp3);
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", tmp3);
            File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "2026-12-01|站会" });
            {
                byte[] ex2; string err2;
                using (FileStream fs = new FileStream(Path.Combine(tmp3, "agenda.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    List<string> locked = AgendaCore.TryReadRawLines(out ex2, out err2);
                    Check(ref fails, "读取失败返回 null 而非空集", locked == null && ex2 == null && !string.IsNullOrEmpty(err2), err2 ?? "(no err)");
                    string addOut = AgendaTools.CallText("agenda_add", Multi("date", "2027-01-01", "text", "不该写入"));
                    Check(ref fails, "读取失败时 add 中止不落盘", addOut.Contains("未写入"), addOut);
                    foreach (string name in new[] { "agenda_list", "agenda_search", "agenda_next" })
                    {
                        Dictionary<string, object> call = Multi("name", name, "arguments", Obj("query", "站会"));
                        var result = (Dictionary<string, object>)AgendaTools.Call(call);
                        var content = (List<object>)result["content"];
                        string message = Json.Str((Dictionary<string, object>)content[0], "text");
                        Check(ref fails, name + " 读取失败时返回 isError", (bool)result["isError"]
                            && message.Contains("读取 agenda.txt 失败"), message);
                    }
                }
                List<string> afterLock = new List<string>(File.ReadAllLines(Path.Combine(tmp3, "agenda.txt")));
                Check(ref fails, "锁定解除后文件未被破坏", afterLock.Contains("2026-12-01|站会") && !afterLock.Contains("2027-01-01|不该写入"), "");

                // T12：跨天事件只改 text（不传 end_date）→ 成功更新且保留区间
                File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "2027-02-01 2027-02-05|出差" });
                string upM = AgendaTools.CallText("agenda_update", Multi("ref", "2027-02-01 2027-02-05|出差", "text", "出差改签"));
                Check(ref fails, "跨天只改 text 不报 end_date 错误且保留区间",
                    upM.Contains("已更新") && upM.Contains("新行：2027-02-01 2027-02-05|出差改签"), upM);
                string upClear = AgendaTools.CallText("agenda_update", Multi("ref", "2027-02-01 2027-02-05|出差改签", "end_date", ""));
                Check(ref fails, "end_date 空串=改回单日", upClear.Contains("已更新") && upClear.Contains("新行：2027-02-01|出差改签"), upClear);

                // T12：agenda_next 同日比较时刻（09:00 早于 18:00，与文件顺序无关）。
                // 种子按 bridge 用的主时区"明天"生成——系统时区与主时区跨日时，
                // 按 DateTime.Today 种子会让 09:00 在主时区当下已过点被正确跳过
                string tom = MainTz.Now.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘",
                    tom + "|18:00 晚场", tom + "|09:00 早场" });
                string nxM = AgendaTools.CallText("agenda_next", new Dictionary<string, object>());
                Check(ref fails, "agenda_next 同日按时分排序", nxM.Contains("09:00 早场"), nxM);
            }

            // T12：bridge 跟随 settings.ini 的主时区（设置后 Label 生效）
            File.WriteAllText(Path.Combine(tmp3, "settings.ini"), "MainTzId=UTC");
            MainTz.ResetForTest();
            Check(ref fails, "MainTz 跟随 settings.ini", MainTz.Label == "UTC", MainTz.Label);

            File.WriteAllText(Path.Combine(tmp3, "settings.ini"), "ThemeMode=1");
            MainTz.ExpireForTest();
            Check(ref fails, "长驻 Bridge 重读缺少时区的设置后使用默认时区", MainTz.Label == "China Standard Time", MainTz.Label);

            // 选择「跟随系统」时忽略 MainTzId=UTC，
            // 与桌面 MainClock 一致走本机时区
            File.WriteAllText(Path.Combine(tmp3, "settings.ini"), "MainTzFollowSystem=True\r\nMainTzId=UTC");
            MainTz.ResetForTest();
            Check(ref fails, "MainTzFollowSystem=True 覆盖 MainTzId 走本机时区", MainTz.ZoneId == TimeZoneInfo.Local.Id, MainTz.ZoneId);

            // Z4：旧版 MainTzId=Local 别名依旧跟随本机
            File.WriteAllText(Path.Combine(tmp3, "settings.ini"), "MainTzId=Local");
            MainTz.ResetForTest();
            Check(ref fails, "MainTz 旧版 Local 别名仍跟随本机", MainTz.ZoneId == TimeZoneInfo.Local.Id, MainTz.ZoneId);

            // 使用固定时区时应用已保存的 Id（False 大小写不敏感解析）
            File.WriteAllText(Path.Combine(tmp3, "settings.ini"), "MainTzFollowSystem=False\r\nMainTzId=UTC");
            MainTz.ResetForTest();
            Check(ref fails, "MainTzFollowSystem=False 时固定 UTC 生效", MainTz.ZoneId == "UTC", MainTz.ZoneId);

            File.Delete(Path.Combine(tmp3, "settings.ini"));
            MainTz.ResetForTest();
            // 审查 R08：未配置时与桌面端同默认北京时间（此前 bridge 回退系统时区，
            // 跨时区机器上 AI 与 GUI 的"今天"会差一天）
            Check(ref fails, "无 settings.ini 回退北京时间(与 GUI 同默认)", MainTz.Label == "China Standard Time", MainTz.Label);

            // R01 锁严格性：另一线程持锁时写操作必须报"占用"，绝不无锁写入
            {
                System.Threading.Mutex held = null;
                System.Threading.Thread holder = new System.Threading.Thread(new System.Threading.ThreadStart(delegate
                {
                    held = new System.Threading.Mutex(false, AgendaFileLock.Name);
                    if (held.WaitOne(3000)) { System.Threading.Thread.Sleep(4500); try { held.ReleaseMutex(); } catch { } }
                    if (held != null) held.Dispose();
                }));
                holder.IsBackground = true;
                holder.Start();
                System.Threading.Thread.Sleep(800); // 确保 holder 已持锁
                File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "2026-12-01|站会" });
                string busy = AgendaTools.CallText("agenda_add", Multi("date", "2027-09-01", "text", "并发不该写入"));
                Check(ref fails, "他人持锁时 add 报占用不写入", busy.Contains("正被其他写入方占用")
                    && !File.ReadAllText(Path.Combine(tmp3, "agenda.txt")).Contains("2027-09-01"), busy);
                holder.Join(6000);
                string afterBusy = AgendaTools.CallText("agenda_add", Multi("date", "2027-09-01", "text", "并发不该写入"));
                Check(ref fails, "锁释放后 add 正常执行", afterBusy.Contains("已写入"), afterBusy);
            }

            // S05 废弃锁（AbandonedMutexException）：前一个持有者异常退出后，
            // WaitOne 抛异常但锁已授予本线程——必须按"已持有"处理并释放，
            // 否则锁泄漏、后续写入全被堵死
            {
                using (var ab = new System.Threading.Mutex(false, AgendaFileLock.Name))
                {
                    bool acquired = false;
                    var owner = new System.Threading.Thread(delegate() { acquired = ab.WaitOne(500); });
                    owner.Start();
                    owner.Join();
                    Check(ref fails, "S05 测试锁可获取", acquired, "");
                    // The owner exits without releasing the mutex. The next
                    // writer must take ownership and then release it normally.
                    File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "2026-12-01|站会" });
                    string afterAbandon = AgendaTools.CallText("agenda_add", Multi("date", "2027-10-01", "text", "接管后写入"));
                    bool released = false;
                    var nextOwner = new System.Threading.Thread(delegate()
                    {
                        released = ab.WaitOne(500);
                        if (released) ab.ReleaseMutex();
                    });
                    nextOwner.Start();
                    nextOwner.Join();
                    Check(ref fails, "S05 锁异常退出后仍可写入（未泄漏）",
                        afterAbandon.Contains("已写入") && released, afterAbandon);
                }
            }

            // 复审小项：跨天把开始日期移过原结束日期 → 报错要求显式确认，不再静默清空
            File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "2027-02-01 2027-02-05|出差" });
            string conflict = AgendaTools.CallText("agenda_update", Multi("ref", "2027-02-01 2027-02-05|出差", "date", "2027-02-10"));
            Check(ref fails, "date 越过原 end_date 报冲突不静默清空", conflict.Contains("end_date") && conflict.Contains("明确改为单日"), conflict);
            string conflictOk = AgendaTools.CallText("agenda_update",
                Multi("ref", "2027-02-01 2027-02-05|出差", "date", "2027-02-10", "end_date", "2027-02-12"));
            Check(ref fails, "显式给 end_date 时正常更新", conflictOk.Contains("已更新") && conflictOk.Contains("新行：2027-02-10 2027-02-12|出差"), conflictOk);

            // ---- C 组复查回归（C1 农历范围 / C2 空白 query / C3 批量帧）----

            // C1：农历每年条目在底层支持范围（1901-02-19 ~ 2101-01-28）外的日期视为不发生，
            // agenda_list 超范围窗口不再回传 .NET 原始异常文本（与主程序 OccursOn 同语义）
            File.WriteAllLines(Path.Combine(tmp3, "agenda.txt"), new[] { "# 日程备忘", "lunar 08-15|中秋团聚" });
            {
                var farPast = (Dictionary<string, object>)AgendaTools.Call(Multi("name", "agenda_list",
                    "arguments", Multi("from", "1890-01-01", "to", "1890-01-31")));
                var farFuture = (Dictionary<string, object>)AgendaTools.Call(Multi("name", "agenda_list",
                    "arguments", Obj("from", "2101-06-01")));
                Check(ref fails, "C1 agenda_list 农历范围外窗口不抛异常",
                    !(bool)farPast["isError"] && !(bool)farFuture["isError"], "");
            }
            Check(ref fails, "C1 农历条目支持范围内仍正常展开",
                AgendaTools.CallText("agenda_list", Multi("from", "2026-09-20", "to", "2026-09-30")).Contains("中秋团聚"), "");
            Check(ref fails, "C1 InLunarRange 以 BCL 常量为边界",
                AgendaCore.InLunarRange(new DateTime(1901, 2, 19)) && AgendaCore.InLunarRange(new DateTime(2101, 1, 28))
                && !AgendaCore.InLunarRange(new DateTime(1901, 2, 18)) && !AgendaCore.InLunarRange(new DateTime(2101, 1, 29)), "");

            // C2：agenda_search 的 query 与 agenda_delete/agenda_update 选择器同语义——
            // 缺省报必填，纯空白报参数错误（此前纯空白会匹配全部标题返回整表）
            Check(ref fails, "C2 agenda_search 纯空白 query 报参数错误",
                AgendaTools.CallText("agenda_search", Obj("query", "   ")).Contains("去除首尾空白"), "");
            Check(ref fails, "C2 agenda_search 缺 query 仍报必填",
                AgendaTools.CallText("agenda_search", new Dictionary<string, object>()).Contains("必填"), "");

            // C3：2025-03-26 批量数组逐条回包（通知不回包）；合法 JSON 但非对象/数组
            // 回单条 -32600；空数组回单条 -32600；坏 JSON 仍是 -32700；单对象行为不变
            List<string> batch2 = ResponsesFor(Json.Parse(
                "[{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}]"));
            Check(ref fails, "C3 批量两请求依次回包",
                batch2.Count == 2 && batch2[0].Contains("\"id\":6") && batch2[1].Contains("\"id\":7"), batch2.Count + "");
            Check(ref fails, "C3 批量内通知不回包",
                ResponsesFor(Json.Parse("[{\"jsonrpc\":\"2.0\",\"method\":\"ping\"}]")).Count == 0, "");
            Check(ref fails, "C3 批量非法元素逐条回 -32600",
                ResponsesFor(Json.Parse("[1,{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"ping\"}]")).Count == 2, "");
            Check(ref fails, "C3 顶层字符串/数字回 -32600",
                ResponsesFor(Json.Parse("\"str\"")).Count == 1 && ResponsesFor(Json.Parse("42"))[0].Contains("-32600"), "");
            Check(ref fails, "C3 空批量数组回单条 -32600",
                ResponsesFor(Json.Parse("[]")).Count == 1 && ResponsesFor(Json.Parse("[]"))[0].Contains("-32600"), "");
            Check(ref fails, "C3 单对象消息行为不变",
                ResponsesFor(Json.Parse("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"ping\"}")).Count == 1, "");
            Check(ref fails, "C3 坏 JSON 仍回 -32700", ResponsesFor(Json.Parse("{\"a\":}"))[0].Contains("-32700"), "");

            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", tmp);
            try { Directory.Delete(tmp3, true); } catch { }
            try { Directory.Delete(tmp2, true); } catch { }

            try { Directory.Delete(tmp, true); } catch { }
            Environment.SetEnvironmentVariable("CHINA_CLOCK_DATA_DIR", null);

            foreach (string l in Lines) Console.WriteLine(l);
            Console.WriteLine(fails == 0 ? "RESULT: ALL PASS (" + Lines.Count + " checks)" : "RESULT: " + fails + " FAILED");
            return fails == 0 ? 0 : 1;
        }

        private static void Check(ref int fails, string name, bool ok, string detail)
        {
            Lines.Add((ok ? "[PASS] " : "[FAIL] ") + name + (ok || detail.Length == 0 ? "" : " → " + detail));
            if (!ok) fails++;
        }

        // 多键对象快捷构造（写侧用例用）
        private static Dictionary<string, object> Multi(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }
    }
}
