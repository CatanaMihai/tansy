using System.Runtime.InteropServices;

namespace Clicky.Windows.Infrastructure;

// Keeps one Clicky running, because two would both listen to the microphone and answer. Opening it
// again brings up the window of the one that is already there.
public sealed class SingleInstance
{
    // Clicky's own restart opens the new copy before the old one has finished closing.
    public const string RestartArgument = "--restarted";
    private static readonly TimeSpan LongestWaitForOldCopy = TimeSpan.FromSeconds(15);
    private const string RunningName = @"Local\ClickyWindows.Running";
    private const string OpenRequestName = @"Local\ClickyWindows.OpenRequest";
    private const int AnyProcess = -1;

    // Never released: Windows frees it once the process is completely gone.
    private readonly Mutex runningMutex = new(false, RunningName);
    private readonly EventWaitHandle openRequest = new(false, EventResetMode.AutoReset, OpenRequestName);
    private RegisteredWaitHandle? openRequestRegistration;

    public bool TryBecomeRunningCopy(bool isRestart)
    {
        try
        {
            return runningMutex.WaitOne(isRestart ? LongestWaitForOldCopy : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous copy has just closed, so this one takes over.
            return true;
        }
    }

    public void AskRunningCopyToOpen()
    {
        // Windows only lets the program the user just opened put a window in front.
        AllowSetForegroundWindow(AnyProcess);
        openRequest.Set();
    }

    // The handler runs on a background thread.
    public void WhenAskedToOpen(Action handler) =>
        openRequestRegistration = ThreadPool.RegisterWaitForSingleObject(
            openRequest, (_, _) => handler(), null, Timeout.Infinite, executeOnlyOnce: false);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
