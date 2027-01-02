using System.Drawing;
using System.Windows.Forms;
using Tansy.Windows.Core;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Services.Board;

namespace Tansy.Windows.Services.Tray;

public sealed class TrayIconManager : IDisposable
{
    private readonly MainWindow mainWindow;
    private readonly ConversationOrchestrator conversationOrchestrator;
    private readonly BoardService board;
    private NotifyIcon? notifyIcon;

    public TrayIconManager(MainWindow initializedMainWindow, ConversationOrchestrator initializedConversationOrchestrator, BoardService initializedBoard)
    {
        board = initializedBoard;
        mainWindow = initializedMainWindow;
        conversationOrchestrator = initializedConversationOrchestrator;
    }

    public void Initialize()
    {
        using System.IO.Stream iconStream = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Tansy.Windows;component/Assets/Tansy.ico")).Stream;
        notifyIcon = new NotifyIcon
        {
            Text = "Tansy",
            Visible = true,
            Icon = new Icon(iconStream, SystemInformation.SmallIconSize),
            ContextMenuStrip = BuildContextMenu()
        };

        notifyIcon.MouseClick += (_, click) =>
        {
            if (click.Button == MouseButtons.Left)
            {
                mainWindow.BringForward();
            }
        };
    }

    public void ShowMessage(string title, string text) => notifyIcon?.ShowBalloonTip(10000, title, text, ToolTipIcon.None);

    public void Dispose()
    {
        notifyIcon?.Dispose();
        notifyIcon = null;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        ToolStripMenuItem openItem = new("Open Tansy", null, (_, _) => mainWindow.BringForward());
        ToolStripMenuItem notesItem = new("Notes", null, (_, _) => mainWindow.ShowNotes());
        ToolStripMenuItem boardItem = new("Board", null, (_, _) => board.Open());
        ToolStripMenuItem listeningItem = new("Listening", null, async (_, _) =>
        {
            if (conversationOrchestrator.IsRunning)
            {
                await conversationOrchestrator.StopAsync();
            }
            else
            {
                await conversationOrchestrator.StartAsync();
            }
        });
        ToolStripMenuItem quitItem = new("Quit Tansy", null, async (_, _) =>
        {
            await conversationOrchestrator.StopAsync();
            notifyIcon!.Visible = false;
            mainWindow.AllowCloseToExit();
        });

        ContextMenuStrip menu = new()
        {
            Font = new Font("Segoe UI", 9.5f),
            Padding = new Padding(4, 6, 4, 6)
        };
        menu.Items.AddRange([openItem, notesItem, boardItem, new ToolStripSeparator(), listeningItem, new ToolStripSeparator(), quitItem]);
        foreach (ToolStripMenuItem item in menu.Items.OfType<ToolStripMenuItem>())
        {
            item.Padding = new Padding(4, 5, 4, 5);
        }

        menu.HandleCreated += (_, _) => RoundCorners(menu.Handle);
        menu.Opening += (_, _) =>
        {
            listeningItem.Checked = conversationOrchestrator.IsRunning;
            TrayMenuColors colors = new(ThemeService.IsDark);
            menu.Renderer = new ToolStripProfessionalRenderer(colors) { RoundedEdges = false };
            foreach (ToolStripItem item in menu.Items)
            {
                item.ForeColor = colors.Text;
            }
        };
        return menu;
    }

    private static void RoundCorners(IntPtr handle)
    {
        const int cornerPreferenceAttribute = 33;
        int roundCorners = 2;
        _ = DwmSetWindowAttribute(handle, cornerPreferenceAttribute, ref roundCorners, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed class TrayMenuColors(bool isDark) : ProfessionalColorTable
    {
        private readonly Color background = isDark ? Color.FromArgb(0x32, 0x32, 0x34) : Color.White;
        private readonly Color hover = isDark ? Color.FromArgb(0x4A, 0x4A, 0x4E) : Color.FromArgb(0xE9, 0xE9, 0xEC);
        private readonly Color line = isDark ? Color.FromArgb(0x4A, 0x4A, 0x4E) : Color.FromArgb(0xD9, 0xD9, 0xDE);

        public Color Text { get; } = isDark ? Color.FromArgb(0xF5, 0xF5, 0xF7) : Color.FromArgb(0x1D, 0x1D, 0x1F);
        public override Color ToolStripDropDownBackground => background;
        public override Color ImageMarginGradientBegin => background;
        public override Color ImageMarginGradientMiddle => background;
        public override Color ImageMarginGradientEnd => background;
        public override Color MenuBorder => line;
        public override Color MenuItemBorder => hover;
        public override Color MenuItemSelected => hover;
        public override Color MenuItemSelectedGradientBegin => hover;
        public override Color MenuItemSelectedGradientEnd => hover;
        public override Color SeparatorDark => line;
        public override Color SeparatorLight => background;
        public override Color CheckBackground => hover;
        public override Color CheckSelectedBackground => hover;
        public override Color CheckPressedBackground => hover;
        public override Color ButtonSelectedBorder => hover;
    }
}
