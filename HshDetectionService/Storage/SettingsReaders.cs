using HshDetectionEngin;

namespace HshDetectionService;

internal interface IServiceSettingsReader
{
    ServiceSettingsDocument Service { get; }
}

internal interface IRuntimeSettingsReader : IServiceSettingsReader
{
    AppSettings Detection { get; }
    (bool Enabled, float MinimumBoxConfidence) RejectedPlateRecording { get; }
}
