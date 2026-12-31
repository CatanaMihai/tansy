using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Tansy.Windows.Services.Audio;

// The microphone with the computer's own sound removed. The wake word and the recording of a
// request share it, so a request can begin before the wake word was confirmed.
public sealed class EchoCancelledMicrophone : IMicrophone, IDisposable
{
    private const int SampleRate = EchoCanceller.SampleRate;
    private const int HopSize = EchoCanceller.HopSize;
    private const int HistorySampleCount = SampleRate * 4;
    // Speaker audio may arrive slightly after the microphone audio it belongs to.
    private const int ProcessingLagSamples = SampleRate / 20;
    private const int MaximumClockDifferenceSamples = SampleRate / 10;
    private const int CleanHistorySampleCount = SampleRate * 12;

    private readonly object audioLock = new();
    private readonly EchoCanceller echoCanceller = new();
    private readonly short[] microphoneHistory = new short[HistorySampleCount];
    private readonly short[] referenceHistory = new short[HistorySampleCount];
    private readonly short[] cleanHistory = new short[CleanHistorySampleCount];
    // One entry per hop, by position in the clean sound.
    private readonly double[] microphoneEnergy = new double[CleanHistorySampleCount / HopSize];
    private readonly double[] cleanEnergy = new double[CleanHistorySampleCount / HopSize];

    private WaveInEvent? microphoneCapture;
    private WasapiLoopbackCapture? speakerCapture;
    private string speakerDeviceId = "";
    private System.Threading.Timer? deviceCheckTimer;
    private long receivedMicrophoneSamples;
    private long processedSamples;
    private long receivedReferenceSamples;
    private double resamplingPosition;
    private long outputHopCount;
    private int userCount;

    public event Action<short[]>? AudioAvailable;

    public long Position
    {
        get
        {
            lock (audioLock)
            {
                return outputHopCount * HopSize;
            }
        }
    }

    public void Open()
    {
        if (Interlocked.Increment(ref userCount) > 1)
        {
            return;
        }

        try
        {
            StartMicrophone();
        }
        catch
        {
            Interlocked.Decrement(ref userCount);
            throw;
        }

        CheckDevices();
        deviceCheckTimer = new System.Threading.Timer(_ => CheckDevices(), null, 3000, 3000);
    }

    public void Close()
    {
        if (Interlocked.Decrement(ref userCount) == 0)
        {
            StopCapture();
        }
    }

    public short[] GetAudio(long start, long end)
    {
        lock (audioLock)
        {
            long newest = outputHopCount * HopSize;
            end = Math.Min(end, newest);
            start = Math.Max(start, Math.Max(0, newest - CleanHistorySampleCount));
            short[] audio = new short[Math.Max(0, end - start)];
            for (int index = 0; index < audio.Length; index += 1)
            {
                audio[index] = cleanHistory[(start + index) % CleanHistorySampleCount];
            }

            return audio;
        }
    }

    public double GetRoomSoundShare(long start, long end)
    {
        lock (audioLock)
        {
            long firstHop = start / HopSize;
            long lastHop = Math.Min(outputHopCount, end / HopSize + 1);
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
                TansyWindowsLogger.LogException("EchoCancelledMicrophone.Microphone", eventArgs.Exception);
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
            if (Volatile.Read(ref userCount) <= 0)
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
            TansyWindowsLogger.Log($"EchoCancelledMicrophone: removing the sound of '{speaker.FriendlyName}' from the microphone.");
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("EchoCancelledMicrophone.CheckDevices", exception);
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
        short[] newAudio;
        lock (audioLock)
        {
            for (int index = 0; index + 1 < e.BytesRecorded; index += 2)
            {
                microphoneHistory[receivedMicrophoneSamples % HistorySampleCount] = BitConverter.ToInt16(e.Buffer, index);
                receivedMicrophoneSamples += 1;
            }

            long firstNewSample = outputHopCount * HopSize;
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
                echoCanceller.Process(microphoneHop, referenceHop, cleanHop);
                AppendOutput(microphoneHop, cleanHop);
            }

            newAudio = GetAudio(firstNewSample, outputHopCount * HopSize);
        }

        if (newAudio.Length > 0)
        {
            AudioAvailable?.Invoke(newAudio);
        }
    }

    private void AppendOutput(ReadOnlySpan<short> microphoneHop, ReadOnlySpan<short> cleanHop)
    {
        double microphoneTotal = 0;
        double cleanTotal = 0;
        for (int index = 0; index < HopSize; index += 1)
        {
            microphoneTotal += (double)microphoneHop[index] * microphoneHop[index];
            cleanTotal += (double)cleanHop[index] * cleanHop[index];
            cleanHistory[(outputHopCount * HopSize + index) % CleanHistorySampleCount] = cleanHop[index];
        }

        microphoneEnergy[outputHopCount % microphoneEnergy.Length] = microphoneTotal;
        cleanEnergy[outputHopCount % cleanEnergy.Length] = cleanTotal;
        outputHopCount += 1;
    }

    private void StopSpeakerCapture()
    {
        WasapiLoopbackCapture? capture = speakerCapture;
        speakerCapture = null;
        capture?.Dispose();
    }

    private void StopCapture()
    {
        deviceCheckTimer?.Dispose();
        deviceCheckTimer = null;
        WaveInEvent? capture = microphoneCapture;
        microphoneCapture = null;
        capture?.Dispose();
        StopSpeakerCapture();
    }

    public void Dispose()
    {
        userCount = 0;
        StopCapture();
    }
}
