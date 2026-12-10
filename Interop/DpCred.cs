using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ChinaClock
{
    // DPAPI（crypt32，按当前 Windows 用户加密）。App Secret 落盘为 base64 密文，
    // 明文只在内存；换机器/换用户无法解密（需重新填写）
    internal static class DpCred
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob { public int cbData; public IntPtr pbData; }
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptProtectData(ref DataBlob input, string desc, IntPtr ent, int entLen, IntPtr prompt, int flags, ref DataBlob output);
        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr desc, IntPtr ent, int entLen, IntPtr prompt, int flags, ref DataBlob output);
        private const int UiForbidden = 0x1;

        private static DataBlob Blob(byte[] data)
        {
            DataBlob b = new DataBlob();
            b.cbData = data.Length;
            b.pbData = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, b.pbData, data.Length);
            return b;
        }
        private static void Free(DataBlob b) { if (b.pbData != IntPtr.Zero) Marshal.FreeHGlobal(b.pbData); }

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(plain);
                DataBlob inp = Blob(bytes), outp = new DataBlob();
                try
                {
                    if (!CryptProtectData(ref inp, "ChinaClock.Feishu", IntPtr.Zero, 0, IntPtr.Zero, UiForbidden, ref outp)) return "";
                    byte[] enc = new byte[outp.cbData];
                    Marshal.Copy(outp.pbData, enc, 0, outp.cbData);
                    return Convert.ToBase64String(enc);
                }
                finally { Free(inp); Free(outp); }
            }
            catch { return ""; }
        }

        public static string Unprotect(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return "";
            try
            {
                byte[] bytes = Convert.FromBase64String(base64);
                DataBlob inp = Blob(bytes), outp = new DataBlob();
                try
                {
                    if (!CryptUnprotectData(ref inp, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero, UiForbidden, ref outp)) return "";
                    byte[] enc = new byte[outp.cbData];
                    Marshal.Copy(outp.pbData, enc, 0, outp.cbData);
                    return Encoding.UTF8.GetString(enc);
                }
                finally { Free(inp); Free(outp); }
            }
            catch { return ""; }
        }
    }
}
