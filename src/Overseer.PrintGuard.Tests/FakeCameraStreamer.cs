namespace Overseer.PrintGuard.Tests;

/// <summary>
/// A fake camera streamer that loads preprocessed grayscale frames from embedded resources.
/// </summary>
public class FakeCameraStreamer(string resourceName) : IPrintGuardCameraStreamer
{
    public float[] GetProcessedFrame()
    {
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Frame resource '{resourceName}' was not found.");

        float[] mean = [0.485f, 0.456f, 0.406f];
        float[] std = [0.229f, 0.224f, 0.225f];
        const int pixelCount = 224 * 224;
        byte[] pixels = new byte[pixelCount];
        stream.ReadExactly(pixels);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException($"Frame resource '{resourceName}' has an unexpected length.");

        float[] normalizedData = new float[3 * pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            float grayValue = pixels[i] / 255.0f;
            for (int channel = 0; channel < 3; channel++)
            {
                normalizedData[channel * pixelCount + i] = (grayValue - mean[channel]) / std[channel];
            }
        }

        return normalizedData;
    }

    public void Start(string url)
    {
        return;
    }

    public void Stop()
    {
        return;
    }
}
