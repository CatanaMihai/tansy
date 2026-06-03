using System.IO;

namespace Clicky.Windows.Infrastructure;

public static class ClickyWindowsLogger
{
    private static readonly object LogWriteLock = new();

    public static string LogDirectoryPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clicky");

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
