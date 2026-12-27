namespace HshDetectionEngin;

/// <summary>Settings owned by the plate processing module.</summary>
public sealed class PlateProcessingOptions
{
    public string ModelFile { get; set; } = "best.onnx";
    public int InputSize { get; set; } = 416;
    public string Preprocessing { get; set; } = "Standard";
    public float Confidence { get; set; } = 0.35f;
    public float NmsIoU { get; set; } = 0.45f;
    /// <summary>Enables OCR for box-only models, or as fallback when a combined model cannot read reliable plate text.</summary>
    public bool CharacterRecognitionEnabled { get; set; } = false;
    public bool SupplementaryOcr { get; set; } = true;
    public string CharacterModelFile { get; set; } = "ocr_crnn.onnx";
    /// <summary>Minimum glyph score for a combined detector and minimum confidence for an OCR result.</summary>
    public float CharacterConfidence { get; set; } = 0.35f;
    /// <summary>Maximum OCR rate per tracked plate. Zero means every detection pass.</summary>
    public int CharacterMaxFps { get; set; } = 4;
    public int TrackMaxMisses { get; set; } = 6;
    public int EventCooldownSeconds { get; set; } = 60;
}

/// <summary>Settings owned by the face processing module.</summary>
public sealed class FaceProcessingOptions
{
    public string ModelFile { get; set; } = "face_yunet_2023mar.onnx";
    public int InputSize { get; set; } = 640;
    public string Preprocessing { get; set; } = "None";
    public float Confidence { get; set; } = 0.80f;
    public float RecordConfidence { get; set; } = 0.80f;
    public bool RecognitionEnabled { get; set; } = true;
    public string RecognitionModelFile { get; set; } = "face_recognition_sface_2021dec.onnx";
    public float RecognitionThreshold { get; set; } = 0.40f;
    public float MatchIou { get; set; } = 0.25f;
    public int TrackMaxMisses { get; set; } = 10;
    public float NmsThreshold { get; set; } = 0.30f;
    public int TopK { get; set; } = 5000;
    public float UnknownMatchThreshold { get; set; } = 0.35f;
    public int EventCooldownSeconds { get; set; } = 60;
}

/// <summary>Settings owned by the palm detection and recognition module.</summary>
public sealed class PalmProcessingOptions
{
    public string DetectorModelFile { get; set; } = "palm_blazepalm_full.onnx";
    public int DetectorInputSize { get; set; } = 192;
    public float DetectionConfidence { get; set; } = 0.55f;
    public float NmsIoU { get; set; } = 0.30f;
    public int MaxHands { get; set; } = 2;
    public string RecognitionModelFile { get; set; } = "palm_ccnet.onnx";
    public int RecognitionInputSize { get; set; } = 128;
    public bool RecognitionEnabled { get; set; } = true;
    public float RecognitionThreshold { get; set; } = 0.55f;
    public float UnknownMatchThreshold { get; set; } = 0.35f;
    public float RecordConfidence { get; set; } = 0.55f;
    public float MatchIou { get; set; } = 0.25f;
    public int TrackMaxMisses { get; set; } = 10;
    public int EventCooldownSeconds { get; set; } = 60;
}
