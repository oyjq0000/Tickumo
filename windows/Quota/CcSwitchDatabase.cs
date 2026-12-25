using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ChinaClock
{
    // 只使用 Windows 10+ 自带的 winsqlite3.dll。固定 SQL、只读打开、不在原库上
    // 建立连接以外的任何写操作；不需要随程序分发 SQLite 或 native 依赖。
    internal static class CcSwitchDatabase
    {
        private const int SqliteOk = 0;
        private const int SqliteRow = 100;
        private const int SqliteDone = 101;
        private const int SqliteOpenReadOnly = 0x00000001;
        private const int SqliteBusyTimeoutMs = 1000;

        internal static QuotaSourceInfo[] ReadSources(string databasePath)
        {
            if (string.IsNullOrEmpty(databasePath)) throw new QuotaQueryException("未找到 CC Switch 数据目录");
            if (!File.Exists(databasePath)) throw new QuotaQueryException("未检测到 CC Switch 数据库；请先在 CC Switch 中启用额度查询");
            IntPtr db = IntPtr.Zero;
            IntPtr statement = IntPtr.Zero;
            try
            {
                int open = sqlite3_open_v2(Utf8(databasePath), out db, SqliteOpenReadOnly, IntPtr.Zero);
                if (open != SqliteOk || db == IntPtr.Zero) throw new QuotaQueryException("无法只读打开 CC Switch 数据库");
                sqlite3_busy_timeout(db, SqliteBusyTimeoutMs);
                const string sql = "SELECT id,app_type,name,settings_config,meta,is_current,sort_index FROM providers";
                int prepared = sqlite3_prepare_v2(db, Utf8(sql), -1, out statement, IntPtr.Zero);
                if (prepared == 5 || prepared == 6) throw new QuotaQueryException("CC Switch 数据库正被占用，请稍后重试");
                if (prepared != SqliteOk) throw new QuotaQueryException("当前 CC Switch 数据库结构暂不支持");
                List<QuotaSourceInfo> sources = new List<QuotaSourceInfo>();
                while (true)
                {
                    if (!TryReadRow(sqlite3_step(statement))) break;
                    string id = Column(statement, 0), appType = Column(statement, 1);
                    string name = Column(statement, 2), settings = Column(statement, 3), meta = Column(statement, 4);
                    bool current = sqlite3_column_int(statement, 5) != 0;
                    int sort = sqlite3_column_int(statement, 6);
                    QuotaSourceInfo source;
                    try { source = CcSwitchQuotaSource.ParseProvider(id, appType, name, settings, meta, current, sort); }
                    catch { continue; } // 单行 JSON 损坏不能拖垮同库其他可自动配置来源。
                    if (source != null) sources.Add(source);
                }
                return sources.ToArray();
            }
            catch (DllNotFoundException) { throw new QuotaQueryException("当前 Windows 缺少只读数据库组件"); }
            catch (EntryPointNotFoundException) { throw new QuotaQueryException("当前 Windows 数据库组件版本不支持"); }
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
            }
        }

        internal static bool TryReadRow(int state)
        {
            if (state == SqliteRow) return true;
            if (state == SqliteDone) return false;
            throw new QuotaQueryException("读取 CC Switch 数据库失败（SQLite " + state + "）");
        }

        private static byte[] Utf8(string value)
        {
            return Encoding.UTF8.GetBytes((value ?? "") + "\0");
        }

        private static string Column(IntPtr statement, int index)
        {
            IntPtr text = sqlite3_column_text(statement, index);
            if (text == IntPtr.Zero) return "";
            int length = sqlite3_column_bytes(statement, index);
            if (length <= 0) return "";
            byte[] bytes = new byte[length];
            Marshal.Copy(text, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_int(IntPtr statement, int column);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close_v2(IntPtr db);
    }
}
