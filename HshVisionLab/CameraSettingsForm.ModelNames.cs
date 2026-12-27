namespace HshVisionLab;

public sealed partial class CameraSettingsForm
{
    private static void ConfigureFaceModelNames(ComboBox combo, bool recognitionOnly = false)
        => ModelComboBoxNames.Configure(combo, recognitionOnly ? "FaceRecognition" : "FaceDetection");

    private static void ConfigurePlateModelNames(ComboBox combo, bool recognitionOnly = false)
        => ModelComboBoxNames.Configure(combo, recognitionOnly ? "PlateRecognition" : "Plate");
}
