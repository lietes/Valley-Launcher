using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Storage;

/// <summary>
/// Stores the Nexus credential encrypted with Windows DPAPI (current user).
/// The file never contains plaintext; corruption or another Windows user yields a
/// decrypt failure instead of leaking the key.
/// </summary>
public sealed class DpapiSecretStore
{
    private static readonly byte[] FileMagic = "VLNX"u8.ToArray();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ValleyLauncher/Nexus/v1");
    private const byte FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public DpapiSecretStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    public string? LastError { get; private set; }

    public bool Exists => File.Exists(FilePath);

    public NexusCredentials? Load()
    {
        LastError = null;
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(FilePath);
            if (bytes.Length < FileMagic.Length + 1 || !bytes.AsSpan(0, FileMagic.Length).SequenceEqual(FileMagic))
            {
                LastError = "凭据文件格式不正确。";
                return null;
            }

            if (bytes[FileMagic.Length] != FormatVersion)
            {
                LastError = "凭据文件版本不受支持。";
                return null;
            }

            var protectedBytes = bytes[(FileMagic.Length + 1)..];
            var plain = Unprotect(protectedBytes);
            if (plain is null)
            {
                LastError = "无法解密凭据（可能由其他 Windows 账户保存，或文件已损坏）。";
                return null;
            }

            var credentials = JsonSerializer.Deserialize<NexusCredentials>(plain, JsonOptions);
            if (credentials is null || string.IsNullOrWhiteSpace(credentials.ApiKey))
            {
                LastError = "凭据内容为空。";
                return null;
            }

            return credentials;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LastError = "读取凭据失败：" + ex.Message;
            return null;
        }
    }

    public bool Save(NexusCredentials credentials)
    {
        LastError = null;
        if (!OperatingSystem.IsWindows())
        {
            LastError = "当前系统不支持 DPAPI。";
            return false;
        }

        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(credentials, JsonOptions);
            var protectedBytes = Protect(json);
            if (protectedBytes is null)
            {
                LastError = "Windows DPAPI 加密失败。";
                return false;
            }

            var bytes = new byte[FileMagic.Length + 1 + protectedBytes.Length];
            FileMagic.CopyTo(bytes, 0);
            bytes[FileMagic.Length] = FormatVersion;
            protectedBytes.CopyTo(bytes, FileMagic.Length + 1);

            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            LastError = "保存凭据失败：" + ex.Message;
            return false;
        }
    }

    public void Delete()
    {
        LastError = null;
        try
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = "删除凭据失败：" + ex.Message;
        }
    }

    public static bool IsSupported => OperatingSystem.IsWindows();

    private static byte[]? Protect(byte[] plain)
    {
        var input = new DataBlob(plain);
        var entropy = new DataBlob(Entropy);
        try
        {
            if (!CryptProtectData(ref input, "ValleyLauncher Nexus API Key", ref entropy, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, out var output))
            {
                return null;
            }

            return ReadAndFree(output);
        }
        finally
        {
            input.Free();
            entropy.Free();
        }
    }

    private static byte[]? Unprotect(byte[] protectedBytes)
    {
        var input = new DataBlob(protectedBytes);
        var entropy = new DataBlob(Entropy);
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero,
                    IntPtr.Zero, CryptProtectUiForbidden, out var output))
            {
                return null;
            }

            return ReadAndFree(output);
        }
        finally
        {
            input.Free();
            entropy.Free();
        }
    }

    private static byte[] ReadAndFree(DataBlob blob)
    {
        try
        {
            var result = new byte[blob.Size];
            if (blob.Size > 0)
            {
                Marshal.Copy(blob.Data, result, 0, blob.Size);
            }

            return result;
        }
        finally
        {
            if (blob.Data != IntPtr.Zero)
            {
                LocalFree(blob.Data);
            }
        }
    }

    private const int CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob : IDisposable
    {
        public int Size;
        public IntPtr Data;

        public DataBlob(byte[] bytes)
        {
            Size = bytes.Length;
            Data = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
            if (bytes.Length > 0)
            {
                Marshal.Copy(bytes, 0, Data, bytes.Length);
            }
        }

        public readonly void Free()
        {
            if (Data != IntPtr.Zero)
            {
                LocalFree(Data);
            }
        }

        public readonly void Dispose() => Free();
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);
}
