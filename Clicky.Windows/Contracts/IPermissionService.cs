using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface IPermissionService
{
    Task<PermissionSnapshot> GetPermissionSnapshotAsync(CancellationToken cancellationToken);
    Task<bool> CheckMicrophoneAccessAsync(CancellationToken cancellationToken);
    Task<bool> CheckScreenCaptureAccessAsync(CancellationToken cancellationToken);
    Task<bool> CheckGlobalShortcutAccessAsync(CancellationToken cancellationToken);
    Task OpenMicrophonePrivacySettingsAsync(CancellationToken cancellationToken);
    Task OpenScreenCaptureGuidanceAsync(CancellationToken cancellationToken);
}
