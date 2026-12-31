namespace Clicky.Windows.Configuration;

// Settings for running Clicky on the user's own Claude or ChatGPT subscription.
// Clicky only launches the officially installed, already signed-in CLI. It never
// reads, stores, or forwards the login credentials themselves.
public sealed class SubscriptionOptions
{
    public const string ClaudeRuntimeMode = "claude";
    public const string CodexRuntimeMode = "codex";
    public const string DefaultClaudeModel = "sonnet";

    public string ClaudeModel { get; init; } = DefaultClaudeModel;

    // Blank means "use whichever model Codex picks by default".
    public string CodexModel { get; init; } = "";

    public static bool IsSubscriptionRuntimeMode(string runtimeMode) =>
        runtimeMode is ClaudeRuntimeMode or CodexRuntimeMode;
}
