namespace Tansy.Windows.Contracts;

// 16-bit, 16 kHz mono sound. Positions count samples since the microphone was first opened.
public interface IMicrophone
{
    // Raised about 20 times a second with the newest sound.
    event Action<short[]>? AudioAvailable;

    long Position { get; }

    // Each Open needs a Close. The microphone is in use as long as anyone has it open.
    void Open();
    void Close();

    // Sound from the last twelve seconds.
    short[] GetAudio(long start, long end);

    // How much of the sound came from the room and not the computer's speakers, from 0 to 1.
    double GetRoomSoundShare(long start, long end);
}
