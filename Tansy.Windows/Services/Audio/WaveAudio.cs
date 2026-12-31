using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Tansy.Windows.Services.Audio;

public static class WaveAudio
{
    public const int SampleRate = 16_000;

    // Whisper is unreliable when a word starts or ends right at the edge of the recording, or
    // stands in complete silence, so faint noise like that of a quiet room can be added around it.
    public static byte[] ToWaveFile(ReadOnlySpan<short> samples, double secondsOfRoomNoiseAround = 0)
    {
        byte[] roomNoise = CreateRoomNoise((int)(SampleRate * secondsOfRoomNoiseAround));
        using MemoryStream waveFile = new();
        using (WaveFileWriter writer = new(waveFile, new WaveFormat(SampleRate, 16, 1)))
        {
            writer.Write(roomNoise, 0, roomNoise.Length);
            writer.Write(MemoryMarshal.AsBytes(samples));
            writer.Write(roomNoise, 0, roomNoise.Length);
        }

        return waveFile.ToArray();
    }

    public static double GetLoudness(ReadOnlySpan<short> samples)
    {
        double total = 0;
        foreach (short sample in samples)
        {
            total += (double)sample * sample;
        }

        return samples.Length == 0 ? 0 : Math.Sqrt(total / samples.Length);
    }

    private static byte[] CreateRoomNoise(int sampleCount)
    {
        const int Loudness = 30;
        byte[] noise = new byte[sampleCount * sizeof(short)];
        for (int index = 0; index < sampleCount; index += 1)
        {
            BitConverter.TryWriteBytes(noise.AsSpan(index * sizeof(short)), (short)Random.Shared.Next(-Loudness, Loudness + 1));
        }

        return noise;
    }
}
