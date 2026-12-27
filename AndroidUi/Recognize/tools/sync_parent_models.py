"""Import protected models and inspect them in memory; never export plaintext graphs or keys."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import shutil
from model_access import read_parent_model_key

MODELS = [
    ("vehicle-detector-lite", "HshDetectionEngin/Models/VehicleDetection/yolox_nano.hshmodel", "yolox_raw", "BGR", "top_left_letterbox", 1.0),
    ("vehicle-color-lite", "HshDetectionEngin/Models/VehicleColor/vehicle-attributes-recognition-barrier-0039.hshmodel", "color_probabilities", "BGR", "stretch", 1.0),
    ("plate-detector-lite", "HshDetectionEngin.Plate/Models/SH_plate_106_108.hshmodel", "yolo_boxes", "RGB", "center_letterbox", 1.0 / 255.0),
    ("plate-ocr-fa-lite", "HshDetectionEngin.Plate/Models/SH_ocr_fa_107_105.hshmodel", "satpa_yolo", "RGB", "stretch", 1.0 / 255.0),
]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-root", type=Path, default=Path(__file__).resolve().parents[3])
    parser.add_argument("--verify", action="store_true", help="Run a CPU-only smoke inference on the computer, not the phone")
    args = parser.parse_args()
    project = Path(__file__).resolve().parents[1]
    destination = project / "app/src/main/assets/models"
    destination.mkdir(parents=True, exist_ok=True)
    from cryptography.hazmat.primitives import padding
    from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
    import onnxruntime as ort
    import numpy as np

    key = read_parent_model_key(args.source_root)
    entries = []
    results = []
    for model_id, relative_path, decoder, order, resize, scale in MODELS:
        source = args.source_root / relative_path
        package = source.read_bytes()
        if package[:8] != b"HSHM0001" or len(package) < 40 or (len(package) - 24) % 16:
            raise RuntimeError(f"Invalid protected package for {model_id}.")
        decryptor = Cipher(algorithms.AES(key), modes.CBC(package[8:24])).decryptor()
        padded = decryptor.update(package[24:]) + decryptor.finalize()
        unpadder = padding.PKCS7(128).unpadder()
        graph = unpadder.update(padded) + unpadder.finalize()
        options = ort.SessionOptions()
        options.intra_op_num_threads = 1
        options.inter_op_num_threads = 1
        options.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
        options.add_session_config_entry("session.intra_op.allow_spinning", "0")
        options.log_severity_level = 3
        session = ort.InferenceSession(graph, options, providers=["CPUExecutionProvider"])
        inputs = session.get_inputs()
        outputs = session.get_outputs()
        if model_id == "plate-detector-lite":
            resize = "stretch" if session.get_modelmeta().custom_metadata_map.get("plate_resize_mode") == "stretch" else "center_letterbox"
        if len(inputs) != 1 or inputs[0].type != "tensor(float)" or not all(isinstance(d, int) and d > 0 for d in inputs[0].shape):
            raise RuntimeError(f"Unsupported model input for {model_id}.")
        entry = {
            "id": model_id, "file": source.name, "source": relative_path,
            "packageFormat": "HSHM0001", "packageBytes": len(package),
            "sha256": hashlib.sha256(package).hexdigest(),
            "input": {"name": inputs[0].name, "shape": inputs[0].shape, "type": "float32"},
            "outputs": [{"name": item.name, "shape": item.shape, "type": item.type} for item in outputs],
            "preprocessing": {"order": order, "resize": resize, "scale": scale, "padding": 114},
            "decoder": decoder,
        }
        if model_id == "vehicle-color-lite":
            sidecar = source.with_suffix(".color.json")
            entry["colorContract"] = json.loads(sidecar.read_text(encoding="utf-8-sig"))
            shutil.copyfile(sidecar, destination / sidecar.name)
        if model_id == "plate-ocr-fa-lite":
            for suffix in (".labels.json", ".ocr.json"):
                sidecar = source.with_suffix(suffix)
                shutil.copyfile(sidecar, destination / sidecar.name)
        shutil.copyfile(source, destination / source.name)
        if args.verify:
            values = session.run(None, {inputs[0].name: np.zeros(inputs[0].shape, dtype=np.float32)})
            if not all(np.isfinite(value).all() for value in values):
                raise RuntimeError(f"Non-finite model output for {model_id}.")
            results.append({"id": model_id, "cpuSmoke": "passed", "outputShapes": [list(value.shape) for value in values]})
        entries.append(entry)
        print(json.dumps({"id": model_id, "bytes": len(package), "input": inputs[0].shape,
                          "outputs": [item.shape for item in outputs]}, ensure_ascii=False))
        del session, graph, padded
    del key
    notices = destination / "notices"
    notices.mkdir(exist_ok=True)
    for family in ("VehicleDetection", "VehicleColor"):
        for name in ("LICENSE.txt", "NOTICE.txt"):
            source = args.source_root / "HshDetectionEngin/Models" / family / name
            if source.is_file():
                shutil.copyfile(source, notices / f"{family}-{name}")
    catalog = {"schemaVersion": 1, "models": entries, "unavailableCapabilities": ["vehicle_make", "vehicle_model"]}
    (destination / "catalog.json").write_text(json.dumps(catalog, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    report = project / "artifacts/reports/models-import.json"
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(json.dumps({"models": results, "plaintextGraphsWritten": False,
                                 "phoneExecuted": False}, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    try:
        main()
    except Exception:
        # Crypto/native exceptions can contain paths or sensitive deployment information.
        raise SystemExit("Protected model import failed; verify source files, Python dependencies and model access.") from None
