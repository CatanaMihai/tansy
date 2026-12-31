using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Services.Audio;
using Tansy.Windows.Services.Speech;

namespace Tansy.Windows.Services.Transcription;

public sealed class LocalWhisperTranscriptionProvider : ITranscriptionProvider, IDisposable
{
    private const int BlockSize = WaveAudio.SampleRate / 20;
    // Loudness is on the 16-bit sample scale. Quiet rooms are below 40 and speech is above 200.
    private const double MinimumSpeechLoudness = 110;
    private const double SpeechToBackgroundRatio = 2.5;
    // The tail of the wake word is not yet the request.
    private const int WakeWordTail = WaveAudio.SampleRate / 8;
    private static readonly TimeSpan BackgroundPeriod = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PauseBeforeEarlyTranscription = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan PauseAfterFinishedSentence = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan PauseAfterUnfinishedSentence = TimeSpan.FromMilliseconds(1500);
    private static readonly Regex UnfinishedSentencePattern = new(
        @"(\.\.\.|…|[,-]|\b(and|or|but|so|because|if|when|that|which|the|a|an|to|of|for|with|in|on|at|from|by|about|is|are|was|my|your|um|uh|er|like))\W*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IMicrophone microphone;
    private readonly WhisperTranscriber transcriber;
    private readonly object recordingLock = new();
    private readonly List<short> recording = [];
    private bool isRecording;
    private long speechCanStartAt;
    private long nextBlockPosition;
    private double speechThreshold;
    private string? wakeWord;
    private double? callerLoudness;
    private int loudBlocksInARow;
    private int speechBlockCount;
    private int quietBlockCount;
    private EarlyTranscription? earlyTranscription;

    public event EventHandler<string>? PartialTranscriptUpdated;

    public LocalWhisperTranscriptionProvider(LocalRuntimeOptions options, IMicrophone initializedMicrophone)
    {
        microphone = initializedMicrophone;
        transcriber = new WhisperTranscriber(options.WhisperExecutablePath, options.WhisperModelPath, options.WhisperLanguage);
        transcriber.Prepare();
    }

    public bool? IsRequestComplete
    {
        get
        {
            lock (recordingLock)
            {
                TimeSpan pause = TimeSpan.FromSeconds(quietBlockCount * (double)BlockSize / WaveAudio.SampleRate);
                if (speechBlockCount == 0 || pause < PauseAfterFinishedSentence)
                {
                    return false;
                }

                string? transcript = earlyTranscription?.Task is { IsCompletedSuccessfully: true } finished ? finished.Result : null;
                if (transcript?.Length == 0)
                {
                    // Only the wake word or a noise so far, so the request is still to come.
                    speechBlockCount = 0;
                    DiscardEarlyTranscription();
                    return false;
                }

                // Someone who stops at "and" or "the" is still thinking.
                return pause >= PauseAfterUnfinishedSentence
                    || (transcript is not null && !UnfinishedSentencePattern.IsMatch(transcript));
            }
        }
    }

    public Task StartStreamingSessionAsync(CancellationToken cancellationToken) => StartAsync(null);

    public Task StartStreamingSessionAsync(WakeCall wakeCall, CancellationToken cancellationToken) => StartAsync(wakeCall);

    private Task StartAsync(WakeCall? wakeCall)
    {
        if (!transcriber.IsAvailable)
        {
            throw new InvalidOperationException("Speech recognition is not set up. Check the Whisper program and model in Tansy's settings.");
        }

        StopRecording();
        microphone.Open();
        lock (recordingLock)
        {
            long now = microphone.Position;
            long start = wakeCall?.Start ?? now;
            recording.Clear();
            wakeWord = wakeCall?.WakeWord;
            speechCanStartAt = wakeCall is null ? now : wakeCall.End + WakeWordTail;
            nextBlockPosition = start;
            loudBlocksInARow = 0;
            speechBlockCount = 0;
            quietBlockCount = 0;
            ChooseSpeechThreshold(wakeCall, start);
            isRecording = true;
            AddAudio(microphone.GetAudio(start, now));
            microphone.AudioAvailable += HandleAudio;
        }

        TansyWindowsLogger.Log($"LocalWhisperTranscriptionProvider: recording, speech is louder than {speechThreshold:0}.");
        PartialTranscriptUpdated?.Invoke(this, "Listening...");
        return Task.CompletedTask;
    }

    // With a television on, silence never comes. The caller is usually louder than it, so what
    // counts as speech lies between the usual sound of the room and the way they said the wake word.
    private void ChooseSpeechThreshold(WakeCall? wakeCall, long start)
    {
        short[] background = microphone.GetAudio(start - (long)(BackgroundPeriod.TotalSeconds * WaveAudio.SampleRate), start);
        double backgroundLoudness = Percentile(background, 0.4);
        if (wakeCall is not null)
        {
            callerLoudness = Percentile(microphone.GetAudio(wakeCall.Start, wakeCall.End), 0.85);
        }

        double threshold = backgroundLoudness * SpeechToBackgroundRatio;
        if (callerLoudness is { } loudness && loudness > backgroundLoudness)
        {
            threshold = Math.Min(threshold, Math.Sqrt(loudness * backgroundLoudness));
        }

        speechThreshold = Math.Max(MinimumSpeechLoudness, threshold);
    }

    private static double Percentile(short[] audio, double share)
    {
        List<double> loudness = [];
        for (int start = 0; start + BlockSize <= audio.Length; start += BlockSize)
        {
            loudness.Add(WaveAudio.GetLoudness(audio.AsSpan(start, BlockSize)));
        }

        loudness.Sort();
        return loudness.Count == 0 ? 0 : loudness[(int)((loudness.Count - 1) * share)];
    }

    private void HandleAudio(short[] audio)
    {
        string? progress;
        lock (recordingLock)
        {
            if (!isRecording)
            {
                return;
            }

            int previousSpeechBlockCount = speechBlockCount;
            AddAudio(audio);
            progress = speechBlockCount > previousSpeechBlockCount ? $"Hearing you... ({speechBlockCount / 20.0:0.0}s)" : null;
        }

        if (progress is not null)
        {
            PartialTranscriptUpdated?.Invoke(this, progress);
        }
    }

    private void AddAudio(short[] audio)
    {
        int blockStart = recording.Count - recording.Count % BlockSize;
        recording.AddRange(audio);
        for (; blockStart + BlockSize <= recording.Count; blockStart += BlockSize)
        {
            double loudness = WaveAudio.GetLoudness(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(recording).Slice(blockStart, BlockSize));
            if (nextBlockPosition >= speechCanStartAt)
            {
                TrackSpeech(loudness >= speechThreshold);
            }

            nextBlockPosition += BlockSize;
        }
    }

    private void TrackSpeech(bool isLoud)
    {
        if (!isLoud)
        {
            loudBlocksInARow = 0;
            quietBlockCount += 1;
            // Recognition takes a while, so it starts at the first pause. If the user carries on
            // talking, that attempt is thrown away.
            if (speechBlockCount > 0 && quietBlockCount == (int)(PauseBeforeEarlyTranscription.TotalSeconds * WaveAudio.SampleRate / BlockSize))
            {
                StartEarlyTranscription();
            }

            return;
        }

        // Three in a row, so a click or a key press does not count as speech.
        loudBlocksInARow += 1;
        if (loudBlocksInARow >= 3)
        {
            speechBlockCount += 1;
            quietBlockCount = 0;
            DiscardEarlyTranscription();
        }
    }

    private void StartEarlyTranscription()
    {
        DiscardEarlyTranscription();
        CancellationTokenSource cancellation = new();
        byte[] waveFile = WaveAudio.ToWaveFile(recording.ToArray(), secondsOfRoomNoiseAround: 0.2);
        earlyTranscription = new EarlyTranscription(
            Task.Run(() => TranscribeAsync(waveFile, cancellation.Token)),
            cancellation);
    }

    private async Task<string> TranscribeAsync(byte[] waveFile, CancellationToken cancellationToken)
    {
        string? calledWith = wakeWord;
        if (calledWith is null)
        {
            return await transcriber.TranscribeAsync(waveFile, "", cancellationToken);
        }

        // An example of a request makes Whisper expect one: "Jarvis, pause the music" used to come
        // out as "Jarvis paused the music". In tests over other sound, twice as many were right.
        string example = $"{CultureInfo.InvariantCulture.TextInfo.ToTitleCase(calledWith)}, pause the video, please.";
        return WakeWordVerifier.RemoveWakeWord(await transcriber.TranscribeAsync(waveFile, example, cancellationToken), calledWith);
    }

    private void DiscardEarlyTranscription()
    {
        if (earlyTranscription is null)
        {
            return;
        }

        earlyTranscription.Cancellation.Cancel();
        // Observe the cancellation so it is not reported as an unhandled error.
        _ = earlyTranscription.Task.ContinueWith(task => _ = task.Exception, TaskScheduler.Default);
        earlyTranscription = null;
    }

    public async Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        StopRecording();
        EarlyTranscription? early;
        short[] samples;
        lock (recordingLock)
        {
            early = earlyTranscription;
            earlyTranscription = null;
            samples = recording.ToArray();
        }

        string? text = null;
        if (early is not null)
        {
            try
            {
                text = await early.Task.WaitAsync(cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                TansyWindowsLogger.LogException("LocalWhisperTranscriptionProvider: early transcription", exception);
            }
        }

        text ??= await TranscribeAsync(WaveAudio.ToWaveFile(samples, secondsOfRoomNoiseAround: 0.2), cancellationToken);
        TansyWindowsLogger.Log($"LocalWhisperTranscriptionProvider: '{text}' after {stopwatch.ElapsedMilliseconds} ms.");
        return new FinalTranscriptResult
        {
            Text = text,
            RawText = text,
            // Whisper gives no useful confidence. Short answers such as "yes" or "B" are as valid as
            // long ones, so only silence counts as uncertain.
            Confidence = string.IsNullOrWhiteSpace(text) ? 0.1 : 0.8,
            Alternatives = []
        };
    }

    public Task CancelStreamingSessionAsync(CancellationToken cancellationToken)
    {
        StopRecording();
        lock (recordingLock)
        {
            DiscardEarlyTranscription();
            recording.Clear();
        }

        return Task.CompletedTask;
    }

    private void StopRecording()
    {
        lock (recordingLock)
        {
            if (!isRecording)
            {
                return;
            }

            isRecording = false;
            microphone.AudioAvailable -= HandleAudio;
        }

        microphone.Close();
    }

    public void Dispose()
    {
        StopRecording();
        transcriber.Dispose();
    }

    private sealed record EarlyTranscription(Task<string> Task, CancellationTokenSource Cancellation);
}
