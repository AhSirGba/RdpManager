using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace RdpManager.Core.Security;

/// <summary>
/// Windows DPAPI（CryptProtectData / CryptUnprotectData，CurrentUser 范围）薄封装。
/// 作为 Vault 文件的外层保护：即使 vault.json 被复制到其他机器/其他 Windows 账户，也无法解密。
/// </summary>
internal static class Dpapi
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RdpManager.Vault.DPAPI.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public IntPtr PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static byte[] Protect(byte[] plaintext) => Transform(plaintext, protect: true);

    public static byte[] Unprotect(byte[] ciphertext) => Transform(ciphertext, protect: false);

    private static byte[] Transform(byte[] input, bool protect)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI 仅支持 Windows。");
        }

        var inputPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var output = default(DataBlob);
        try
        {
            inputPtr = Marshal.AllocHGlobal(input.Length);
            Marshal.Copy(input, 0, inputPtr, input.Length);
            entropyPtr = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entropyPtr, Entropy.Length);

            var inputBlob = new DataBlob { CbData = input.Length, PbData = inputPtr };
            var entropyBlob = new DataBlob { CbData = Entropy.Length, PbData = entropyPtr };

            var ok = protect
                ? CryptProtectData(ref inputBlob, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output)
                : CryptUnprotectData(ref inputBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out output);

            if (!ok)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var result = new byte[output.CbData];
            Marshal.Copy(output.PbData, result, 0, output.CbData);
            return result;
        }
        finally
        {
            if (inputPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(inputPtr);
            }

            if (entropyPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(entropyPtr);
            }

            if (output.PbData != IntPtr.Zero)
            {
                LocalFree(output.PbData);
            }
        }
    }
}
