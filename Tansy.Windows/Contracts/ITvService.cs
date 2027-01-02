using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface ITvService
{
    // Whether a television has been paired. It may still be switched off.
    bool IsConnected { get; }
    string TvName { get; }
    // The apps and inputs seen last time. Never waits for the network.
    IReadOnlyList<string> AppNames { get; }

    // Whether the user's own start screen is installed on it.
    bool HasHome { get; }

    event EventHandler? Changed;

    // Finds the television and waits for the user to accept on it. Throws TvException with a message for the user.
    Task ConnectAsync(CancellationToken cancellationToken);
    void Disconnect();

    // The user has renewed their start screen on the television.
    string MarkHomeRenewed();

    // Returns a sentence about what happened. Throws TvException if it did not work.
    Task<string> RunAsync(TvCommand command, CancellationToken cancellationToken);
}

public sealed class TvException(string message) : Exception(message);
