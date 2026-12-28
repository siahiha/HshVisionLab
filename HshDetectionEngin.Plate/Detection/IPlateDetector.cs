using Emgu.CV;

namespace HshDetectionEngin.Plate;

internal interface IPlateDetector : IDisposable
{
    double LastInferenceMs { get; }
    bool HasCharacterClasses { get; }

    void UpdateThresholds(float confidence, float nmsIou, float? characterConfidence = null);
    List<PlateDetection> Detect(Mat bgrFrame);
}
