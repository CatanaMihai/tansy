namespace Clicky.Windows.Models.Assistant;

public sealed class ConnectorReadResult
{
    public bool WasHandled { get; init; }
    public bool WasSuccessful { get; init; }
    public bool IsConnectorConfigured { get; init; }
    public string SpokenResponse { get; init; } = "";
    public string Summary { get; init; } = "";
}
