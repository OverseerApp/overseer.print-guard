using Emgu.CV;
using Emgu.CV.CvEnum;
using Overseer.Server.Integration;

namespace Overseer.PrintGuard;

public class PrintGuardCameraStreamer(IPluginLogger log) : IPrintGuardCameraStreamer, IDisposable
{
  private readonly IPluginLogger _log = log;
  private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);
  private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

  private VideoCapture? _capture;
  private Mat _latestFrame = new();
  private readonly Lock _frameLock = new();

  // Serializes publishing a capture against shutdown, so Stop() can never dispose a capture that is
  // still being started, and Start() can never overwrite one a reconnect callback is publishing.
  private readonly Lock _captureLock = new();
  private bool _disposed;
  private volatile bool _stopped;
  private string? _url;
  private DateTime _lastFrameReceivedAt;
  private Timer? _reconnectMonitor;

  // Bumped whenever capture is published or torn down outside a reconnect, so a callback that was
  // already sleeping can tell its session was replaced and stand down.
  private int _session;
  private int _reconnectSession;
  private readonly AutoResetEvent _reconnectDone = new(true);

  public void Start(string url)
  {
    _stopped = false;
    _url = url;
    _lastFrameReceivedAt = DateTime.UtcNow;

    StartCapture(url);
    _reconnectMonitor ??= new Timer(MonitorConnection, null, FrameTimeout, FrameTimeout);
  }

  private void StartCapture(string url)
  {
    var safeUrl = url;
    if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo))
    {
      var builder = new UriBuilder(uri) { UserName = "***", Password = "***" };
      safeUrl = builder.Uri.ToString();
    }

    _log.Info($"Starting camera streamer for URL: {safeUrl}");

    // The open and read timeouts are open-only OpenCV settings: applying them after the capture has
    // been constructed has no effect, so they have to be supplied as open parameters.
    var capture = new VideoCapture(
      url,
      VideoCapture.API.Any,
      [
        new Tuple<CapProp, int>(CapProp.OpenTimeoutMsec, (int)FrameTimeout.TotalMilliseconds),
        new Tuple<CapProp, int>(CapProp.ReadTimeoutMsec, (int)FrameTimeout.TotalMilliseconds),
      ]
    );
    capture.Set(CapProp.FourCC, VideoWriter.Fourcc('M', 'J', 'P', 'G'));
    capture.ImageGrabbed += OnImageGrabbed;

    try
    {
      lock (_captureLock)
      {
        if (_stopped)
        {
          capture.Dispose();
          return;
        }

        // Never displace a capture another path just published; that would leave two grabbers running.
        if (_capture is not null)
        {
          capture.Dispose();
          return;
        }

        _capture = capture;
        _session++;
      }

      capture.Start();
    }
    catch (Exception ex)
    {
      capture.ImageGrabbed -= OnImageGrabbed;
      capture.Dispose();
      _log.Error("Failed to start camera streamer.", ex);
    }
  }

  private void OnImageGrabbed(object? sender, EventArgs e)
  {
    lock (_captureLock)
    {
      if (_capture is null)
        return;

      lock (_frameLock)
      {
        _capture.Retrieve(_latestFrame);
      }
    }

    _lastFrameReceivedAt = DateTime.UtcNow;
  }

  private void MonitorConnection(object? state)
  {
    if (_disposed || _stopped || _url is null)
      return;

    // Take the reconnect gate only once, and always release it in the finally below.
    if (!_reconnectDone.WaitOne(0))
      return;

    try
    {
      if (_disposed || _stopped)
        return;

      if (DateTime.UtcNow - _lastFrameReceivedAt <= FrameTimeout)
        return;

      var url = _url;
      if (url is null)
        return;

      _log.Warn("No frames received within timeout. Attempting to reconnect...");

      StopCapture();

      // Record the generation after this callback's own teardown, because StopCapture() advances it.
      // Sampling it beforehand would make the check below always fail and leave the stream permanently
      // disconnected. Anything that happens during the sleep below still advances the generation.
      lock (_captureLock)
      {
        _reconnectSession = _session;
      }

      Thread.Sleep(ReconnectDelay);

      // If Stop()/Start() ran during the sleep, this callback's session is stale: publishing here
      // would either restart a stopped stream or replace the capture the new session just opened.
      lock (_captureLock)
      {
        if (_disposed || _stopped || _session != _reconnectSession)
          return;
      }

      _lastFrameReceivedAt = DateTime.UtcNow;
      StartCapture(url);
    }
    catch (Exception ex)
    {
      _log.Error("Failed to reconnect camera stream.", ex);
    }
    finally
    {
      _reconnectDone.Set();
    }
  }

  public void Stop()
  {
    _stopped = true;

    var monitor = Interlocked.Exchange(ref _reconnectMonitor, null);
    if (monitor is not null)
    {
      // Dispose and wait so a reconnect callback that is mid-sleep finishes before the streamer is
      // torn down; otherwise it wakes against the new _url and opens a second capture.
      using var done = new ManualResetEvent(false);
      monitor.Dispose(done);
      done.WaitOne(TimeSpan.FromSeconds(30));
      monitor.Dispose();
    }

    _url = null;
    StopCapture();
  }

  private void StopCapture()
  {
    VideoCapture? capture;
    lock (_captureLock)
    {
      capture = _capture;
      _capture = null;

      // Drop the cached frame with the capture. Keeping it would let GetProcessedFrame replay the
      // disconnected camera's last image, filling the analysis window with stale samples.
      lock (_frameLock)
      {
        _latestFrame.Dispose();
        _latestFrame = new Mat();
      }

      _session++;
    }

    if (capture is not null)
    {
      _log.Info("Stopping camera streamer.");
      capture.ImageGrabbed -= OnImageGrabbed;
      capture.Stop();
      capture.Dispose();
    }
  }

  public void Dispose()
  {
    Dispose(true);
    GC.SuppressFinalize(this);
  }

  protected virtual void Dispose(bool disposing)
  {
    if (_disposed)
      return;

    if (disposing)
    {
      Stop();
      lock (_frameLock)
      {
        _latestFrame.Dispose();
      }
    }

    _disposed = true;
  }

  public float[] GetProcessedFrame()
  {
    lock (_frameLock)
    {
      if (_latestFrame.IsEmpty)
        return [];

      using var frame = _latestFrame.Clone();
      return PreprocessImage(frame);
    }
  }

  public float[] PreprocessImage(Mat frame)
  {
    if (frame.IsEmpty)
    {
      _log.Warn("PreprocessImage received an empty frame. Returning an empty feature array.");
      return [];
    }

    // Define constants
    float[] mean = [0.485f, 0.456f, 0.406f];
    float[] std = [0.229f, 0.224f, 0.225f];
    int targetSize = 256; // Resize to 256 first
    int cropSize = 224; // Then center crop to 224

    // Convert to Grayscale
    using var grayFrame = new Mat();
    CvInvoke.CvtColor(frame, grayFrame, ColorConversion.Bgr2Gray);

    // Calculate scaling to ensure shorter side is targetSize
    double scale = Math.Max((double)targetSize / grayFrame.Width, (double)targetSize / grayFrame.Height);
    int newWidth = (int)Math.Round(grayFrame.Width * scale);
    int newHeight = (int)Math.Round(grayFrame.Height * scale);

    using var scaledFrame = new Mat();
    CvInvoke.Resize(grayFrame, scaledFrame, new System.Drawing.Size(newWidth, newHeight));

    // Center crop to targetSize x targetSize
    int targetX = (newWidth - targetSize) / 2;
    int targetY = (newHeight - targetSize) / 2;
    System.Drawing.Rectangle targetRoi = new(targetX, targetY, targetSize, targetSize);
    using var resizedFrame = new Mat(scaledFrame, targetRoi);

    // Center crop to cropSize x cropSize
    int cropX = (targetSize - cropSize) / 2;
    int cropY = (targetSize - cropSize) / 2;
    System.Drawing.Rectangle roi = new(cropX, cropY, cropSize, cropSize);
    using var croppedFrame = new Mat(resizedFrame, roi);

    // Ensure continuous memory block for direct array access
    using var clonedContinuous = croppedFrame.IsContinuous ? null : croppedFrame.Clone();
    var continuousCropped = clonedContinuous ?? croppedFrame;

    // 3. Prepare the flat array (CHW format: RRR... GGG... BBB...)
    // Even though grayscale, we replicate across 3 channels (as PrintGuard does)
    float[] normalizedData = new float[3 * cropSize * cropSize];

    byte[] grayPixels = new byte[cropSize * cropSize];
    System.Runtime.InteropServices.Marshal.Copy(continuousCropped.DataPointer, grayPixels, 0, grayPixels.Length);

    for (int i = 0; i < cropSize * cropSize; i++)
    {
      float grayValue = grayPixels[i] / 255.0f;
      // Red Channel
      normalizedData[0 * cropSize * cropSize + i] = (grayValue - mean[0]) / std[0];
      // Green Channel
      normalizedData[1 * cropSize * cropSize + i] = (grayValue - mean[1]) / std[1];
      // Blue Channel
      normalizedData[2 * cropSize * cropSize + i] = (grayValue - mean[2]) / std[2];
    }

    return normalizedData;
  }
}
