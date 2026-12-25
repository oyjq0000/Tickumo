using System;

namespace ChinaClock
{
    // ============================ 黄历 ============================

    // 日期详情卡片（F1）的黄历内容：十二建星宜忌、冲煞、纳音五行、值神黄道黑道。
    // 全部由干支纯算法推得，零依赖、不联网；采用通行简明黄历口径，供日常参考。
    internal static class Almanac
    {
        // 六十甲子纳音表（两甲子一组，组序 = 干支序 / 2）
        private static readonly string[] NayinTable = {
            "海中金", "炉中火", "大林木", "路旁土", "剑锋金", "山头火", "涧下水", "城头土", "白蜡金", "杨柳木",
            "泉中水", "屋上土", "霹雳火", "松柏木", "长流水", "沙中金", "山下火", "平地木", "壁上土", "金箔金",
            "覆灯火", "天河水", "大驿土", "钗钏金", "桑柘木", "大溪水", "沙中土", "天上火", "石榴木", "大海水" };

        private static readonly string[] Officers = { "建", "除", "满", "平", "定", "执", "破", "危", "成", "收", "开", "闭" };

        // 十二建星通行简明宜忌
        private static readonly string[] OfficerYi = {
            "出行 上任 会友 上书 见工",   // 建
            "祭祀 祈福 嫁娶 出行 求医",   // 除
            "祈福 嫁娶 开市 移徙",         // 满
            "修饰垣墙 平治道涂",           // 平
            "祭祀 嫁娶 纳采 订盟",         // 定
            "捕捉 祈福 祭祀 嫁娶",         // 执
            "破屋 坏垣 求医 治病",         // 破
            "祭祀 祈福 安床",             // 危
            "开市 嫁娶 移徙 上任 修造",   // 成
            "纳财 开市 交易 入学",         // 收
            "开业 上任 修造 移徙",         // 开
            "安葬 修坟 筑堤 补垣",         // 闭
        };
        private static readonly string[] OfficerJi = {
            "动土 开仓 嫁娶 造船",         // 建
            "开市 动土 安葬",             // 除
            "上任 求医 安葬",             // 满
            "祈福 嫁娶 开市",             // 平
            "诉讼 出行 移徙",             // 定
            "出行 开市 移徙 安葬",         // 执
            "诸事不宜",                   // 破
            "登高 行船 出行 嫁娶",         // 危
            "诉讼 安葬",                   // 成
            "安葬 出行 破土",             // 收
            "安葬 破土 诉讼",             // 开
            "开市 出行 移徙 诉讼",         // 闭
        };

        // 十二值神（天将）；黄道：青龙 明堂 金匮 天德 玉堂 司命
        private static readonly string[] ZhiShenNames = { "青龙", "明堂", "天刑", "朱雀", "金匮", "天德", "白虎", "玉堂", "天牢", "玄武", "司命", "勾陈" };
        private static readonly bool[] ZhiShenYellow = { true, true, false, false, true, true, false, true, false, false, true, false };
        // 值神起诀：子午月起申、丑未月起戌、寅申月起子、卯酉月起寅、辰戌月起辰、巳亥月起午（下标=月支）
        private static readonly int[] ZhiShenStart = { 8, 10, 0, 2, 4, 6, 8, 10, 0, 2, 4, 6 };
        // 煞方按日支三合组：申子辰→南、巳酉丑→东、寅午戌→北、亥卯未→西（下标=日支%4）
        private static readonly string[] ShaDir = { "南", "东", "北", "西" };

        // 六十甲子序（甲子=0 … 癸亥=59）
        public static int GanZhiIndex(string ganzhi)
        {
            if (ganzhi == null || ganzhi.Length < 2) return -1;
            int s = Array.IndexOf(CalendarData.Stems, ganzhi[0].ToString());
            int b = Array.IndexOf(CalendarData.Branches, ganzhi[1].ToString());
            if (s < 0 || b < 0) return -1;
            for (int k = 0; k < 6; k++) { int i = s + 10 * k; if (i % 12 == b) return i; }
            return -1;
        }

        private static string Gz(int i) { return CalendarData.Stems[i % 10] + CalendarData.Branches[i % 12]; }

        // 纳音五行（如 庚辰 → 白蜡金）
        public static string Nayin(string ganzhiDay)
        {
            int i = GanZhiIndex(ganzhiDay);
            return i < 0 ? null : NayinTable[i / 2];
        }

        // 冲煞（如 甲申 → "冲虎（甲寅）· 煞南"）：冲=地支相隔六位（干支序+30），煞方由日支三合组定
        public static string ChongSha(string ganzhiDay)
        {
            int i = GanZhiIndex(ganzhiDay);
            if (i < 0) return null;
            int c = (i + 30) % 60;
            return "冲" + CalendarData.Animals[c % 12] + "（" + Gz(c) + "）· 煞" + ShaDir[(i % 12) % 4];
        }

        // 十二建星：日支对月支（月建）顺排（如 甲子日 酉月 → 平）
        public static string Officer(string ganzhiDay, string ganzhiMonth)
        {
            int db = Branch(ganzhiDay), mb = Branch(ganzhiMonth);
            if (db < 0 || mb < 0) return null;
            return Officers[Mod(db - mb, 12)];
        }

        public static string Yi(string officer)
        {
            int i = Array.IndexOf(Officers, officer ?? "");
            return i < 0 ? null : OfficerYi[i];
        }

        public static string Ji(string officer)
        {
            int i = Array.IndexOf(Officers, officer ?? "");
            return i < 0 ? null : OfficerJi[i];
        }

        // 值神（十二天将）+ 黄道/黑道（如 甲子日 酉月 → 司命，黄道）
        public static string ZhiShen(string ganzhiDay, string ganzhiMonth, out bool yellow)
        {
            yellow = false;
            int db = Branch(ganzhiDay), mb = Branch(ganzhiMonth);
            if (db < 0 || mb < 0) return null;
            int off = Mod(db - ZhiShenStart[mb], 12);
            yellow = ZhiShenYellow[off];
            return ZhiShenNames[off];
        }

        // ---- 黄历扩充维度（通行口诀，供日常参考，非权威择日）----

        // 喜神方位歌：甲己东北、乙庚西北(乾)、丙辛西南(坤)、丁壬正南(离)、戊癸东南(巽)，按日干
        private static readonly string[] XiShenDir = { "东北", "西北", "西南", "正南", "东南" };
        public static string XiShen(string ganzhiDay)
        {
            int s = Stem(ganzhiDay);
            return s < 0 ? null : XiShenDir[s % 5]; // 甲己/乙庚/丙辛/丁壬/戊癸 同组（模 5 配对）
        }

        // 财神方位歌：甲乙东北、丙丁西南、戊己正北、庚辛正东、壬癸正南，按日干
        private static readonly string[] CaiShenDir = { "东北", "西南", "正北", "正东", "正南" };
        public static string CaiShen(string ganzhiDay)
        {
            int s = Stem(ganzhiDay);
            return s < 0 ? null : CaiShenDir[s / 2];
        }

        // 彭祖百忌：十天干/十二地支各一句
        private static readonly string[] PengZuStems = { "甲不开仓", "乙不栽植", "丙不修灶", "丁不剃头", "戊不受田", "己不破券", "庚不经络", "辛不合酱", "壬不汲水", "癸不词讼" };
        private static readonly string[] PengZuBranches = { "子不问卜", "丑不冠带", "寅不祭祀", "卯不穿井", "辰不哭泣", "巳不远行", "午不苫盖", "未不服药", "申不安床", "酉不会客", "戌不吃犬", "亥不嫁娶" };
        public static string PengZu(string ganzhiDay)
        {
            int s = Stem(ganzhiDay), b = Branch(ganzhiDay);
            if (s < 0 || b < 0) return null;
            return PengZuStems[s] + " · " + PengZuBranches[b];
        }

        // 时柱（五鼠遁）：甲己日起甲子时、乙庚日起丙子时…；23:00-00:59 为子时
        private static readonly int[] HourStemStart = { 0, 2, 4, 6, 8, 0, 2, 4, 6, 8 }; // 甲己→甲、乙庚→丙、丙辛→戊、丁壬→庚、戊癸→壬
        public static string HourPillar(string ganzhiDay, int hour)
        {
            int s = Stem(ganzhiDay);
            if (s < 0 || hour < 0 || hour > 23) return null;
            int branch = (hour + 1) / 2 % 12; // 子=23:00~00:59
            return CalendarData.Stems[(HourStemStart[s] + branch) % 10] + CalendarData.Branches[branch];
        }

        // 时辰名（0-23 点 → 十二时辰）
        public static string HourName(int hour)
        {
            if (hour < 0 || hour > 23) return null;
            return CalendarData.Branches[(hour + 1) / 2 % 12];
        }

        private static int Stem(string ganzhi)
        {
            return ganzhi != null && ganzhi.Length >= 1 ? Array.IndexOf(CalendarData.Stems, ganzhi[0].ToString()) : -1;
        }

        private static int Branch(string ganzhi)
        {
            return ganzhi != null && ganzhi.Length >= 2 ? Array.IndexOf(CalendarData.Branches, ganzhi[1].ToString()) : -1;
        }

        private static int Mod(int x, int m) { x %= m; return x < 0 ? x + m : x; }
    }
}
