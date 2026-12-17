"""Local inference runtime used by the edge agent for TFLite (and optionally ONNX) models.

Contract (EdgeAI.Shared/Agent/AgentContracts.cs: LocalInfer*):
  POST /load  {"modelPath": "...", "format": "TFLITE|ONNX", "threads": 2}
  POST /infer {"input": [floats], "shape": [1, 16]}  -> {"output": [...], "shape": [1, 1], "latencyMs": 0.4}
  GET  /health                                       -> {"status": "ok", "loaded": true, "format": "TFLITE", ...}

Binds to 127.0.0.1 only: the agent is the sole client and the service is never exposed on the network.
"""

from __future__ import annotations

import os
import threading
import time
from pathlib import Path
from typing import Any

import numpy as np
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field

app = FastAPI(title="EdgeAI model-inference", version="0.1.0", docs_url=None, redoc_url=None)

_lock = threading.Lock()
_state: dict[str, Any] = {"runner": None, "format": None, "path": None, "loaded_at": None, "inferences": 0}

ALLOWED_ROOT = Path(os.environ.get("EDGEAI_MODELS_ROOT", "/var/lib/edgeai/models")).resolve()


class LoadRequest(BaseModel):
    modelPath: str = Field(..., min_length=1)
    format: str = Field(..., pattern="(?i)^(tflite|onnx)$")
    threads: int = Field(2, ge=1, le=64)


class InferRequest(BaseModel):
    input: list[float] = Field(..., min_length=1)
    shape: list[int] = Field(..., min_length=1)


class InferResponse(BaseModel):
    output: list[float]
    shape: list[int]
    latencyMs: float


class _TfliteRunner:
    def __init__(self, path: str, threads: int) -> None:
        try:  # LiteRT (new name) first, then the classic tflite-runtime wheel, then full TensorFlow.
            from ai_edge_litert.interpreter import Interpreter  # type: ignore
        except ImportError:
            try:
                from tflite_runtime.interpreter import Interpreter  # type: ignore
            except ImportError:
                from tensorflow.lite import Interpreter  # type: ignore
        self._interpreter = Interpreter(model_path=path, num_threads=threads)
        self._interpreter.allocate_tensors()
        self._input = self._interpreter.get_input_details()[0]
        self._output = self._interpreter.get_output_details()[0]

    def run(self, data: np.ndarray) -> np.ndarray:
        current = tuple(self._input["shape"])
        if current != data.shape:
            self._interpreter.resize_tensor_input(self._input["index"], list(data.shape), strict=False)
            self._interpreter.allocate_tensors()
            self._input = self._interpreter.get_input_details()[0]
            self._output = self._interpreter.get_output_details()[0]
        self._interpreter.set_tensor(self._input["index"], data.astype(np.float32))
        self._interpreter.invoke()
        return self._interpreter.get_tensor(self._output["index"])


class _OnnxRunner:
    def __init__(self, path: str, threads: int) -> None:
        import onnxruntime as ort  # type: ignore

        options = ort.SessionOptions()
        options.intra_op_num_threads = threads
        options.inter_op_num_threads = 1
        self._session = ort.InferenceSession(path, options, providers=["CPUExecutionProvider"])
        self._input_name = self._session.get_inputs()[0].name
        self._output_name = self._session.get_outputs()[0].name

    def run(self, data: np.ndarray) -> np.ndarray:
        return self._session.run([self._output_name], {self._input_name: data.astype(np.float32)})[0]


def _check_path(raw: str) -> Path:
    path = Path(raw).resolve()
    if not path.is_file():
        raise HTTPException(status_code=404, detail="model file not found")
    try:
        path.relative_to(ALLOWED_ROOT)
    except ValueError:
        raise HTTPException(status_code=403, detail=f"model path must be under {ALLOWED_ROOT}") from None
    return path


@app.post("/load")
def load(request: LoadRequest) -> dict[str, Any]:
    path = _check_path(request.modelPath)
    fmt = request.format.upper()
    try:
        runner = _TfliteRunner(str(path), request.threads) if fmt == "TFLITE" else _OnnxRunner(str(path), request.threads)
    except Exception as exc:  # noqa: BLE001 - surface the runtime's message to the agent
        raise HTTPException(status_code=422, detail=f"model_load_failed: {exc}") from exc
    with _lock:
        _state.update(runner=runner, format=fmt, path=str(path), loaded_at=time.time(), inferences=0)
    return {"loaded": True, "format": fmt, "path": str(path)}


@app.post("/infer", response_model=InferResponse)
def infer(request: InferRequest) -> InferResponse:
    with _lock:
        runner = _state["runner"]
        if runner is None:
            raise HTTPException(status_code=409, detail="not_loaded")
        expected = int(np.prod(request.shape))
        if expected != len(request.input):
            raise HTTPException(status_code=400, detail=f"shape {request.shape} needs {expected} values, got {len(request.input)}")
        data = np.asarray(request.input, dtype=np.float32).reshape(request.shape)
        started = time.perf_counter()
        try:
            output = runner.run(data)
        except Exception as exc:  # noqa: BLE001
            raise HTTPException(status_code=500, detail=f"inference_failed: {exc}") from exc
        latency = (time.perf_counter() - started) * 1000.0
        _state["inferences"] += 1
    output = np.asarray(output, dtype=np.float32)
    return InferResponse(output=output.reshape(-1).tolist(), shape=list(output.shape), latencyMs=round(latency, 3))


@app.get("/health")
def health() -> dict[str, Any]:
    return {
        "status": "ok",
        "loaded": _state["runner"] is not None,
        "format": _state["format"],
        "path": _state["path"],
        "inferences": _state["inferences"],
        "loadedAt": _state["loaded_at"],
    }


if __name__ == "__main__":
    import uvicorn

    uvicorn.run(app, host="127.0.0.1", port=int(os.environ.get("EDGEAI_INFERENCE_PORT", "8100")), log_level="warning")
