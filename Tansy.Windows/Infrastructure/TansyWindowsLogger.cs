using System.IO;

namespace Tansy.Windows.Infrastructure;

public static class TansyWindowsLogger
{
    private static readonly object LogWriteLock = new();

    public static string LogDirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tansy");

    public static string LogFilePath => Path.Combine(LogDirectoryPath, "windows-log.txt");

    public static void Log(string message)
    {
        lock (LogWriteLock)
        {
            Directory.CreateDirectory(LogDirectoryPath);
            File.AppendAllText(
                LogFilePath,
                $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] {message}{Environment.NewLine}");
        }
    }

    public static void LogException(string context, Exception exception)
    {
        Log($"{context}: {exception}");
    }
}
