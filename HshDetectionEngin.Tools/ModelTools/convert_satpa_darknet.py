"""Convert the three networks used by Satpa's ANPR.dll from the resource ZIP.

Requires NumPy and ONNX. Run with the extracted-model ZIP and an output directory.
"""

from __future__ import annotations

import argparse
import hashlib
import struct
import zipfile
from pathlib import Path

import numpy as np
import onnx
from onnx import TensorProto, helper, numpy_helper


MODELS = (
    ("plate_detection", "106", "108", "SH_plate_106_108", (416, 352), 1, "p"),
    ("character_recognition", "107", "105", "SH_ocr_fa_107_105", (384, 128), 34, "fa"),
    ("character_recognition", "113", "114", "SH_ocr_en_113_114", (384, 128), 35, "en"),
)


def parse_config(config: bytes) -> list[tuple[str, dict[str, str]]]:
    sections: list[tuple[str, dict[str, str]]] = []
    for raw in config.decode("utf-8-sig").splitlines():
        line = raw.partition("#")[0].strip()
        if not line:
            continue
        if line.startswith("[") and line.endswith("]"):
            sections.append((line[1:-1], {}))
        elif sections and "=" in line:
            key, value = (part.strip() for part in line.split("=", 1))
            if key in sections[-1][1]:
                raise ValueError(f"Duplicate option: {key}")
            sections[-1][1][key] = value
        else:
            raise ValueError("Malformed Darknet config")
    if not sections or sections[0][0] != "net":
        raise ValueError("Darknet config has no [net] section")
    return sections


class Graph:
    def __init__(self) -> None:
        self.nodes: list[onnx.NodeProto] = []
        self.initializers: list[onnx.TensorProto] = []

    def const(self, value, dtype=np.float32) -> str:
        name = f"constant_{len(self.initializers)}"
        tensor = numpy_helper.from_array(np.asarray(value, dtype=dtype), name)
        self.initializers.append(tensor)
        return name

    def node(self, operation: str, *inputs: str, **attrs) -> str:
        name = f"{operation.lower()}_{len(self.nodes)}"
        self.nodes.append(helper.make_node(operation, inputs, [name], name, **attrs))
        return name

    def slice_channels(self, tensor: str, start: int, stop: int) -> str:
        starts = self.const([start], np.int64)
        ends = self.const([stop], np.int64)
        axes = self.const([1], np.int64)
        return self.node("Slice", tensor, starts, ends, axes)


def decode_head(graph, tensor, shape, options, image_width, image_height, classes):
    features, grid_height, grid_width = shape
    if int(options["classes"]) != classes or int(options.get("new_coords", 0)) != 0:
        raise ValueError("Unexpected YOLO configuration")
    anchors = np.asarray(options["anchors"].split(","), dtype=np.float32).reshape(-1, 2)
    mask = [int(value) for value in options["mask"].split(",")]
    if features != len(mask) * (5 + classes):
        raise ValueError("Unexpected YOLO head channel count")

    # Preserve Darknet order, with each cell followed by its anchors.
    anchors = anchors[mask]
    count = grid_height * grid_width * len(mask)
    shape = graph.const([1, len(mask), 5 + classes, grid_height, grid_width], np.int64)
    raw = graph.node("Reshape", tensor, shape)
    transposed = graph.node("Transpose", raw, perm=[0, 2, 3, 4, 1])
    data = graph.node("Reshape", transposed, graph.const([1, 5 + classes, count], np.int64))

    y, x = np.indices((grid_height, grid_width), dtype=np.float32)
    grid = np.repeat(np.stack([x.ravel(), y.ravel()], axis=0), len(mask), axis=1)[None]
    scale_xy = float(options.get("scale_x_y", 1))
    xy = graph.node("Sigmoid", graph.slice_channels(data, 0, 2))
    shift = graph.node("Mul", graph.node("Sub", xy, graph.const(0.5)), graph.const(scale_xy))
    center = graph.node("Add", graph.node("Add", shift, graph.const(0.5)), graph.const(grid))
    stride = graph.const([[[image_width / grid_width], [image_height / grid_height]]])
    xy_pixels = graph.node("Mul", center, stride)

    biases = np.tile(anchors.T, (1, grid_width * grid_height))[None]
    wh = graph.node("Exp", graph.slice_channels(data, 2, 4))
    wh_pixels = graph.node("Mul", wh, graph.const(biases))

    objectness = graph.node("Sigmoid", graph.slice_channels(data, 4, 5))
    probability = graph.node("Sigmoid", graph.slice_channels(data, 5, 5 + classes))
    scores = graph.node("Mul", objectness, probability)
    return graph.node("Concat", xy_pixels, wh_pixels, scores, axis=1), count


def convert(config: bytes, data: bytes, name: str, sizes, classes: int, alphabet: str):
    sections = parse_config(config)
    net = sections[0][1]
    width, height, channels = (int(net[field]) for field in ("width", "height", "channels"))
    if (width, height) != sizes or channels != 3:
        raise ValueError(f"Unexpected input shape for {name}")
    if len(data) < 20 or struct.unpack_from("<3i", data) != (0, 2, 5):
        raise ValueError("Unexpected Darknet weights format")
    weights = np.frombuffer(data, dtype="<f4", offset=20)
    offset = 0

    def read_weights(count: int) -> np.ndarray:
        nonlocal offset
        values = weights[offset : offset + count]
        if len(values) != count or not np.isfinite(values).all():
            raise ValueError("Incomplete or invalid convolution weights")
        offset += count
        return values

    graph = Graph()
    source, shape = "images", (channels, height, width)
    layers: list[tuple[str, tuple[int, int, int]]] = []
    heads: list[str] = []
    total = 0
    for index, (kind, params) in enumerate(sections[1:]):
        depth, rows, columns = shape
        if kind == "convolutional":
            filters, size, stride = (int(params[field]) for field in ("filters", "size", "stride"))
            groups = int(params.get("groups", 1))
            padding = size // 2 if int(params.get("pad", 0)) else int(params.get("padding", 0))
            if depth % groups:
                raise ValueError("Convolution groups do not divide C")
            bias = read_weights(filters)
            batchnorm = int(params.get("batch_normalize", 0)) == 1
            if batchnorm:
                scales, mean, variance = (read_weights(filters) for _ in range(3))
                if (variance < 0).any():
                    raise ValueError("Negative batch-norm variance")
            kernel = read_weights(filters * (depth // groups) * size * size)
            kernel = kernel.reshape(filters, depth // groups, size, size)
            if batchnorm:
                # Fold BN using OpenCV's Darknet batch-norm epsilon.
                multiplier = scales / np.sqrt(variance + np.float32(1e-6))
                kernel = kernel * multiplier[:, None, None, None]
                bias = bias - mean * multiplier
            source = graph.node(
                "Conv", source, graph.const(kernel), graph.const(bias), group=groups,
                pads=[padding] * 4, strides=[stride] * 2,
            )
            activation = params["activation"]
            if activation == "leaky":
                source = graph.node("LeakyRelu", source, alpha=0.1)
            elif activation == "mish":
                source = graph.node("Mul", source, graph.node("Tanh", graph.node("Softplus", source)))
            elif activation != "linear":
                raise ValueError(f"Unsupported activation: {activation}")
            shape = (filters, (rows + 2 * padding - size) // stride + 1,
                     (columns + 2 * padding - size) // stride + 1)
        elif kind == "maxpool":
            size, stride = (int(params[field]) for field in ("size", "stride"))
            padding = int(params.get("padding", size - 1))
            before, after = padding // 2, padding - padding // 2
            source = graph.node(
                "MaxPool", source, kernel_shape=[size] * 2, pads=[before, before, after, after],
                strides=[stride] * 2,
            )
            shape = (depth, (rows + padding - size) // stride + 1,
                     (columns + padding - size) // stride + 1)
        elif kind == "route":
            refs = [int(value) for value in params["layers"].split(",")]
            refs = [index + ref if ref < 0 else ref for ref in refs]
            if any(not 0 <= ref < index for ref in refs):
                raise ValueError("Route points to a nonpreceding layer")
            values = [layers[ref] for ref in refs]
            rows, columns = values[0][1][1:]
            if any(item[1][1:] != (rows, columns) for item in values):
                raise ValueError("Route inputs have different spatial shapes")
            groups, group_id = (int(params.get(key, default)) for key, default in
                                (("groups", 1), ("group_id", 0)))
            if not 0 <= group_id < groups or any(item[1][0] % groups for item in values):
                raise ValueError("Invalid route channel group")
            routed = []
            depth = 0
            for tensor, (channels_in, _, _) in values:
                chunk = channels_in // groups
                if groups > 1:
                    tensor = graph.slice_channels(tensor, chunk * group_id, chunk * (1 + group_id))
                routed.append(tensor)
                depth += chunk
            source = routed[0] if len(routed) == 1 else graph.node("Concat", *routed, axis=1)
            shape = (depth, rows, columns)
        elif kind == "yolo":
            head, count = decode_head(graph, source, shape, params, width, height, classes)
            heads.append(head)
            total += count
        else:
            raise ValueError(f"Unsupported Darknet layer: {kind}")
        layers.append((source, shape))

    if len(heads) != 2 or offset != weights.size:
        raise ValueError(f"{name} requires two YOLO heads and must consume every weight")
    output_name = graph.node("Concat", *heads, axis=2)
    model_graph = helper.make_graph(
        graph.nodes, name,
        [helper.make_tensor_value_info("images", TensorProto.FLOAT, [1, channels, height, width])],
        [helper.make_tensor_value_info(output_name, TensorProto.FLOAT, [1, 4 + classes, total])],
        graph.initializers,
    )
    model = helper.make_model(model_graph, opset_imports=[helper.make_opsetid("", 13)], ir_version=8)
    model.producer_name = "HshDetectionEngin Satpa Darknet converter"
    metadata = {
        "source": "Satpa ANPR.dll Darknet resources",
        "cfg_resource": name.split("_")[-2],
        "weights_resource": name.split("_")[-1],
        "cfg_sha256": hashlib.sha256(config).hexdigest(),
        "weights_sha256": hashlib.sha256(data).hexdigest(),
        "output_format": "cxcywh_input_pixels_then_class_scores",
    }
    if alphabet == "p":
        metadata["names"] = "{0: 'plate'}"
        metadata["plate_detector_input_size"] = "fixed"
        metadata["plate_resize_mode"] = "stretch"
    elif alphabet == "en":
        metadata["names"] = str(dict(enumerate("0123456789ABCDEFGHIJKLMNPQRSTUVWXYZ")))
    helper.set_model_props(model, metadata)
    onnx.checker.check_model(model, full_check=True)
    return model


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output_directory", type=Path)
    args = parser.parse_args()
    args.output_directory.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(args.archive) as source:
        for folder, cfg_id, weights_id, name, size, classes, alphabet in MODELS:
            base = f"{folder}/cfg{cfg_id}_weights{weights_id}"
            model = convert(source.read(base + ".cfg"), source.read(base + ".weights"),
                            name, size, classes, alphabet)
            output = args.output_directory / (name + ".onnx")
            onnx.save_model(model, output)
            print(output.name, list(d.dim_value for d in model.graph.output[0].type.tensor_type.shape.dim))


if __name__ == "__main__":
    main()

