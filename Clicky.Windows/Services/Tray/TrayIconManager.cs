using System.Drawing;
using System.Windows.Forms;
using Clicky.Windows.Core;

namespace Clicky.Windows.Services.Tray;

public sealed class TrayIconManager : IDisposable
{
    private readonly MainWindow mainWindow;
    private readonly ConversationOrchestrator conversationOrchestrator;
    private NotifyIcon? notifyIcon;

    public TrayIconManager(MainWindow initializedMainWindow, ConversationOrchestrator initializedConversationOrchestrator)
    {
        mainWindow = initializedMainWindow;
        conversationOrchestrator = initializedConversationOrchestrator;
    }

    public void Initialize()
    {
        notifyIcon = new NotifyIcon
        {
            Text = "Clicky for Windows",
            Visible = true,
            Icon = SystemIcons.Information,
            ContextMenuStrip = BuildContextMenu()
        };

        notifyIcon.DoubleClick += (_, _) => ShowMainWindow();
    }

    public void Dispose()
    {
        notifyIcon?.Dispose();
        notifyIcon = null;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        ContextMenuStrip contextMenuStrip = new();

        ToolStripMenuItem showItem = new("Open Clicky");
        showItem.Click += (_, _) => ShowMainWindow();

        ToolStripMenuItem hideItem = new("Hide to Tray");
        hideItem.Click += (_, _) => mainWindow.HideToTray();

        ToolStripMenuItem startItem = new("Start");
        startItem.Click += async (_, _) => await conversationOrchestrator.StartAsync();

        ToolStripMenuItem stopItem = new("Stop");
        stopItem.Click += async (_, _) => await conversationOrchestrator.StopAsync();

        ToolStripMenuItem exitItem = new("Exit");
        exitItem.Click += async (_, _) =>
        {
            await conversationOrchestrator.StopAsync();
            notifyIcon!.Visible = false;
            mainWindow.AllowCloseToExit();
        };

        contextMenuStrip.Items.Add(showItem);
        contextMenuStrip.Items.Add(hideItem);
        contextMenuStrip.Items.Add(startItem);
        contextMenuStrip.Items.Add(stopItem);
        contextMenuStrip.Items.Add(new ToolStripSeparator());
        contextMenuStrip.Items.Add(exitItem);

        return contextMenuStrip;
    }

    private void ShowMainWindow()
    {
        mainWindow.Show();
        if (mainWindow.WindowState == System.Windows.WindowState.Minimized)
        {
            mainWindow.WindowState = System.Windows.WindowState.Normal;
        }
        mainWindow.Activate();
    }
}
