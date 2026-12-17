"""Trains the vibration anomaly auto-encoder on synthetic data and writes models/<version>/model.keras + baseline.json + specs.

    python train.py --version 1.0.0 [--epochs 30] [--hidden 8] [--seed 42]

Output layout (git-ignored):
    models/1.0.0/model.keras       trained Keras model (input [N,16] -> reconstruction error [N,1])
    models/1.0.0/baseline.json     per-feature baseline statistics for the manifest (drift / PSI)
    models/1.0.0/specs.json        inputSpec / outputSpec JSON for the upload form
    models/1.0.0/metrics.json      threshold and validation metrics
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np

from data import FEATURES, anomalous_samples, baseline_stats, normal_samples


def build_model(hidden: int, seed: int):
    import keras

    keras.utils.set_random_seed(seed)
    inputs = keras.Input(shape=(len(FEATURES),), name="input")
    h = keras.layers.Dense(hidden, activation="relu", name="encoder")(inputs)
    x_hat = keras.layers.Dense(len(FEATURES), name="decoder")(h)
    # Output is the per-sample mean squared reconstruction error so the edge agent reads a single anomaly score.
    # Built from standard layers only: a saved model with a Python function in it cannot be loaded safely elsewhere.
    difference = keras.layers.Subtract(name="difference")([x_hat, inputs])
    squared = keras.layers.Multiply(name="squared")([difference, difference])
    error = keras.layers.GlobalAveragePooling1D(name="reconstruction_error")(keras.layers.Reshape((len(FEATURES), 1))(squared))
    autoencoder = keras.Model(inputs, x_hat, name="autoencoder")
    scorer = keras.Model(inputs, error, name="anomaly_scorer")
    return autoencoder, scorer


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--epochs", type=int, default=30)
    parser.add_argument("--hidden", type=int, default=8)
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--samples", type=int, default=20000)
    args = parser.parse_args()

    out = Path(__file__).parent / "models" / args.version
    out.mkdir(parents=True, exist_ok=True)

    x_train = normal_samples(args.samples, seed=args.seed)
    x_val = normal_samples(args.samples // 5, seed=args.seed + 1)
    x_anom = anomalous_samples(args.samples // 5, seed=args.seed + 2)

    autoencoder, scorer = build_model(args.hidden, args.seed)
    autoencoder.compile(optimizer="adam", loss="mse")
    autoencoder.fit(x_train, x_train, validation_data=(x_val, x_val), epochs=args.epochs, batch_size=256, verbose=2)

    normal_scores = scorer.predict(x_val, verbose=0).reshape(-1)
    anomaly_scores = scorer.predict(x_anom, verbose=0).reshape(-1)
    threshold = float(np.percentile(normal_scores, 99.5))
    recall = float((anomaly_scores > threshold).mean())
    false_positive = float((normal_scores > threshold).mean())

    scorer.save(out / "model.keras")
    (out / "baseline.json").write_text(json.dumps(baseline_stats(x_train), indent=2))
    (out / "specs.json").write_text(json.dumps({
        "inputSpec": [{"name": "input", "dtype": "float32", "shape": [-1, len(FEATURES)]}],
        "outputSpec": [{"name": "reconstruction_error", "dtype": "float32", "shape": [-1, 1]}],
    }, indent=2))
    (out / "metrics.json").write_text(json.dumps({
        "version": args.version,
        "anomalyThreshold": threshold,
        "anomalyRecall": recall,
        "falsePositiveRate": false_positive,
        "normalScoreMean": float(normal_scores.mean()),
        "anomalyScoreMean": float(anomaly_scores.mean()),
    }, indent=2))
    print(f"version {args.version}: threshold={threshold:.4f} recall={recall:.3f} fpr={false_positive:.4f} -> {out}")


if __name__ == "__main__":
    main()
