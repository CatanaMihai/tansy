namespace Clicky.Windows.Configuration;

// Settings for running Clicky on the user's own Claude or ChatGPT subscription.
// Clicky only launches the officially installed, already signed-in CLI. It never
// reads, stores, or forwards the login credentials themselves.
public sealed class SubscriptionOptions
{
    public const string ClaudeRuntimeMode = "claude";
    public const string CodexRuntimeMode = "codex";

    // Opus checked maths working correctly every time in testing and answered sooner. Sonnet uses
    // less of the plan's allowance but sometimes called wrong working correct.
    public const string DefaultClaudeModel = "opus";

    public string ClaudeModel { get; init; } = DefaultClaudeModel;
    public string ClaudeEffort { get; init; } = "low";

    // Blank means "use whichever model Codex picks by default".
    public string CodexModel { get; init; } = "";

    public static bool IsSubscriptionRuntimeMode(string runtimeMode) =>
        runtimeMode is ClaudeRuntimeMode or CodexRuntimeMode;
}
