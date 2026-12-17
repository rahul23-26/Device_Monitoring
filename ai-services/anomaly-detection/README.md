# anomaly-detection (training and export)

Trains the demo vibration anomaly auto-encoder on **synthetic** data and exports ONNX and TFLite files for the
model registry. Nothing here runs on the edge; the edge runtime is `../model-inference`.

```
python -m venv .venv && . .venv/bin/activate
pip install -r requirements.txt
python train.py --version 1.0.0
python export_onnx.py --version 1.0.0          # -> models/1.0.0/vibration-anomaly-ae-1.0.0.onnx
python export_tflite.py --version 1.0.0        # -> models/1.0.0/vibration-anomaly-ae-1.0.0.tflite
python train.py --version 1.1.0 --seed 7 --hidden 12
python export_onnx.py --version 1.1.0
python make_faulty.py --source 1.1.0 --version 1.2.0-faulty --nan
python export_onnx.py --version 1.2.0-faulty
python inspect_model.py models/1.0.0/vibration-anomaly-ae-1.0.0.onnx   # specs JSON for the upload form
```

`models/` is git-ignored. Upload each file through the console (Models -> New version) with `specs.json` and
`baseline.json` from the same folder, or with the API (`POST /api/models/{id}/versions`, multipart).

Without a Python toolchain, `tools/EdgeAI.ModelForge` (`dotnet run --project tools/EdgeAI.ModelForge -- out/`)
produces functionally equivalent ONNX models (same tensor names and shapes, hand-encoded protobuf) used by the
automated tests and usable for the demo. TFLite files can only be produced with this Python toolchain.
