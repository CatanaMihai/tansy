using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Services.Desktop;

namespace Tansy.Windows.Services.Progress;

// Puts an action into plain words and works out what would reverse it.
internal static class ActionReversal
{
    // Null for things not worth remembering, such as scrolling.
    public static string? Describe(DesktopAction action, DesktopObservation before)
    {
        string windowName = NameOf(WindowFinder.Find(action.Target, before), action);
        string target = action.Target?.ElementName ?? action.Text ?? "";
        return action.ActionType switch
        {
            DesktopActionType.open_app => $"Opened {action.Target?.AppName}",
            DesktopActionType.focus_window => $"Switched to {windowName}",
            DesktopActionType.move_window_to_display => $"Moved {windowName} to screen {action.DisplayNumber ?? 1}",
            DesktopActionType.minimize_window => $"Minimized {windowName}",
            DesktopActionType.minimize_all_windows => "Minimized every window",
            DesktopActionType.restore_window => $"Restored {windowName}",
            DesktopActionType.maximize_window => $"Maximized {windowName}",
            DesktopActionType.close_window => $"Closed {windowName}",
            DesktopActionType.open_url => $"Opened {action.Url}",
            DesktopActionType.browser_search => $"Searched the web for \"{action.Query}\"",
            DesktopActionType.browser_open_youtube_video => $"Opened a video: {action.Query}",
            DesktopActionType.switch_browser_tab => $"Switched to the tab {action.Target?.WindowTitle}",
            DesktopActionType.type_text or DesktopActionType.set_focused_text => $"Typed \"{Shorten(action.Text ?? "")}\" in {windowName}",
            DesktopActionType.write_code => $"Wrote code in {windowName}: {Shorten((action.Text ?? "").Trim())}",
            DesktopActionType.press_keys => $"Pressed {string.Join(" + ", action.Keys ?? [])}",
            DesktopActionType.set_system_volume => action.Mute switch
            {
                true => "Muted the sound",
                false => "Unmuted the sound",
                null => action.VolumePercent is int percent ? $"Set the volume to {percent}%" : $"Turned the volume {(action.VolumeDelta > 0 ? "up" : "down")}"
            },
            DesktopActionType.set_light => $"Changed the lights: {action.Light}",
            DesktopActionType.control_tv => $"On the TV: {action.Tv}",
            DesktopActionType.media_play_pause => before.ActiveMediaSessions.Any(session => session.IsPlaying) ? "Paused the music" : "Started the music again",
            DesktopActionType.media_next => "Skipped to the next track",
            DesktopActionType.media_previous => "Went back a track",
            DesktopActionType.play_media_query => $"Played {action.Query}",
            DesktopActionType.click_visible_target or DesktopActionType.click_ui_element => $"Clicked {(target.Length > 0 ? $"\"{Shorten(target)}\"" : "something")} in {windowName}",
            DesktopActionType.open_new_document => $"Started a new document in {windowName}",
            DesktopActionType.run_app_workflow => $"{(action.WorkflowName ?? "").Replace('_', ' ')} {Shorten(action.Text ?? "")}".Trim(),
            DesktopActionType.open_file => $"Opened the file {System.IO.Path.GetFileName(action.Text)}",
            _ => null
        };
    }

    // Null when Tansy cannot be sure of putting it back exactly. Pages, clicks and closed windows
    // need someone to look at the screen first.
    public static DesktopAction? Reverse(DesktopAction action, DesktopObservation before)
    {
        WindowInfo? window = WindowFinder.Find(action.Target, before);
        switch (action.ActionType)
        {
            case DesktopActionType.open_app when WindowFinder.FindAll(action.Target?.AppName ?? "", before.OpenWindows).Count == 0:
                return new DesktopAction { ActionType = DesktopActionType.close_window, Target = new DesktopActionTarget { Kind = TargetKind.app, AppName = action.Target?.AppName } };

            case DesktopActionType.open_app or DesktopActionType.focus_window when before.ForegroundWindow is { } previousWindow
                && previousWindow.ProcessId != Environment.ProcessId:
                return ForWindow(DesktopActionType.focus_window, previousWindow);

            case DesktopActionType.minimize_window when window is not null:
                return ForWindow(DesktopActionType.focus_window, window);

            case DesktopActionType.maximize_window when window is { IsMaximized: false }:
                return ForWindow(DesktopActionType.restore_window, window);

            case DesktopActionType.restore_window when window is { IsMaximized: true }:
                return ForWindow(DesktopActionType.maximize_window, window);

            case DesktopActionType.minimize_all_windows:
                return new DesktopAction { ActionType = DesktopActionType.press_keys, Keys = ["win", "shift", "m"] };

            case DesktopActionType.move_window_to_display when window is not null && FindDisplay(window, before.ScreenCaptures) is int display:
                return ForWindow(DesktopActionType.move_window_to_display, window, display);

            case DesktopActionType.set_system_volume:
                return new DesktopAction
                {
                    ActionType = DesktopActionType.set_system_volume,
                    Mute = action.Mute is null ? null : before.SystemVolume.IsMuted,
                    VolumePercent = before.SystemVolume.VolumePercent
                };

            case DesktopActionType.type_text or DesktopActionType.write_code when window is not null:
                return ForWindow(DesktopActionType.press_keys, window, keys: ["ctrl", "z"]);

            // A light cannot say how it was before, except when all that changed was on or off.
            case DesktopActionType.set_light when action.Light is { TurnOn: bool turnOn, BrightnessPercent: null, BrightnessDelta: null, Color: null, ColorTemperatureKelvin: null } light:
                return new DesktopAction { ActionType = DesktopActionType.set_light, Light = new LightChange { LightNames = light.LightNames, TurnOn = !turnOn } };

            case DesktopActionType.control_tv when action.Tv is { Name: TvCommand.Pause }:
                return new DesktopAction { ActionType = DesktopActionType.control_tv, Tv = new TvCommand { Name = TvCommand.Resume } };

            case DesktopActionType.media_play_pause:
                return new DesktopAction { ActionType = DesktopActionType.media_play_pause };

            case DesktopActionType.media_next:
                return new DesktopAction { ActionType = DesktopActionType.media_previous };

            case DesktopActionType.media_previous:
                return new DesktopAction { ActionType = DesktopActionType.media_next };

            default:
                return null;
        }
    }

    private static DesktopAction ForWindow(DesktopActionType actionType, WindowInfo window, int? display = null, string[]? keys = null) => new()
    {
        ActionType = actionType,
        Target = new DesktopActionTarget { Kind = TargetKind.window, WindowHandleHint = window.Handle.ToInt64() },
        DisplayNumber = display,
        Keys = keys
    };

    private static int? FindDisplay(WindowInfo window, IReadOnlyList<CompanionScreenCapture> screens)
    {
        double middleX = window.Left + (window.Width / 2.0);
        double middleY = window.Top + (window.Height / 2.0);
        int index = screens.ToList().FindIndex(screen =>
            middleX >= screen.VirtualLeft && middleX < screen.VirtualLeft + screen.PixelWidth
            && middleY >= screen.VirtualTop && middleY < screen.VirtualTop + screen.PixelHeight);
        return index < 0 ? null : index + 1;
    }

    private static string NameOf(WindowInfo? window, DesktopAction action) =>
        window is null ? action.Target?.AppName ?? action.Target?.WindowTitle ?? "the window in use"
        : window.Title.Length > 0 ? Shorten(window.Title)
        : window.AppName;

    private static string Shorten(string text)
    {
        const int longest = 60;
        string line = text.Replace('\r', ' ').Replace('\n', ' ');
        return line.Length > longest ? $"{line[..longest]}..." : line;
    }
}
