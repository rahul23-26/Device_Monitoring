"""Synthetic sensor stream publisher with a small control API.

Publishes `{ts, features{...}}` to MQTT topic `sensors/{deviceId}/stream` for every configured device at the
configured rate, with per-device drift and anomaly-rate scenarios that can be changed at runtime:

  GET  /devices                         current scenarios
  PUT  /devices/{deviceId}/scenario     {"drift": 0.0, "anomalyRate": 0.0, "rateHz": 10, "enabled": true}
  POST /devices/{deviceId}              register a device to stream to (same body)
  DELETE /devices/{deviceId}

Environment: EDGEAI_MQTT_HOST (default mosquitto), EDGEAI_MQTT_PORT (1883), EDGEAI_MQTT_TLS (false),
EDGEAI_MQTT_CERT/EDGEAI_MQTT_KEY/EDGEAI_MQTT_CA for mTLS, EDGEAI_DEVICES (comma-separated device ids to start with).
"""

from __future__ import annotations

import asyncio
import json
import math
import os
import random
import threading
import time
from datetime import datetime, timezone
from typing import Any

import paho.mqtt.client as mqtt
from fastapi import FastAPI, HTTPException
from pydantic import BaseModel, Field

FEATURES = [
    "temperature", "vibration_x", "vibration_y", "vibration_z", "pressure", "current", "rpm", "humidity",
    "vib_rms", "vib_peak", "vib_kurtosis", "bearing_temp", "oil_pressure", "flow_rate", "torque", "noise_db",
]


class Scenario(BaseModel):
    drift: float = Field(0.0, ge=-10, le=10, description="constant offset added to features (scaled per feature)")
    anomalyRate: float = Field(0.0, ge=0, le=1)
    rateHz: int = Field(10, ge=1, le=200)
    enabled: bool = True


app = FastAPI(title="EdgeAI synthetic-data-generator", version="0.1.0")
_devices: dict[str, Scenario] = {}
_lock = threading.Lock()
_published = 0

_client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id="edgeai-synthetic-generator")
if os.environ.get("EDGEAI_MQTT_TLS", "false").lower() == "true":
    _client.tls_set(ca_certs=os.environ.get("EDGEAI_MQTT_CA"), certfile=os.environ.get("EDGEAI_MQTT_CERT"), keyfile=os.environ.get("EDGEAI_MQTT_KEY"))
_client.connect_async(os.environ.get("EDGEAI_MQTT_HOST", "mosquitto"), int(os.environ.get("EDGEAI_MQTT_PORT", "1883")), keepalive=30)
_client.loop_start()


def _sample(tick: float, scenario: Scenario, rng: random.Random) -> dict[str, Any]:
    anomaly = scenario.anomalyRate > 0 and rng.random() < scenario.anomalyRate
    features = {}
    for i, name in enumerate(FEATURES):
        value = 0.3 * math.sin(tick * (0.2 + i * 0.05) + i) + rng.gauss(0, 0.25)
        if anomaly:
            value += (4.0 if i % 3 == 0 else 2.5) * (rng.random() + 0.5)
        features[name] = round(value + scenario.drift * (1 + i % 4), 4)
    return {"ts": datetime.now(timezone.utc).isoformat(), "features": features}


async def _stream(device_id: str) -> None:
    global _published
    rng = random.Random(device_id)
    tick = 0.0
    while True:
        with _lock:
            scenario = _devices.get(device_id)
        if scenario is None:
            return
        if scenario.enabled:
            _client.publish(f"sensors/{device_id}/stream", json.dumps(_sample(tick, scenario, rng)), qos=0)
            _published += 1
        tick += 1.0 / scenario.rateHz
        await asyncio.sleep(1.0 / scenario.rateHz)


_tasks: dict[str, asyncio.Task] = {}


@app.on_event("startup")
async def _startup() -> None:
    for device_id in filter(None, os.environ.get("EDGEAI_DEVICES", "").split(",")):
        _devices[device_id.strip()] = Scenario()
        _tasks[device_id.strip()] = asyncio.create_task(_stream(device_id.strip()))


@app.get("/devices")
def list_devices() -> dict[str, Any]:
    with _lock:
        return {"published": _published, "mqttConnected": _client.is_connected(), "devices": {k: v.model_dump() for k, v in _devices.items()}}


@app.post("/devices/{device_id}")
async def add_device(device_id: str, scenario: Scenario | None = None) -> dict[str, Any]:
    with _lock:
        _devices[device_id] = scenario or Scenario()
    if device_id not in _tasks or _tasks[device_id].done():
        _tasks[device_id] = asyncio.create_task(_stream(device_id))
    return {"deviceId": device_id, "scenario": _devices[device_id].model_dump()}


@app.put("/devices/{device_id}/scenario")
def set_scenario(device_id: str, scenario: Scenario) -> dict[str, Any]:
    with _lock:
        if device_id not in _devices:
            raise HTTPException(status_code=404, detail="unknown device")
        _devices[device_id] = scenario
    return {"deviceId": device_id, "scenario": scenario.model_dump()}


@app.delete("/devices/{device_id}")
def remove_device(device_id: str) -> dict[str, str]:
    with _lock:
        _devices.pop(device_id, None)
    return {"deviceId": device_id}


@app.get("/health")
def health() -> dict[str, Any]:
    return {"status": "ok", "mqttConnected": _client.is_connected(), "devices": len(_devices), "published": _published, "time": time.time()}
