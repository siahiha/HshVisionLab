"""Create fixed-size YOLOX ONNX variants from the verified official graphs.

Run Protect-Models.ps1 afterwards to package these graphs for the application.
Only shape metadata changes; nodes, parameters and preprocessing stay identical.
"""
import argparse
import copy
import hashlib
import json
from pathlib import Path

import onnx

MODELS = {
    "yolox_nano": (416, "c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d"),
    "yolox_s": (640, "c5c2d13e59ae883e6af3b45daea64af4833a4951c92d116ec270d9ddbe998063"),
    "yolox_m": (640, "21ff6cfdeb53b013bac2249599e55f00bff3cfdfdab37ed7a4620818c1d15b3f"),
}


def signature(graph):
    return hashlib.sha256(b"".join(node.SerializeToString() for node in graph.node) +
                          b"".join(value.SerializeToString() for value in graph.initializer)).digest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-directory", type=Path,
                        default=Path(__file__).resolve().parents[1] / "RawModels/VehicleDetection")
    args = parser.parse_args()
    report = []
    for name, (native, expected) in MODELS.items():
        source = args.source_directory / f"{name}.onnx"
        if hashlib.sha256(source.read_bytes()).hexdigest() != expected:
            raise ValueError(f"Unexpected source graph checksum for {name}.")
        original = onnx.load(source)
        if [d.dim_value for d in original.graph.input[0].type.tensor_type.shape.dim] != [1, 3, native, native]:
            raise ValueError(f"Unexpected source input shape for {name}.")
        for size in (640, 960):
            if size == native:
                continue
            model = copy.deepcopy(original)
            model.graph.input[0].type.tensor_type.shape.dim[2].dim_value = size
            model.graph.input[0].type.tensor_type.shape.dim[3].dim_value = size
            rows = sum((size // stride) ** 2 for stride in (8, 16, 32))
            model.graph.output[0].type.tensor_type.shape.dim[1].dim_value = rows
            del model.graph.value_info[:]
            model = onnx.shape_inference.infer_shapes(model, strict_mode=True)
            if signature(model.graph) != signature(original.graph):
                raise ValueError("Shape adaptation modified graph operators or parameters.")
            onnx.checker.check_model(model, full_check=True)
            destination = args.source_directory / f"{name}_{size}.onnx"
            onnx.save(model, destination)
            checksum = hashlib.sha256(destination.read_bytes()).hexdigest()
            report.append({"model": destination.name, "sha256": checksum, "sourceSha256": expected,
                           "input": [1, 3, size, size], "output": [1, rows, 85]})
            print(f"{destination.name} SHA-256 {checksum}", flush=True)
    (args.source_directory / "input-sizes.conversion-report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
