"""Creates the deliberately faulty demo variant used to prove automatic rollback (demo step "deploy v1.2.0 faulty").

    python make_faulty.py --source 1.1.0 --version 1.2.0-faulty [--bias 3.0] [--gain 25]

The decoder bias is shifted and its weights amplified so every sample reconstructs badly: the agent then reports
an anomaly storm and, with --nan, a share of non-finite outputs (inference failures) that breach the canary
error-rate threshold. The file is a valid model: it passes packaging, signing and the local health check, which
is exactly the scenario the canary health policy has to catch.
"""

from __future__ import annotations

import argparse
import shutil
from pathlib import Path

import numpy as np


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", required=True, help="trained version folder under models/")
    parser.add_argument("--version", required=True, help="new version folder name, e.g. 1.2.0-faulty")
    parser.add_argument("--bias", type=float, default=3.0)
    parser.add_argument("--gain", type=float, default=25.0)
    parser.add_argument("--nan", action="store_true", help="also poison one decoder weight with NaN (non-finite outputs -> failures)")
    args = parser.parse_args()

    import keras

    root = Path(__file__).parent / "models"
    src = root / args.source
    dst = root / args.version
    dst.mkdir(parents=True, exist_ok=True)
    model = keras.saving.load_model(src / "model.keras", safe_mode=False)
    decoder = model.get_layer("decoder")
    kernel, bias = decoder.get_weights()
    kernel = kernel * args.gain
    bias = bias + args.bias
    if args.nan:
        kernel[0, 0] = np.nan
    decoder.set_weights([kernel, bias])
    model.save(dst / "model.keras")
    for name in ("baseline.json", "specs.json"):
        shutil.copy(src / name, dst / name)
    print(f"faulty model written to {dst} (gain {args.gain}, bias {args.bias}, nan={args.nan}); run export_onnx.py/export_tflite.py --version {args.version}")


if __name__ == "__main__":
    main()
