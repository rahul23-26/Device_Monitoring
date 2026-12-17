"""Exports models/<version>/model.keras to models/<version>/vibration-anomaly-ae-<version>.onnx (opset 13, dynamic batch).

    python export_onnx.py --version 1.0.0
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--opset", type=int, default=13)
    args = parser.parse_args()

    import keras
    import onnx
    import tf2onnx
    import tensorflow as tf

    folder = Path(__file__).parent / "models" / args.version
    model = keras.saving.load_model(folder / "model.keras", safe_mode=False)
    spec = (tf.TensorSpec((None, model.input_shape[-1]), tf.float32, name="input"),)
    onnx_model, _ = tf2onnx.convert.from_keras(model, input_signature=spec, opset=args.opset)
    # Normalise the output name so the manifest's outputSpec ("reconstruction_error") matches the graph.
    onnx_model.graph.output[0].name = "reconstruction_error"
    for node in onnx_model.graph.node:
        node.output[:] = ["reconstruction_error" if o == onnx_model.graph.output[0].name else o for o in node.output]
    onnx.checker.check_model(onnx_model)
    target = folder / f"vibration-anomaly-ae-{args.version}.onnx"
    onnx.save(onnx_model, str(target))

    import onnxruntime as ort

    session = ort.InferenceSession(str(target), providers=["CPUExecutionProvider"])
    sample = np.zeros((1, model.input_shape[-1]), dtype=np.float32)
    score = session.run(None, {session.get_inputs()[0].name: sample})[0]
    print(f"{target} ({target.stat().st_size} bytes); zero-input score {float(score.reshape(-1)[0]):.5f}")


if __name__ == "__main__":
    main()
