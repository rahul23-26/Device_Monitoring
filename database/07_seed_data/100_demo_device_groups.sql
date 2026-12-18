-- Demo-only seed: device groups used by the demonstration scenario (documentation/architecture/08-demo-strategy.md).
-- Devices themselves are created by the simulated agents through enrolment, never by SQL.
INSERT INTO device_groups (id, name, description) VALUES
  ('d0000000-0000-7000-8000-000000000001', 'plant-a-line-1', 'Plant A, production line 1 (10 gateways, mixed classes)'),
  ('d0000000-0000-7000-8000-000000000002', 'plant-a-line-2', 'Plant A, production line 2 (6 gateways)'),
  ('d0000000-0000-7000-8000-000000000003', 'plant-b',        'Plant B (4 gateways)')
ON CONFLICT (name) DO UPDATE SET description = EXCLUDED.description;
