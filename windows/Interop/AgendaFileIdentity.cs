using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ChinaClock
{
    internal static class AgendaFileIdentity
    {
        private const int FileBasicInfo = 0, FileIdInfo = 18;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IdInfo
        {
            public ulong Volume, IdLow, IdHigh;
        }

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
        private static extern bool GetBasicInfo(SafeFileHandle file, int infoClass, out BasicInfo info, int size);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
        private static extern bool GetIdInfo(SafeFileHandle file, int infoClass, out IdInfo info, int size);

        private static readonly int BasicSize = Marshal.SizeOf(typeof(BasicInfo));
        private static readonly int IdSize = Marshal.SizeOf(typeof(IdInfo));

        internal static string Read(FileStream file, string path, out bool verified)
        {
            BasicInfo basic;
            IdInfo id = new IdInfo();
            SafeFileHandle handle = file.SafeFileHandle;
            verified = GetBasicInfo(handle, FileBasicInfo, out basic, BasicSize) && basic.ChangeTime > 0
                && GetIdInfo(handle, FileIdInfo, out id, IdSize) && (id.IdLow != 0 || id.IdHigh != 0);
            if (!verified) return "time:" + File.GetLastWriteTimeUtc(path).Ticks.ToString(Invariant);
            return string.Format(Invariant, "{0:X}:{1:X16}{2:X16}:{3:X}:{4:X}",
                id.Volume, id.IdHigh, id.IdLow, basic.LastWriteTime, basic.ChangeTime);
        }
    }
}
