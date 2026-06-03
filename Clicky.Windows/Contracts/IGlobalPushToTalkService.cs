namespace Clicky.Windows.Contracts;

public interface IGlobalPushToTalkService
{
    event EventHandler? PushToTalkPressed;
    event EventHandler? PushToTalkReleased;

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}
