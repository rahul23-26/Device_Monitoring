"""Prints input/output tensor specs of an ONNX or TFLite file as the JSON the upload form expects (M1-03 metadata extraction).

    python inspect_model.py path/to/model.onnx
    python inspect_model.py path/to/model.tflite
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

DTYPES_ONNX = {1: "float32", 10: "float16", 11: "float64", 3: "int8", 2: "uint8", 5: "int16", 6: "int32", 7: "int64", 9: "bool", 8: "string"}


def inspect_onnx(path: Path) -> dict:
    import onnx

    model = onnx.load(str(path))

    def tensors(values):
        out = []
        for v in values:
            t = v.type.tensor_type
            shape = [d.dim_value if d.dim_value > 0 else -1 for d in t.shape.dim]
            out.append({"name": v.name, "dtype": DTYPES_ONNX.get(t.elem_type, "float32"), "shape": shape})
        return out

    initializers = {i.name for i in model.graph.initializer}
    return {
        "format": "ONNX",
        "irVersion": model.ir_version,
        "opsets": [{"domain": o.domain or "ai.onnx", "version": o.version} for o in model.opset_import],
        "inputSpec": tensors(v for v in model.graph.input if v.name not in initializers),
        "outputSpec": tensors(model.graph.output),
    }


def inspect_tflite(path: Path) -> dict:
    try:
        from ai_edge_litert.interpreter import Interpreter  # type: ignore
    except ImportError:
        from tensorflow.lite import Interpreter  # type: ignore

    interpreter = Interpreter(model_path=str(path))

    def tensors(details):
        return [{"name": d["name"], "dtype": str(d["dtype"].__name__ if hasattr(d["dtype"], "__name__") else d["dtype"]),
                 "shape": [int(s) if i > 0 else -1 for i, s in enumerate(d["shape"])]} for d in details]

    return {"format": "TFLITE", "inputSpec": tensors(interpreter.get_input_details()), "outputSpec": tensors(interpreter.get_output_details())}


def main() -> None:
    path = Path(sys.argv[1])
    result = inspect_tflite(path) if path.suffix.lower() == ".tflite" else inspect_onnx(path)
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
