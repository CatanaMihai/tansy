using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface ILightService
{
    bool IsConnected { get; }
    // The lights known so far. Never waits for the network.
    IReadOnlyList<string> LightNames { get; }

    event EventHandler? Changed;

    // Checks the key before keeping it. Throws LightException with a message for the user.
    Task ConnectAsync(string apiKey, CancellationToken cancellationToken);
    Task RefreshAsync(CancellationToken cancellationToken);
    void Disconnect();

    // Returns a sentence about what changed. Throws LightException if any light did not follow.
    Task<string> ChangeAsync(LightChange change, CancellationToken cancellationToken);
}

public sealed class LightException(string message) : Exception(message);
