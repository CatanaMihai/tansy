using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface ISystemControlService
{
    SystemVolumeInfo GetCurrentVolume();
    void SetVolume(int volumePercent);
    void AdjustVolume(int delta);
    void SetMute(bool muted);
}
