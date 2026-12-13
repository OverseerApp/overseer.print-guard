using Overseer.Server.Integration;
using Overseer.Server.Integration.Automation;

namespace Overseer.PrintGuard.Tests;

public class PrintGuardFailureDetectionAnalyzerTests
{
  private readonly Func<HttpClient> _httpClientFactory = () => new HttpClient();
  private readonly IPluginLogger _log = Mock.Of<IPluginLogger>();

  [Fact]
  public async Task ShouldDetectFailure()
  {
    await using var analyzer = new PrintGuardFailureDetectionAnalyzer(
      new PrintGuardModel(_httpClientFactory, _log),
      new FakeCameraStreamer("Overseer.PrintGuard.Tests.Resources.fail.gray"),
      _log
    );

    FailureDetectionAnalysisResult? result = null;
    for (var i = 0; i < 30; i++)
    {
      result = await analyzer.AnalyzeAsync();
      if (result?.IsFailureDetected == true)
      {
        break;
      }
    }

    Assert.NotNull(result);
    Assert.True(result.IsFailureDetected);
  }

  [Fact]
  public async Task ShouldNotDetectFailure()
  {
    await using var analyzer = new PrintGuardFailureDetectionAnalyzer(
      new PrintGuardModel(_httpClientFactory, _log),
      new FakeCameraStreamer("Overseer.PrintGuard.Tests.Resources.pass.gray"),
      _log
    );

    FailureDetectionAnalysisResult? result = null;
    for (var i = 0; i < 30; i++)
    {
      result = await analyzer.AnalyzeAsync();
      if (result?.IsFailureDetected == true)
      {
        break;
      }
    }

    Assert.NotNull(result);
    Assert.False(result.IsFailureDetected);
  }

  [Theory]
  [InlineData("fail", 80)]
  [InlineData("pass", 121)]
  public void ShouldLoadNormalizedFrame(string fixture, byte firstPixel)
  {
    var frame = new FakeCameraStreamer($"Overseer.PrintGuard.Tests.Resources.{fixture}.gray").GetProcessedFrame();

    Assert.Equal(3 * 224 * 224, frame.Length);
    Assert.Equal((firstPixel / 255.0f - 0.485f) / 0.229f, frame[0]);
    Assert.Equal((firstPixel / 255.0f - 0.456f) / 0.224f, frame[224 * 224]);
    Assert.Equal((firstPixel / 255.0f - 0.406f) / 0.225f, frame[2 * 224 * 224]);
  }

  [Fact]
  public void ShouldRejectMissingFrame()
  {
    var streamer = new FakeCameraStreamer("missing.gray");
    Assert.Throws<FileNotFoundException>(() => streamer.GetProcessedFrame());
  }

  [Fact(Skip = "Integration test: requires a physical camera at a hardcoded LAN address")]
  public async Task ShouldConnectToStream()
  {
    await using var analyzer = new PrintGuardFailureDetectionAnalyzer(new PrintGuardModel(_httpClientFactory, _log), new PrintGuardCameraStreamer(_log), _log);

    await analyzer.StartAsync("http://192.168.2.218:3031/video");

    FailureDetectionAnalysisResult? result = null;
    for (var i = 0; i < 30; i++)
    {
      result = await analyzer.AnalyzeAsync();
      if (result?.IsFailureDetected == true)
      {
        break;
      }
    }

    await analyzer.StopAsync();
    Assert.NotNull(result);
    Assert.True(result.IsFailureDetected);
  }
}
