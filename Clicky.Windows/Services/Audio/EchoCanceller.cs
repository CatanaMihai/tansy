using NAudio.Dsp;

namespace Clicky.Windows.Services.Audio;

// Removes what the computer is playing from the microphone signal, so a lecture coming out of
// the speakers cannot wake Clicky and does not drown out the user. Windows' own canceller left the
// speech from the speakers fully intelligible on the tested microphone.
//
// For each frequency band it learns how the speakers sound at the microphone, subtracts that, and
// then turns down whatever echo is left.
public sealed class EchoCanceller
{
    public const int SampleRate = 16_000;
    public const int HopSize = 128;
    private const int FrameSize = 512;
    private const int FrameSizeExponent = 9;
    private const int BandCount = FrameSize / 2 + 1;

    // The speakers reach the microphone buffer roughly a quarter of a second after the loopback
    // copy. The filter covers 100 to 356 ms, which leaves room for other devices.
    private const int BulkDelaySamples = 1600;
    private const int FilterFrameCount = 32;
    private const double LearningRate = 0.4;
    private const double ResidualSuppression = 1.5;
    private const double MinimumGain = 0.03;

    private readonly double[] window = new double[FrameSize];
    private readonly double[] microphoneFrame = new double[FrameSize];
    private readonly double[] referenceFrame = new double[FrameSize];
    private readonly double[] outputOverlap = new double[FrameSize];
    private readonly double[] delayedReference = new double[BulkDelaySamples];
    private int delayPosition;
    private int newestFrame;

    private readonly double[,] filterReal = new double[FilterFrameCount, BandCount];
    private readonly double[,] filterImaginary = new double[FilterFrameCount, BandCount];
    private readonly double[,] referenceReal = new double[FilterFrameCount, BandCount];
    private readonly double[,] referenceImaginary = new double[FilterFrameCount, BandCount];
    private readonly double[] residualPower = new double[BandCount];
    private readonly double[] echoPower = new double[BandCount];
    private readonly double[] leakage = new double[BandCount];

    public EchoCanceller()
    {
        for (int index = 0; index < FrameSize; index += 1)
        {
            window[index] = Math.Sin(Math.PI * (index + 0.5) / FrameSize);
        }

        Array.Fill(residualPower, 1000);
        Array.Fill(echoPower, 1);
        Array.Fill(leakage, 0.5);
    }

    // Samples are on the 16-bit scale. The output is delayed by one frame (32 ms).
    public void Process(ReadOnlySpan<short> microphone, ReadOnlySpan<short> reference, Span<short> output)
    {
        Array.Copy(microphoneFrame, HopSize, microphoneFrame, 0, FrameSize - HopSize);
        Array.Copy(referenceFrame, HopSize, referenceFrame, 0, FrameSize - HopSize);
        for (int index = 0; index < HopSize; index += 1)
        {
            microphoneFrame[FrameSize - HopSize + index] = microphone[index];
            referenceFrame[FrameSize - HopSize + index] = delayedReference[delayPosition];
            delayedReference[delayPosition] = reference[index];
            delayPosition = (delayPosition + 1) % BulkDelaySamples;
        }

        Complex[] microphoneSpectrum = Transform(microphoneFrame);
        Complex[] referenceSpectrum = Transform(referenceFrame);
        Complex[] cleanSpectrum = new Complex[FrameSize];
        newestFrame = (newestFrame + FilterFrameCount - 1) % FilterFrameCount;

        for (int band = 0; band < BandCount; band += 1)
        {
            referenceReal[newestFrame, band] = referenceSpectrum[band].X;
            referenceImaginary[newestFrame, band] = referenceSpectrum[band].Y;
            (double real, double imaginary) = CancelBand(band, microphoneSpectrum[band].X, microphoneSpectrum[band].Y);
            cleanSpectrum[band] = new Complex { X = (float)real, Y = (float)imaginary };
            if (band is > 0 and < BandCount - 1)
            {
                cleanSpectrum[FrameSize - band] = new Complex { X = (float)real, Y = (float)-imaginary };
            }
        }

        FastFourierTransform.FFT(false, FrameSizeExponent, cleanSpectrum);
        for (int index = 0; index < FrameSize; index += 1)
        {
            // Four overlapping squared-sine windows add up to two.
            outputOverlap[index] += cleanSpectrum[index].X * window[index] / 2;
        }

        for (int index = 0; index < HopSize; index += 1)
        {
            output[index] = (short)Math.Clamp(outputOverlap[index], short.MinValue, short.MaxValue);
        }

        Array.Copy(outputOverlap, HopSize, outputOverlap, 0, FrameSize - HopSize);
        Array.Clear(outputOverlap, FrameSize - HopSize, HopSize);
    }

    private (double Real, double Imaginary) CancelBand(int band, double microphoneReal, double microphoneImaginary)
    {
        // Matches the unscaled transform the constants below were tuned with.
        microphoneReal *= FrameSize;
        microphoneImaginary *= FrameSize;
        double echoReal = 0;
        double echoImaginary = 0;
        double referencePower = 0;
        for (int age = 0; age < FilterFrameCount; age += 1)
        {
            int frame = (newestFrame + age) % FilterFrameCount;
            double real = referenceReal[frame, band] * FrameSize;
            double imaginary = referenceImaginary[frame, band] * FrameSize;
            echoReal += filterReal[age, band] * real - filterImaginary[age, band] * imaginary;
            echoImaginary += filterReal[age, band] * imaginary + filterImaginary[age, band] * real;
            referencePower += real * real + imaginary * imaginary;
        }

        double cleanReal = microphoneReal - echoReal;
        double cleanImaginary = microphoneImaginary - echoImaginary;
        double cleanPower = cleanReal * cleanReal + cleanImaginary * cleanImaginary;
        double currentEchoPower = echoReal * echoReal + echoImaginary * echoImaginary;

        // Learn slowly while something other than the speakers is loud, which is usually the user.
        double step = LearningRate * Math.Min(1, (currentEchoPower + 0.002 * referencePower) / (cleanPower + 1e-9) + 0.1)
            / (referencePower + 1e4);
        for (int age = 0; age < FilterFrameCount; age += 1)
        {
            int frame = (newestFrame + age) % FilterFrameCount;
            double real = referenceReal[frame, band] * FrameSize;
            double imaginary = referenceImaginary[frame, band] * FrameSize;
            filterReal[age, band] += step * (real * cleanReal + imaginary * cleanImaginary);
            filterImaginary[age, band] += step * (real * cleanImaginary - imaginary * cleanReal);
        }

        residualPower[band] = 0.8 * residualPower[band] + 0.2 * cleanPower;
        echoPower[band] = 0.8 * echoPower[band] + 0.2 * currentEchoPower;
        double ratio = residualPower[band] / (echoPower[band] + 100);
        leakage[band] = ratio < leakage[band]
            ? 0.9 * leakage[band] + 0.1 * ratio
            : Math.Min(leakage[band] * 1.004, 1.5);
        double gain = Math.Clamp(
            1 - ResidualSuppression * Math.Sqrt(leakage[band] * echoPower[band] / (residualPower[band] + 1e-9)),
            MinimumGain,
            1);
        return (cleanReal * gain / FrameSize, cleanImaginary * gain / FrameSize);
    }

    private Complex[] Transform(double[] frame)
    {
        Complex[] spectrum = new Complex[FrameSize];
        for (int index = 0; index < FrameSize; index += 1)
        {
            spectrum[index].X = (float)(frame[index] * window[index]);
        }

        FastFourierTransform.FFT(true, FrameSizeExponent, spectrum);
        return spectrum;
    }
}
