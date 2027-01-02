using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Tv;

// HardwareAddress stays the same when the router gives the television another address, and is
// what wakes it up.
public sealed record PairedTv(string Name, string Address, string HardwareAddress, string AccessKey, IReadOnlyList<string> AppNames);

// Keeps the pairing encrypted, readable only by this Windows account.
public sealed class LgTvStore(string settingsDirectoryPath)
{
    private readonly string filePath = Path.Combine(settingsDirectoryPath, "lg-tv.dat");

    public PairedTv? Load()
    {
        try
        {
            return File.Exists(filePath)
                ? JsonSerializer.Deserialize<PairedTv>(ProtectedData.Unprotect(File.ReadAllBytes(filePath), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            TansyWindowsLogger.LogException("LgTvStore.Load", exception);
            return null;
        }
    }

    public void Save(PairedTv tv)
    {
        Directory.CreateDirectory(settingsDirectoryPath);
        File.WriteAllBytes(filePath, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tv), null, DataProtectionScope.CurrentUser));
    }

    public void Delete() => File.Delete(filePath);
}
