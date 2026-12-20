using System.Runtime.InteropServices;
using System.Text;

namespace SplitConnect.Core.Security;

/// <summary>
/// Enkripsi kredensial lokal berbasis Windows DPAPI (CurrentUser) dan redaksi otomatis untuk log.
/// </summary>
public static class DpapiSecretProtector
{
    private const string Prefix = "dpapi:";
    private const int CryptProtectUiForbidden = 0x1;

    private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("SplitConnect.Vpn.DPAPI.v1");

    public static string ProtectToBase64(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        byte[] inputBytes = Encoding.UTF8.GetBytes(plaintext);
        GCHandle inputHandle = GCHandle.Alloc(inputBytes, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(EntropyBytes, GCHandleType.Pinned);
        DataBlob outBlob = default;

        try
        {
            var inBlob = new DataBlob
            {
                cbData = inputBytes.Length,
                pbData = inputHandle.AddrOfPinnedObject()
            };
            var entropyBlob = new DataBlob
            {
                cbData = EntropyBytes.Length,
                pbData = entropyHandle.AddrOfPinnedObject()
            };

            bool ok = CryptProtectData(
                ref inBlob,
                "SplitConnect VPN Credential",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok || outBlob.pbData == IntPtr.Zero || outBlob.cbData <= 0)
            {
                return string.Empty;
            }

            byte[] cipherBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, cipherBytes, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(cipherBytes);
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            Array.Clear(inputBytes, 0, inputBytes.Length);
            if (inputHandle.IsAllocated)
            {
                inputHandle.Free();
            }
            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string UnprotectFromBase64(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue) ||
            !protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }

        GCHandle cipherHandle = GCHandle.Alloc(cipherBytes, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(EntropyBytes, GCHandleType.Pinned);
        DataBlob outBlob = default;

        try
        {
            var inBlob = new DataBlob
            {
                cbData = cipherBytes.Length,
                pbData = cipherHandle.AddrOfPinnedObject()
            };
            var entropyBlob = new DataBlob
            {
                cbData = EntropyBytes.Length,
                pbData = entropyHandle.AddrOfPinnedObject()
            };

            bool ok = CryptUnprotectData(
                ref inBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok || outBlob.pbData == IntPtr.Zero || outBlob.cbData <= 0)
            {
                return string.Empty;
            }

            byte[] plainBytes = new byte[outBlob.cbData];
            try
            {
                Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (cipherHandle.IsAllocated)
            {
                cipherHandle.Free();
            }
            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string RedactSecrets(string message, IEnumerable<string?> secrets)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        string result = message;
        foreach (string? secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
            }
        }

        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
