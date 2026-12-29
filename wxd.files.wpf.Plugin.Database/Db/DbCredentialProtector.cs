using System;
using System.Runtime.InteropServices;
using System.Text;

namespace wxd.files.winforms
{
    /// <summary>Windows DPAPI（当前用户）加解密连接密码；不依赖额外 NuGet 包。</summary>
    internal static class DbCredentialProtector
    {
        private const int CryptProtectUiForbidden = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy,
            IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static string Protect(string? plainText)
        {
            if (string.IsNullOrEmpty(plainText)) return "";
            byte[] input = Encoding.UTF8.GetBytes(plainText);
            return Convert.ToBase64String(Transform(input, protect: true));
        }

        public static string Unprotect(string? cipherText)
        {
            if (string.IsNullOrEmpty(cipherText)) return "";
            try
            {
                byte[] input = Convert.FromBase64String(cipherText);
                byte[] output = Transform(input, protect: false);
                return Encoding.UTF8.GetString(output);
            }
            catch
            {
                return "";
            }
        }

        private static byte[] Transform(byte[] input, bool protect)
        {
            var inPtr = Marshal.AllocHGlobal(input.Length);
            DataBlob outBlob = default;
            DataBlob inBlob = default;
            try
            {
                Marshal.Copy(input, 0, inPtr, input.Length);
                inBlob.cbData = input.Length;
                inBlob.pbData = inPtr;

                bool ok = protect
                    ? CryptProtectData(ref inBlob, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CryptProtectUiForbidden, out outBlob)
                    : CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CryptProtectUiForbidden, out outBlob);
                if (!ok)
                    throw new InvalidOperationException("DPAPI 操作失败，错误码 " + Marshal.GetLastWin32Error());

                byte[] result = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                return result;
            }
            finally
            {
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                Marshal.FreeHGlobal(inPtr);
            }
        }
    }
}
