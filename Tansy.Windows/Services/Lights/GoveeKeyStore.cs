using System.IO;
using System.Security.Cryptography;
using System.Text;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Lights;

// Keeps the Govee key encrypted, readable only by this Windows account.
public sealed class GoveeKeyStore(string settingsDirectoryPath)
{
    private readonly string filePath = Path.Combine(settingsDirectoryPath, "govee-key.dat");

    public string Load()
    {
        try
        {
            return File.Exists(filePath)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(filePath), null, DataProtectionScope.CurrentUser))
                : "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            TansyWindowsLogger.LogException("GoveeKeyStore.Load", exception);
            return "";
        }
    }

    public void Save(string apiKey)
    {
        Directory.CreateDirectory(settingsDirectoryPath);
        File.WriteAllBytes(filePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(apiKey), null, DataProtectionScope.CurrentUser));
    }

    public void Delete() => File.Delete(filePath);
}
