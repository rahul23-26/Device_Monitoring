#!/usr/bin/env bash
# Stage "AI services": train the anomaly model, export ONNX and TFLite, test the inference service.
set -euo pipefail
root="$PWD"; logs="$root/artifacts/jenkins"; mkdir -p "$logs"
cd "$root/ai-services/anomaly-detection"
pip install -q -r requirements.txt > "$logs/pip-training.log" 2>&1 || { tail -8 "$logs/pip-training.log"; exit 1; }
for step in "train.py --epochs 10" export_onnx.py export_tflite.py; do
  python $step --version 1.0.0 > "$logs/step.log" 2>&1 || { tail -12 "$logs/step.log"; exit 1; }
  tail -1 "$logs/step.log"
done
export EDGEAI_TEST_TFLITE="$PWD/models/1.0.0/vibration-anomaly-ae-1.0.0.tflite"
cd "$root/ai-services/model-inference"
python -m venv /tmp/service && . /tmp/service/bin/activate
pip install -q -r requirements.txt pytest httpx onnx > "$logs/pip-service.log" 2>&1 || { tail -8 "$logs/pip-service.log"; exit 1; }
python -m pytest -q
