-- Seed: the two demonstration device classes (spec: support at least two device classes).
INSERT INTO device_classes (id, code, name, architecture, supported_formats, min_memory_mb, supports_local_python_runtime, description) VALUES
  ('c0000000-0000-7000-8000-000000000001', 'GATEWAY_X64',   'Industrial PC gateway (x86-64)', 'x64',   ARRAY['Onnx','Tflite'], 2048, true,
   'Linux x86-64 gateway. Runs ONNX in-process and TFLite through the local Python inference runtime.'),
  ('c0000000-0000-7000-8000-000000000002', 'GATEWAY_ARM64', 'Compact ARM gateway (arm64)',    'arm64', ARRAY['Onnx'],          512,  false,
   'Linux arm64 gateway (Raspberry Pi class). ONNX in-process only; no local Python runtime.')
ON CONFLICT (code) DO UPDATE SET
  name = EXCLUDED.name,
  architecture = EXCLUDED.architecture,
  supported_formats = EXCLUDED.supported_formats,
  min_memory_mb = EXCLUDED.min_memory_mb,
  supports_local_python_runtime = EXCLUDED.supports_local_python_runtime,
  description = EXCLUDED.description;
