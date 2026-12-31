using System.Diagnostics;
using System.IO;
using System.Text;

namespace Clicky.Windows.Services.Chat.Subscription;

// Shared helpers for locating and launching the official Claude and Codex CLIs.
internal static class SubscriptionCliProcess
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(2);

    // API keys take priority over subscription logins, and a stray key in the user's
    // environment would silently bill an API account instead of the subscription.
    private static readonly string[] EnvironmentVariablesThatBypassSubscription =
    [
        "ANTHROPIC_API_KEY",
        "ANTHROPIC_AUTH_TOKEN",
        "ANTHROPIC_BASE_URL",
        "CLAUDE_CODE_USE_BEDROCK",
        "CLAUDE_CODE_USE_VERTEX",
        "CLAUDE_CODE_USE_FOUNDRY",
        "CLAUDECODE",
        "OPENAI_API_KEY",
        "OPENAI_BASE_URL",
        "CODEX_API_KEY"
    ];

    // An empty folder, so the CLI never picks up instructions from one of the user's projects.
    public static string WorkspaceDirectoryPath
    {
        get
        {
            string workspaceDirectoryPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Clicky",
                "subscription-workspace");
            Directory.CreateDirectory(workspaceDirectoryPath);
            return workspaceDirectoryPath;
        }
    }

    public static string FindExecutable(string commandName, string installationHelpText)
    {
        List<string> searchDirectories =
        [
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm")
        ];

        foreach (string searchDirectory in searchDirectories)
        {
            foreach (string executableExtension in new[] { ".exe", ".cmd" })
            {
                string candidatePath = Path.Combine(searchDirectory.Trim().Trim('"'), commandName + executableExtension);
                if (Path.IsPathFullyQualified(candidatePath) && File.Exists(candidatePath))
                {
                    return candidatePath;
                }
            }
        }

        throw new InvalidOperationException(installationHelpText);
    }

    public static Process Start(string executablePath, IEnumerable<string> arguments)
    {
        UTF8Encoding utf8WithoutByteOrderMark = new(encoderShouldEmitUTF8Identifier: false);
        ProcessStartInfo processStartInfo = new()
        {
            FileName = executablePath,
            WorkingDirectory = WorkspaceDirectoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8WithoutByteOrderMark,
            StandardOutputEncoding = utf8WithoutByteOrderMark,
            StandardErrorEncoding = utf8WithoutByteOrderMark
        };

        foreach (string argument in arguments)
        {
            processStartInfo.ArgumentList.Add(argument);
        }

        foreach (string environmentVariableName in EnvironmentVariablesThatBypassSubscription)
        {
            processStartInfo.Environment.Remove(environmentVariableName);
        }

        return Process.Start(processStartInfo)
            ?? throw new InvalidOperationException($"Could not start {executablePath}.");
    }

    public static void KillAndDispose(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // The process exited between the check and the kill.
        }

        process.Dispose();
    }

    // Model names come from editable settings and end up on a command line.
    public static string ValidateModelName(string modelName)
    {
        if (modelName.Any(character => !char.IsAsciiLetterOrDigit(character) && !"-._[]".Contains(character)))
        {
            throw new InvalidOperationException($"'{modelName}' is not a valid model name. Check Clicky's settings.");
        }

        return modelName;
    }
}
