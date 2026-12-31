using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Clicky.Windows.Services.Overlay;

// Calls back on the window thread once for every frame the monitor shows. WPF's own timer runs
// at under 40 steps a second and gives way to all other work, which made the orb stutter.
internal sealed class FrameClock
{
    private readonly Dispatcher dispatcher;
    private readonly Func<bool> needsFrame;
    private readonly Action renderFrame;
    private readonly ManualResetEventSlim isRunning = new(false);
    private int isFramePending;

    // needsFrame is asked on another thread, and lets frames be skipped while nothing moves.
    public FrameClock(Dispatcher initializedDispatcher, Func<bool> initializedNeedsFrame, Action initializedRenderFrame)
    {
        dispatcher = initializedDispatcher;
        needsFrame = initializedNeedsFrame;
        renderFrame = initializedRenderFrame;
        new Thread(Run) { IsBackground = true, Name = "Orb frame clock", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public void Start() => isRunning.Set();

    public void Stop() => isRunning.Reset();

    private void Run()
    {
        while (!dispatcher.HasShutdownStarted)
        {
            isRunning.Wait();
            // Returns when Windows has put the next frame on screen.
            if (DwmFlush() != 0)
            {
                Thread.Sleep(16);
            }

            // One at a time, so frames never pile up while the window thread is busy.
            if (needsFrame() && Interlocked.Exchange(ref isFramePending, 1) == 0)
            {
                dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                {
                    Interlocked.Exchange(ref isFramePending, 0);
                    renderFrame();
                });
            }
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
