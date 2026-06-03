using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Executors;

public sealed class SystemSettingsExecutor
{
    private readonly ISystemControlService systemControlService;

    public SystemSettingsExecutor(ISystemControlService systemControlService)
    {
        this.systemControlService = systemControlService;
    }

    public DesktopExecutionResult SetSystemVolume(DesktopAction action, DesktopObservation observation)
    {
        try
        {
            if (action.Mute.HasValue)
            {
                systemControlService.SetMute(action.Mute.Value);
                string muteLabel = action.Mute.Value ? "muted" : "unmuted";
                ClickyWindowsLogger.Log($"SystemSettingsExecutor: {muteLabel} system audio.");
                return Success($"{muteLabel} system audio.");
            }

            if (action.VolumePercent.HasValue)
            {
                int target = Math.Clamp(action.VolumePercent.Value, 0, 100);
                systemControlService.SetVolume(target);
                ClickyWindowsLogger.Log($"SystemSettingsExecutor: set volume to {target}%.");
                return Success($"set volume to {target} percent.");
            }

            if (action.VolumeDelta.HasValue)
            {
                SystemVolumeInfo current = systemControlService.GetCurrentVolume();
                systemControlService.AdjustVolume(action.VolumeDelta.Value);
                SystemVolumeInfo updated = systemControlService.GetCurrentVolume();
                string direction = action.VolumeDelta.Value > 0 ? "up" : "down";
                ClickyWindowsLogger.Log($"SystemSettingsExecutor: adjusted volume {direction} to {updated.VolumePercent}%.");
                return Success($"turned volume {direction} to {updated.VolumePercent} percent.");
            }

            return Fail(action, "no volume change instruction was provided.");
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("SystemSettingsExecutor.SetSystemVolume", ex);
            return Fail(action, "i couldn't change the volume.");
        }
    }

    private static DesktopExecutionResult Success(string message) =>
        new() { WasSuccessful = true, SpokenOutcome = message };

    private static DesktopExecutionResult Fail(DesktopAction action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = false
        };
}
