using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface IChatClient
{
    Task<string> StreamResponseAsync(
        ChatRequest chatRequest,
        Action<ChatStreamUpdate> onStreamUpdate,
        CancellationToken cancellationToken);
}
