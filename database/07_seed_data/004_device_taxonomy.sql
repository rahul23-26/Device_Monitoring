-- Seed: the first device categories and types. They are data: administrators add, rename and switch them off in the console,
-- and nothing in the application refers to one of these codes. A row that exists is left as it is.
INSERT INTO device_categories (id, code, name, description, sort_order, is_active) VALUES
  ('ca000000-0000-7000-8000-000000000001', 'POS', 'Point of Sale', 'POS terminals and ticketing machines.', 10, true),
  ('ca000000-0000-7000-8000-000000000002', 'TRANSPORT', 'Transport', 'Electronic ticketing machines, fare gates and validators.', 20, true),
  ('ca000000-0000-7000-8000-000000000003', 'SENSORS', 'Sensors', 'Temperature, pressure, humidity and vibration sensors.', 30, true),
  ('ca000000-0000-7000-8000-000000000004', 'CONTROLLERS', 'Controllers', 'PLC, PAC and CNC controllers.', 40, true),
  ('ca000000-0000-7000-8000-000000000005', 'GATEWAYS', 'Gateways', 'IoT and edge gateways that collect data from other devices.', 50, true),
  ('ca000000-0000-7000-8000-000000000006', 'ENERGY', 'Energy', 'Smart meters and power analyzers.', 60, true),
  ('ca000000-0000-7000-8000-000000000007', 'MACHINERY', 'Machinery', 'Motors, pumps and compressors, seen through their sensors or machine interface.', 70, true),
  ('ca000000-0000-7000-8000-000000000008', 'SAFETY', 'Safety', 'Gas and smoke detectors.', 80, true),
  ('ca000000-0000-7000-8000-000000000009', 'TRACKING', 'Tracking', 'GPS trackers and RFID readers.', 90, true),
  ('ca000000-0000-7000-8000-00000000000a', 'AUTOMATION', 'Automation', 'HMI panels, RTUs and industrial robots.', 100, true),
  ('ca000000-0000-7000-8000-00000000000b', 'VISION', 'Vision', 'IP cameras, industrial cameras and barcode scanners.', 110, true),
  ('ca000000-0000-7000-8000-00000000000c', 'COMPUTING', 'Computing', 'Industrial PCs and embedded Linux devices.', 120, true)
ON CONFLICT (code) DO NOTHING;

INSERT INTO device_types (id, category_id, code, name, default_integration_mode, is_active)
SELECT v.id::uuid, c.id, v.code, v.name, v.mode, true
FROM (VALUES
  ('cb000000-0000-7000-8000-000000000001', 'POS', 'POS_TERMINAL', 'POS terminal', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000002', 'POS', 'TICKETING_MACHINE', 'Ticketing machine', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000003', 'TRANSPORT', 'ETM', 'Electronic ticketing machine (ETM)', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000004', 'TRANSPORT', 'AFC_GATE', 'AFC gate', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000005', 'TRANSPORT', 'TICKET_VALIDATOR', 'Ticket validator', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000006', 'SENSORS', 'TEMPERATURE_SENSOR', 'Temperature sensor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000007', 'SENSORS', 'PRESSURE_SENSOR', 'Pressure sensor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000008', 'SENSORS', 'HUMIDITY_SENSOR', 'Humidity sensor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000009', 'SENSORS', 'VIBRATION_SENSOR', 'Vibration sensor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000000a', 'CONTROLLERS', 'PLC', 'PLC', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000000b', 'CONTROLLERS', 'PAC', 'PAC', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000000c', 'CONTROLLERS', 'CNC', 'CNC controller', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000000d', 'GATEWAYS', 'IOT_GATEWAY', 'IoT gateway', 'NativeEdgeAgent'),
  ('cb000000-0000-7000-8000-00000000000e', 'GATEWAYS', 'EDGE_GATEWAY', 'Edge gateway', 'NativeEdgeAgent'),
  ('cb000000-0000-7000-8000-00000000000f', 'ENERGY', 'SMART_METER', 'Smart meter', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000010', 'ENERGY', 'POWER_ANALYZER', 'Power analyzer', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000011', 'MACHINERY', 'MOTOR', 'Motor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000012', 'MACHINERY', 'PUMP', 'Pump', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000013', 'MACHINERY', 'COMPRESSOR', 'Compressor', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000014', 'SAFETY', 'GAS_DETECTOR', 'Gas detector', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000015', 'SAFETY', 'SMOKE_DETECTOR', 'Smoke detector', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000016', 'TRACKING', 'GPS_TRACKER', 'GPS tracker', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000017', 'TRACKING', 'RFID_READER', 'RFID reader', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-000000000018', 'AUTOMATION', 'HMI', 'HMI', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-000000000019', 'AUTOMATION', 'RTU', 'RTU', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000001a', 'AUTOMATION', 'INDUSTRIAL_ROBOT', 'Industrial robot', 'ProtocolConnectedDevice'),
  ('cb000000-0000-7000-8000-00000000001b', 'VISION', 'IP_CAMERA', 'IP camera', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-00000000001c', 'VISION', 'INDUSTRIAL_CAMERA', 'Industrial camera', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-00000000001d', 'VISION', 'BARCODE_SCANNER', 'Barcode scanner', 'ExternalAdapterDevice'),
  ('cb000000-0000-7000-8000-00000000001e', 'COMPUTING', 'INDUSTRIAL_PC', 'Industrial PC', 'NativeEdgeAgent'),
  ('cb000000-0000-7000-8000-00000000001f', 'COMPUTING', 'EMBEDDED_LINUX', 'Embedded Linux device', 'NativeEdgeAgent')
) AS v(id, category, code, name, mode)
JOIN device_categories c ON c.code = v.category
ON CONFLICT (code) DO NOTHING;

-- Devices that cannot run a model (PLC, sensor, POS, tracker) still need a device class; this one executes nothing.
INSERT INTO device_classes (id, code, name, architecture, supported_formats, min_memory_mb, supports_local_python_runtime, description) VALUES
  ('c0000000-0000-7000-8000-0000000000ff', 'NO_RUNTIME', 'Device without a model runtime', 'none', ARRAY[]::text[], 0, false,
   'For devices that are read through a protocol or an external adapter. A model for such a device runs on its gateway.')
ON CONFLICT (code) DO NOTHING;
