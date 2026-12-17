"""API tests for the local inference runtime (run: pytest ai-services/model-inference)."""

from __future__ import annotations

import os
from pathlib import Path

import numpy as np
import pytest
from fastapi.testclient import TestClient

MODELS_ROOT = Path(__file__).resolve().parent / "fixtures"
os.environ["EDGEAI_MODELS_ROOT"] = str(MODELS_ROOT)

from app.main import app  # noqa: E402

client = TestClient(app)


def _tiny_onnx(path: Path) -> None:
    """Writes a one-node ONNX graph (y = x * 2) with onnx helpers."""
    import onnx
    from onnx import TensorProto, helper

    node = helper.make_node("Mul", ["input", "two"], ["output"])
    two = helper.make_tensor("two", TensorProto.FLOAT, [1], [2.0])
    graph = helper.make_graph([node], "double", [helper.make_tensor_value_info("input", TensorProto.FLOAT, ["N", 4])],
                              [helper.make_tensor_value_info("output", TensorProto.FLOAT, ["N", 4])], initializer=[two])
    model = helper.make_model(graph, opset_imports=[helper.make_opsetid("", 13)])
    model.ir_version = 8
    onnx.save(model, str(path))


@pytest.fixture(scope="module")
def onnx_model() -> Path:
    pytest.importorskip("onnx")
    MODELS_ROOT.mkdir(exist_ok=True)
    path = MODELS_ROOT / "double.onnx"
    _tiny_onnx(path)
    return path


def test_health_before_load() -> None:
    response = client.get("/health")
    assert response.status_code == 200
    assert response.json()["status"] == "ok"


def test_infer_without_model_is_409() -> None:
    response = client.post("/infer", json={"input": [1, 2, 3, 4], "shape": [1, 4]})
    assert response.status_code == 409


def test_load_outside_models_root_is_403(tmp_path: Path) -> None:
    rogue = tmp_path / "x.onnx"
    rogue.write_bytes(b"not a model")
    response = client.post("/load", json={"modelPath": str(rogue), "format": "ONNX", "threads": 1})
    assert response.status_code == 403


def test_load_and_infer_onnx(onnx_model: Path) -> None:
    response = client.post("/load", json={"modelPath": str(onnx_model), "format": "ONNX", "threads": 1})
    assert response.status_code == 200, response.text
    response = client.post("/infer", json={"input": [1, 2, 3, 4], "shape": [1, 4]})
    assert response.status_code == 200, response.text
    body = response.json()
    assert body["shape"] == [1, 4]
    assert np.allclose(body["output"], [2, 4, 6, 8])
    assert body["latencyMs"] >= 0


@pytest.mark.skipif("EDGEAI_TEST_TFLITE" not in os.environ, reason="needs the exported model of ai-services/anomaly-detection")
def test_trained_model_scores_the_same_as_tflite_and_onnx() -> None:
    """EDGEAI_TEST_TFLITE: the .tflite file; the .onnx file of the same version lies next to it."""
    source = Path(os.environ["EDGEAI_TEST_TFLITE"])
    MODELS_ROOT.mkdir(exist_ok=True)
    samples = np.random.default_rng(3).normal(size=(1, 16)).astype(np.float32)
    scores = []
    for path, name in ((source, "TFLITE"), (source.with_suffix(".onnx"), "ONNX")):
        copy = MODELS_ROOT / path.name
        copy.write_bytes(path.read_bytes())
        response = client.post("/load", json={"modelPath": str(copy), "format": name, "threads": 1})
        assert response.status_code == 200, response.text
        response = client.post("/infer", json={"input": samples.reshape(-1).tolist(), "shape": [1, 16]})
        assert response.status_code == 200, response.text
        scores.append(response.json()["output"][0])
    assert np.isclose(scores[0], scores[1], rtol=1e-3), scores


def test_shape_mismatch_is_400(onnx_model: Path) -> None:
    client.post("/load", json={"modelPath": str(onnx_model), "format": "ONNX", "threads": 1})
    response = client.post("/infer", json={"input": [1, 2, 3], "shape": [1, 4]})
    assert response.status_code == 400
