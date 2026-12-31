using System.IO;
using Clicky.Windows.Infrastructure;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Clicky.Windows.Services.Audio;

// The microphone with the computer's own sound removed, as an endless 16 kHz mono stream that
// the Windows speech recognizer can listen to.
public sealed class EchoCancelledMicrophoneStream : Stream
{
    private const int SampleRate = EchoCanceller.SampleRate;
    private const int HopSize = EchoCanceller.HopSize;
    private const int HistorySampleCount = SampleRate * 4;
    // Speaker audio may arrive slightly after the microphone audio it belongs to.
    private const int ProcessingLagSamples = SampleRate / 20;
    private const int MaximumClockDifferenceSamples = SampleRate / 10;
    private const int MaximumUnreadSamples = SampleRate * 5;

    private readonly object audioLock = new();
    private readonly EchoCanceller echoCanceller = new();
    private readonly short[] microphoneHistory = new short[HistorySampleCount];
    private readonly short[] referenceHistory = new short[HistorySampleCount];
    // One entry per hop, by position in the output stream.
    private readonly double[] microphoneEnergy = new double[SampleRate * 10 / HopSize];
    private readonly double[] cleanEnergy = new double[SampleRate * 10 / HopSize];
    private readonly Queue<byte> unreadBytes = new();

    private WaveInEvent? microphoneCapture;
    private WasapiLoopbackCapture? speakerCapture;
    private string speakerDeviceId = "";
    private System.Threading.Timer? deviceCheckTimer;
    private long receivedMicrophoneSamples;
    private long processedSamples;
    private long receivedReferenceSamples;
    private double resamplingPosition;
    private long outputHopCount;
    private bool isStopped;

    // While paused the stream carries silence, so the recognizer has nothing to react to.
    public bool IsPaused { get; set; }

    public void Start()
    {
        StartMicrophone();
        CheckDevices();
        deviceCheckTimer = new System.Threading.Timer(_ => CheckDevices(), null, 3000, 3000);
    }

    // How much of the sound in this part of the stream came from the room and not the speakers,
    // from 0 to 1.
    public double GetRoomSoundShare(TimeSpan start, TimeSpan duration)
    {
        lock (audioLock)
        {
            long firstHop = (long)(start.TotalSeconds * SampleRate / HopSize);
            long lastHop = Math.Min(outputHopCount, firstHop + (long)(duration.TotalSeconds * SampleRate / HopSize) + 1);
            if (firstHop < 0 || lastHop <= firstHop || outputHopCount - firstHop > cleanEnergy.Length)
            {
                return 1;
            }

            double microphoneTotal = 0;
            double cleanTotal = 0;
            for (long hop = firstHop; hop < lastHop; hop += 1)
            {
                microphoneTotal += microphoneEnergy[hop % microphoneEnergy.Length];
                cleanTotal += cleanEnergy[hop % cleanEnergy.Length];
            }

            return microphoneTotal <= 0 ? 1 : Math.Sqrt(cleanTotal / microphoneTotal);
        }
    }

    private void StartMicrophone()
    {
        WaveInEvent capture = new()
        {
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 50,
            NumberOfBuffers = 4
        };
        capture.DataAvailable += HandleMicrophoneAudio;
        capture.RecordingStopped += (_, eventArgs) =>
        {
            if (eventArgs.Exception is not null)
            {
                ClickyWindowsLogger.LogException("EchoCancelledMicrophoneStream.Microphone", eventArgs.Exception);
            }

            lock (audioLock)
            {
                if (ReferenceEquals(microphoneCapture, capture))
                {
                    // The next device check opens it again, for example after it was unplugged.
                    microphoneCapture = null;
                }
            }
        };
        capture.StartRecording();
        microphoneCapture = capture;
    }

    // Follows the user when they switch from speakers to headphones or plug a microphone back in.
    private void CheckDevices()
    {
        try
        {
            if (isStopped)
            {
                return;
            }

            if (microphoneCapture is null)
            {
                StartMicrophone();
            }

            using MMDeviceEnumerator enumerator = new();
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            {
                return;
            }

            MMDevice speaker = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (speaker.ID == speakerDeviceId && speakerCapture is not null)
            {
                speaker.Dispose();
                return;
            }

            StopSpeakerCapture();
            WasapiLoopbackCapture capture = new(speaker);
            capture.DataAvailable += HandleSpeakerAudio;
            capture.RecordingStopped += (_, _) =>
            {
                if (ReferenceEquals(speakerCapture, capture))
                {
                    speakerCapture = null;
                }
            };
            resamplingPosition = 0;
            capture.StartRecording();
            speakerCapture = capture;
            speakerDeviceId = speaker.ID;
            ClickyWindowsLogger.Log($"EchoCancelledMicrophoneStream: removing the sound of '{speaker.FriendlyName}' from the microphone.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("EchoCancelledMicrophoneStream.CheckDevices", exception);
        }
    }

    private void HandleSpeakerAudio(object? sender, WaveInEventArgs e)
    {
        if (sender is not WasapiLoopbackCapture capture || e.BytesRecorded == 0
            || capture.WaveFormat.BitsPerSample != 32)
        {
            return;
        }

        int channelCount = capture.WaveFormat.Channels;
        int frameCount = e.BytesRecorded / capture.WaveFormat.BlockAlign;
        double step = capture.WaveFormat.SampleRate / (double)SampleRate;
        lock (audioLock)
        {
            // Nothing arrives while the computer is silent, and the two devices' clocks drift apart.
            long expectedPosition = receivedMicrophoneSamples - (long)(frameCount / step);
            if (Math.Abs(expectedPosition - receivedReferenceSamples) > MaximumClockDifferenceSamples)
            {
                receivedReferenceSamples = Math.Max(0, expectedPosition);
            }

            for (; resamplingPosition < frameCount; resamplingPosition += step)
            {
                int firstFrame = (int)resamplingPosition;
                int lastFrame = Math.Clamp((int)(resamplingPosition + step), firstFrame + 1, Math.Max(firstFrame + 1, frameCount));
                float total = 0;
                for (int frame = firstFrame; frame < lastFrame; frame += 1)
                {
                    for (int channel = 0; channel < channelCount; channel += 1)
                    {
                        total += BitConverter.ToSingle(e.Buffer, (frame * channelCount + channel) * sizeof(float));
                    }
                }

                float sample = total / ((lastFrame - firstFrame) * channelCount);
                referenceHistory[receivedReferenceSamples % HistorySampleCount] =
                    (short)(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
                receivedReferenceSamples += 1;
            }

            resamplingPosition -= frameCount;
        }
    }

    private void HandleMicrophoneAudio(object? sender, WaveInEventArgs e)
    {
        Span<short> microphoneHop = stackalloc short[HopSize];
        Span<short> referenceHop = stackalloc short[HopSize];
        Span<short> cleanHop = stackalloc short[HopSize];
        lock (audioLock)
        {
            for (int index = 0; index + 1 < e.BytesRecorded; index += 2)
            {
                microphoneHistory[receivedMicrophoneSamples % HistorySampleCount] = BitConverter.ToInt16(e.Buffer, index);
                receivedMicrophoneSamples += 1;
            }

            while (receivedMicrophoneSamples - processedSamples >= HopSize + ProcessingLagSamples)
            {
                for (int index = 0; index < HopSize; index += 1)
                {
                    long position = (processedSamples + index) % HistorySampleCount;
                    microphoneHop[index] = microphoneHistory[position];
                    referenceHop[index] = referenceHistory[position];
                    referenceHistory[position] = 0;
                }

                processedSamples += HopSize;
                cleanHop.Clear();
                if (!IsPaused)
                {
                    // Skipped while paused, because the speakers are muted then and the canceller
                    // would forget what they sound like.
                    echoCanceller.Process(microphoneHop, referenceHop, cleanHop);
                }

                AppendOutput(microphoneHop, cleanHop);
            }

            Monitor.PulseAll(audioLock);
        }
    }

    private void AppendOutput(ReadOnlySpan<short> microphoneHop, ReadOnlySpan<short> cleanHop)
    {
        if (unreadBytes.Count > MaximumUnreadSamples * sizeof(short))
        {
            return;
        }

        double microphoneTotal = 0;
        double cleanTotal = 0;
        for (int index = 0; index < HopSize; index += 1)
        {
            microphoneTotal += (double)microphoneHop[index] * microphoneHop[index];
            cleanTotal += (double)cleanHop[index] * cleanHop[index];
            unreadBytes.Enqueue((byte)(cleanHop[index] & 0xFF));
            unreadBytes.Enqueue((byte)(cleanHop[index] >> 8));
        }

        microphoneEnergy[outputHopCount % microphoneEnergy.Length] = microphoneTotal;
        cleanEnergy[outputHopCount % cleanEnergy.Length] = cleanTotal;
        outputHopCount += 1;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (audioLock)
        {
            // The recognizer treats a short read as the end of the recording.
            while (unreadBytes.Count < count && !isStopped)
            {
                Monitor.Wait(audioLock, 500);
            }

            if (isStopped)
            {
                return 0;
            }

            for (int index = 0; index < count; index += 1)
            {
                buffer[offset + index] = unreadBytes.Dequeue();
            }

            return count;
        }
    }

    private void StopSpeakerCapture()
    {
        WasapiLoopbackCapture? capture = speakerCapture;
        speakerCapture = null;
        capture?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !isStopped)
        {
            lock (audioLock)
            {
                isStopped = true;
                Monitor.PulseAll(audioLock);
            }

            deviceCheckTimer?.Dispose();
            microphoneCapture?.Dispose();
            StopSpeakerCapture();
        }

        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => -1;
    public override long Position { get => 0; set { } }
    public override long Seek(long offset, SeekOrigin origin) => 0;
    public override void Flush() { }
    public override void SetLength(long value) { }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
