using System.Reflection;
using Overseer.Server.Integration;
using Overseer.Server.Integration.Automation;
using Overseer.Server.Integration.Machines;

namespace Overseer.PrintGuard;

/// <summary>
/// Entry point for the PrintGuard failure detection plugin. Overseer creates one instance per
/// plugin load and asks it for an analyzer; there is no dependency injection container to register
/// into. The ONNX model is shared across analyzers and loaded lazily on first use.
/// </summary>
public sealed class PrintGuardPlugin : IOverseerPlugin
{
  IPluginContext _context = null!;
  PrintGuardModel? _model;

  public PluginDescriptor Initialize(IPluginContext context)
  {
    _context = context;
    return new PluginDescriptor(
      "overseer.print-guard",
      "PrintGuard",
      PluginVersion(),
      PluginCapabilities.FailureDetectionAnalyzer
    );
  }

  // Releases may be prereleases ("2.1.0-beta.1"), which AssemblyVersion cannot represent, so the
  // informational version is reported instead. Its "+commit" build metadata suffix is stripped.
  static string PluginVersion() =>
    typeof(PrintGuardPlugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>() is { } info
      ? info.InformationalVersion.Split('+')[0]
      : "0.0.0";

  public ValueTask StartAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

  public ValueTask StopAsync(CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

  public IReadOnlyList<MachineTypeDescriptor> GetMachineTypes() => [];

  public IMachineProvider? CreateProvider(string machineType) => null;

  public IMachineConfigurationProvider? CreateConfigurationProvider(string machineType) => null;

  public IFailureDetectionAnalyzer? CreateFailureDetectionAnalyzer()
  {
    // The ONNX inference session is expensive to create and stateless between analyses, so one
    // model instance is shared by every analyzer this plugin hands out.
    _model ??= new PrintGuardModel(() => _context.CreateHttpClient("print-guard"), _context.Logs);
    return new PrintGuardFailureDetectionAnalyzer(_model, new PrintGuardCameraStreamer(_context.Logs), _context.Logs);
  }

  public async ValueTask DisposeAsync()
  {
    if (_model is not null)
    {
      _model.Dispose();
      _model = null;
    }

    await ValueTask.CompletedTask;
  }
}
