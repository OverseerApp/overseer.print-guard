using Overseer.Server.Integration.Automation;

namespace Overseer.PrintGuard.Tests;

public class PrintGuardFailureDetectionAnalyzerTests
{
  private readonly Func<HttpClient> _httpClientFactory = () => new HttpClient();

  [Fact]
  public async Task ShouldDetectFailure()
  {
    await using var analyzer = new PrintGuardFailureDetectionAnalyzer(
      new PrintGuardModel(_httpClientFactory),
      new FakeCameraStreamer("Overseer.PrintGuard.Tests.Resources.fail.jpg")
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
      new PrintGuardModel(_httpClientFactory),
      new FakeCameraStreamer("Overseer.PrintGuard.Tests.Resources.pass.jpg")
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

  [Fact(Skip = "Integration test: requires a physical camera at a hardcoded LAN address")]
  public async Task ShouldConnectToStream()
  {
    await using var analyzer = new PrintGuardFailureDetectionAnalyzer(new PrintGuardModel(_httpClientFactory), new PrintGuardCameraStreamer());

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
