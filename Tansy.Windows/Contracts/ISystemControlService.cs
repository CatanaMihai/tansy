using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface ISystemControlService
{
    SystemVolumeInfo GetCurrentVolume();
    void SetVolume(int volumePercent);
    void AdjustVolume(int delta);
    // Silences every speaker and headphone while the microphone is open, then puts them back.
    void MuteForListening();
    void RestoreAfterListening();
    void SetMute(bool muted);
}
