using System.Net.Http.Json;
using System.Net.Http;
using System.IO;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using NAudio.Wave;

namespace Clicky.Windows.Services.Audio;

public sealed class ElevenLabsSpeechPlaybackClient : ISpeechPlaybackClient
{
    private readonly HttpClient httpClient;
    private readonly WorkerProxyOptions workerProxyOptions;

    private WaveOutEvent? currentWaveOutEvent;
    private Mp3FileReader? currentMp3FileReader;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;

    public ElevenLabsSpeechPlaybackClient(WorkerProxyOptions initializedWorkerProxyOptions)
    {
        workerProxyOptions = initializedWorkerProxyOptions;
        httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
    }

    public async Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        using HttpRequestMessage requestMessage = new(HttpMethod.Post, workerProxyOptions.TtsUrl);
        requestMessage.Content = JsonContent.Create(new
        {
            text,
            model_id = "eleven_flash_v2_5",
            voice_settings = new
            {
                stability = 0.5,
                similarity_boost = 0.75
            }
        });

        using HttpResponseMessage responseMessage = await httpClient.SendAsync(requestMessage, cancellationToken);
        responseMessage.EnsureSuccessStatusCode();

        byte[] audioData = await responseMessage.Content.ReadAsByteArrayAsync(cancellationToken);

        await StopAsync(cancellationToken);

        MemoryStream audioMemoryStream = new(audioData);
        currentMp3FileReader = new Mp3FileReader(audioMemoryStream);
        currentWaveOutEvent = new WaveOutEvent();

        TaskCompletionSource playbackCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        currentWaveOutEvent.PlaybackStopped += (_, _) =>
        {
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            playbackCompletionSource.TrySetResult();
        };

        currentWaveOutEvent.Init(currentMp3FileReader);
        PlaybackStarted?.Invoke(this, EventArgs.Empty);
        currentWaveOutEvent.Play();

        await playbackCompletionSource.Task.WaitAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        currentWaveOutEvent?.Stop();
        currentWaveOutEvent?.Dispose();
        currentWaveOutEvent = null;

        currentMp3FileReader?.Dispose();
        currentMp3FileReader = null;

        return Task.CompletedTask;
    }
}
