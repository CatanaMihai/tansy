using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

public interface IChatClient
{
    Task<string> StreamResponseAsync(
        ChatRequest chatRequest,
        Action<ChatStreamUpdate> onStreamUpdate,
        CancellationToken cancellationToken);
}
