"""Synthetic industrial sensor data for training and evaluation (no client data; same 16 features as the agent's simulator)."""

from __future__ import annotations

import numpy as np

FEATURES = [
    "temperature", "vibration_x", "vibration_y", "vibration_z", "pressure", "current", "rpm", "humidity",
    "vib_rms", "vib_peak", "vib_kurtosis", "bearing_temp", "oil_pressure", "flow_rate", "torque", "noise_db",
]


def normal_samples(n: int, seed: int = 0, rate_hz: int = 10) -> np.ndarray:
    """Zero-mean sinusoids plus Gaussian noise: the 'healthy machine' distribution (matches SimulatedSensorSource)."""
    rng = np.random.default_rng(seed)
    t = np.arange(n) / rate_hz
    x = np.empty((n, len(FEATURES)), dtype=np.float32)
    for i in range(len(FEATURES)):
        x[:, i] = 0.3 * np.sin(t * (0.2 + i * 0.05) + i) + rng.normal(0, 0.25, n)
    return x


def anomalous_samples(n: int, seed: int = 1) -> np.ndarray:
    """Normal samples with a bearing-fault style offset burst on every third feature."""
    rng = np.random.default_rng(seed)
    x = normal_samples(n, seed + 100)
    for i in range(len(FEATURES)):
        x[:, i] += (4.0 if i % 3 == 0 else 2.5) * (rng.random(n) + 0.5)
    return x


def baseline_stats(x: np.ndarray, bins: int = 10) -> dict[str, dict]:
    """Per-feature baseline for the package manifest (mean, std, min, max, histogram edges/counts) used for PSI drift."""
    stats: dict[str, dict] = {}
    for i, name in enumerate(FEATURES):
        col = x[:, i].astype(float)
        counts, edges = np.histogram(col, bins=bins)
        stats[name] = {
            "mean": float(col.mean()),
            "std": float(col.std(ddof=1)),
            "min": float(col.min()),
            "max": float(col.max()),
            "histogramEdges": [float(e) for e in edges],
            "histogramCounts": [int(c) for c in counts],
        }
    return stats
