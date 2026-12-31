using System.IO;
using System.Runtime.InteropServices;
using Windows.AI.MachineLearning;
using WinRT;

namespace Tansy.Windows.Services.Speech;

// Runs an openWakeWord model (github.com/dscripka/openWakeWord) with the machine learning built
// into Windows. Three small networks follow each other: sound to spectrogram, spectrogram to
// speech features, and features to how likely it is that the wake word was just said.
public sealed class OpenWakeWordModel : IDisposable
{
    public const int SampleRate = 16_000;
    public const int ChunkSize = 1280;
    // The spectrogram needs a little of the sound before each chunk.
    private const int OverlapSize = 480;
    private const int MelBandCount = 32;
    private const int FeatureFrameCount = 76;
    private const int FramesPerChunk = 8;
    private const int FeatureSize = 96;
    private const int FeatureHistoryCount = 16;

    private readonly Network spectrogram;
    private readonly Network features;
    private readonly Network classifier;
    private readonly float[] recentSamples = new float[OverlapSize + ChunkSize];
    private readonly float[] recentFrames = new float[FeatureFrameCount * MelBandCount];
    private readonly float[] recentFeatures = new float[FeatureHistoryCount * FeatureSize];
    private int chunksUntilReady = FeatureHistoryCount + FeatureFrameCount / FramesPerChunk;

    public OpenWakeWordModel(string folderPath, string wakeWord)
    {
        spectrogram = new Network(Path.Combine(folderPath, "melspectrogram.onnx"));
        features = new Network(Path.Combine(folderPath, "embedding_model.onnx"));
        classifier = new Network(GetClassifierPath(folderPath, wakeWord));
    }

    public static bool IsInstalled(string folderPath, string wakeWord) =>
        File.Exists(Path.Combine(folderPath, "melspectrogram.onnx"))
        && File.Exists(Path.Combine(folderPath, "embedding_model.onnx"))
        && File.Exists(GetClassifierPath(folderPath, wakeWord));

    private static string GetClassifierPath(string folderPath, string wakeWord) =>
        Path.Combine(folderPath, $"hey_{wakeWord}_v0.1.onnx");

    // Takes the next 80 ms of sound and returns the likelihood from 0 to 1.
    public float Process(ReadOnlySpan<short> chunk)
    {
        Array.Copy(recentSamples, ChunkSize, recentSamples, 0, OverlapSize);
        for (int index = 0; index < ChunkSize; index += 1)
        {
            recentSamples[OverlapSize + index] = chunk[index];
        }

        float[] newFrames = spectrogram.Run([1, recentSamples.Length], recentSamples);
        for (int index = 0; index < newFrames.Length; index += 1)
        {
            newFrames[index] = newFrames[index] / 10 + 2;
        }

        Append(recentFrames, newFrames);
        Append(recentFeatures, features.Run([1, FeatureFrameCount, MelBandCount, 1], recentFrames));
        if (chunksUntilReady > 0)
        {
            chunksUntilReady -= 1;
            return 0;
        }

        return classifier.Run([1, FeatureHistoryCount, FeatureSize], recentFeatures)[0];
    }

    private static void Append(float[] history, float[] newValues)
    {
        Array.Copy(history, newValues.Length, history, 0, history.Length - newValues.Length);
        newValues.CopyTo(history, history.Length - newValues.Length);
    }

    public void Dispose()
    {
        spectrogram.Dispose();
        features.Dispose();
        classifier.Dispose();
    }

    [ComImport]
    [Guid("c71e953f-37b4-4564-8658-d8396866db0d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILearningModelSessionOptionsNative
    {
        void SetIntraOpNumThreadsOverride(uint threadCount);
    }

    private sealed class Network : IDisposable
    {
        private readonly LearningModel model;
        private readonly LearningModelSession session;
        private readonly string inputName;
        private readonly string outputName;

        public Network(string modelPath)
        {
            model = LearningModel.LoadFromFilePath(modelPath);
            // With its usual threads, this small model kept every processor core busy between runs
            // and made Whisper four times slower.
            LearningModelSessionOptions options = new();
            options.As<ILearningModelSessionOptionsNative>().SetIntraOpNumThreadsOverride(1);
            session = new LearningModelSession(model, new LearningModelDevice(LearningModelDeviceKind.Cpu), options);
            inputName = model.InputFeatures[0].Name;
            outputName = model.OutputFeatures[0].Name;
        }

        public float[] Run(long[] shape, float[] values)
        {
            LearningModelBinding binding = new(session);
            TensorFloat input = TensorFloat.CreateFromArray(shape, values);
            binding.Bind(inputName, input);
            LearningModelEvaluationResult result = session.Evaluate(binding, "");
            TensorFloat output = (TensorFloat)result.Outputs[outputName];
            return [.. output.GetAsVectorView()];
        }

        public void Dispose()
        {
            session.Dispose();
            model.Dispose();
        }
    }
}
