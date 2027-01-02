namespace Tansy.Windows.Configuration;

// Settings for running Tansy on the user's own Claude or ChatGPT subscription.
// Tansy only launches the officially installed, already signed-in CLI. It never
// reads, stores, or forwards the login credentials themselves.
public sealed class SubscriptionOptions
{
    public const string ClaudeRuntimeMode = "claude";
    public const string CodexRuntimeMode = "codex";

    // Opus checked maths working correctly every time in testing and answered sooner. Sonnet uses
    // less of the plan's allowance but sometimes called wrong working correct.
    public const string DefaultClaudeModel = "opus";

    public string ClaudeModel { get; init; } = DefaultClaudeModel;
    // How hard the model thinks. Low answers soonest, which suits commands and quick questions.
    public string UsualEffort { get; init; } = "low";
    // For explanations on the board, where a better example is worth a few seconds.
    public string CarefulEffort { get; init; } = "medium";

    // Blank means "use whichever model Codex picks by default".
    public string CodexModel { get; init; } = "";

    public static bool IsSubscriptionRuntimeMode(string runtimeMode) =>
        runtimeMode is ClaudeRuntimeMode or CodexRuntimeMode;
}
