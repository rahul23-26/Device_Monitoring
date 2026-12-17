"""Exports models/<version>/model.keras to models/<version>/vibration-anomaly-ae-<version>.tflite (float32, dynamic batch).

    python export_tflite.py --version 1.0.0
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    args = parser.parse_args()

    import keras
    import tensorflow as tf

    folder = Path(__file__).parent / "models" / args.version
    model = keras.saving.load_model(folder / "model.keras", safe_mode=False)
    converter = tf.lite.TFLiteConverter.from_keras_model(model)
    converter.optimizations = []
    tflite_model = converter.convert()
    target = folder / f"vibration-anomaly-ae-{args.version}.tflite"
    target.write_bytes(tflite_model)

    interpreter = tf.lite.Interpreter(model_content=tflite_model)
    interpreter.allocate_tensors()
    inp = interpreter.get_input_details()[0]
    interpreter.set_tensor(inp["index"], np.zeros(inp["shape"], dtype=np.float32))
    interpreter.invoke()
    out = interpreter.get_tensor(interpreter.get_output_details()[0]["index"])
    assert tflite_model[4:8] == b"TFL3", "unexpected TFLite identifier"
    print(f"{target} ({len(tflite_model)} bytes); zero-input score {float(out.reshape(-1)[0]):.5f}")


if __name__ == "__main__":
    main()
