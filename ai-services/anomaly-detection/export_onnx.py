"""Exports models/<version>/model.keras to models/<version>/vibration-anomaly-ae-<version>.onnx (opset 13, dynamic batch).

    python export_onnx.py --version 1.0.0

The graph is written from the trained weights with the onnx package. A general converter (tf2onnx) has no release for
Python 3.13. The result is compared with the Keras model before it is accepted.
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np


def build(encoder: list[np.ndarray], decoder: list[np.ndarray]):
    from onnx import TensorProto, checker, helper, numpy_helper

    features = encoder[0].shape[0]
    weights = {"encoder_kernel": encoder[0], "encoder_bias": encoder[1], "decoder_kernel": decoder[0], "decoder_bias": decoder[1]}
    nodes = [
        helper.make_node("Gemm", ["input", "encoder_kernel", "encoder_bias"], ["hidden"]),
        helper.make_node("Relu", ["hidden"], ["activated"]),
        helper.make_node("Gemm", ["activated", "decoder_kernel", "decoder_bias"], ["reconstruction"]),
        helper.make_node("Sub", ["reconstruction", "input"], ["difference"]),
        helper.make_node("Mul", ["difference", "difference"], ["squared"]),
        helper.make_node("ReduceMean", ["squared"], ["reconstruction_error"], axes=[1], keepdims=1),
    ]
    graph = helper.make_graph(
        nodes, "vibration-anomaly-ae",
        [helper.make_tensor_value_info("input", TensorProto.FLOAT, ["N", features])],
        [helper.make_tensor_value_info("reconstruction_error", TensorProto.FLOAT, ["N", 1])],
        [numpy_helper.from_array(value.astype(np.float32), name) for name, value in weights.items()],
    )
    model = helper.make_model(graph, producer_name="edgeai", opset_imports=[helper.make_opsetid("", 13)])
    model.ir_version = 8
    checker.check_model(model)
    return model


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    args = parser.parse_args()

    import keras
    import onnx
    import onnxruntime as ort

    folder = Path(__file__).parent / "models" / args.version
    trained = keras.saving.load_model(folder / "model.keras", safe_mode=False)
    target = folder / f"vibration-anomaly-ae-{args.version}.onnx"
    onnx.save(build(trained.get_layer("encoder").get_weights(), trained.get_layer("decoder").get_weights()), str(target))

    samples = np.random.default_rng(0).normal(size=(64, trained.input_shape[-1])).astype(np.float32)
    scores = ort.InferenceSession(str(target), providers=["CPUExecutionProvider"]).run(None, {"input": samples})[0]
    np.testing.assert_allclose(scores, trained.predict(samples, verbose=0), rtol=1e-3, atol=1e-5, equal_nan=True)
    print(f"{target} ({target.stat().st_size} bytes); same scores as the trained model on {len(samples)} samples")


if __name__ == "__main__":
    main()
