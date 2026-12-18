-- Seed: permissions, system roles and role-permission grants.
-- Idempotent: safe to run repeatedly. Fixed UUIDs so environments stay consistent.
-- Admin user is NOT created here: EdgeAI.API bootstraps it at first start from the
-- Bootstrap:AdminPassword setting (from Vault / environment), so no hash lives in source.

INSERT INTO permissions (id, code, description) VALUES
  ('a0000000-0000-7000-8000-000000000001', 'users.read',          'View users and roles'),
  ('a0000000-0000-7000-8000-000000000002', 'users.manage',        'Create, update, deactivate users and assign roles'),
  ('a0000000-0000-7000-8000-000000000003', 'roles.manage',        'Create roles and change permission sets'),
  ('a0000000-0000-7000-8000-000000000004', 'models.read',         'View model registry, versions, packages and signatures'),
  ('a0000000-0000-7000-8000-000000000005', 'models.manage',       'Upload, package, release and deprecate models'),
  ('a0000000-0000-7000-8000-000000000006', 'models.sign',         'Digitally sign model packages'),
  ('a0000000-0000-7000-8000-000000000007', 'devices.read',        'View device inventory, groups, classes and health'),
  ('a0000000-0000-7000-8000-000000000008', 'devices.manage',      'Register, configure, group and decommission devices; manage certificates'),
  ('a0000000-0000-7000-8000-000000000009', 'deployments.read',    'View campaigns, targets, history and rollbacks'),
  ('a0000000-0000-7000-8000-00000000000a', 'deployments.manage',  'Create, start, pause, promote and cancel campaigns'),
  ('a0000000-0000-7000-8000-00000000000b', 'deployments.rollback','Trigger manual rollback'),
  ('a0000000-0000-7000-8000-00000000000c', 'telemetry.read',      'View telemetry, dashboards, drift and alerts'),
  ('a0000000-0000-7000-8000-00000000000d', 'audit.read',          'View audit logs'),
  ('a0000000-0000-7000-8000-00000000000e', 'system.manage',       'Change system configuration, signing keys and CA settings'),
  ('a0000000-0000-7000-8000-00000000000f', 'deployments.approve', 'Approve or reject a rollout that someone else prepared'),
  ('a0000000-0000-7000-8000-000000000010', 'reviews.manage',      'Judge anomalies reported by the models')
ON CONFLICT (code) DO UPDATE SET description = EXCLUDED.description;

INSERT INTO roles (id, name, description, is_system) VALUES
  ('b0000000-0000-7000-8000-000000000001', 'Administrator', 'Full access to every module', true),
  ('b0000000-0000-7000-8000-000000000002', 'MLEngineer',    'Manages and signs models; reads devices, deployments and telemetry', true),
  ('b0000000-0000-7000-8000-000000000003', 'FleetOperator', 'Manages devices and deployment campaigns; reads models and telemetry', true),
  ('b0000000-0000-7000-8000-000000000004', 'Viewer',        'Read-only access', true),
  ('b0000000-0000-7000-8000-000000000005', 'ReleaseApprover', 'Approves or rejects rollouts; reads everything needed to decide', true)
ON CONFLICT (name) DO UPDATE SET description = EXCLUDED.description, is_system = EXCLUDED.is_system;

-- Administrator: everything
INSERT INTO role_permissions (role_id, permission_id)
SELECT 'b0000000-0000-7000-8000-000000000001', p.id FROM permissions p
ON CONFLICT DO NOTHING;

-- MLEngineer
INSERT INTO role_permissions (role_id, permission_id)
SELECT 'b0000000-0000-7000-8000-000000000002', p.id FROM permissions p
WHERE p.code IN ('models.read','models.manage','models.sign','devices.read','deployments.read','telemetry.read','reviews.manage')
ON CONFLICT DO NOTHING;

-- FleetOperator
INSERT INTO role_permissions (role_id, permission_id)
SELECT 'b0000000-0000-7000-8000-000000000003', p.id FROM permissions p
WHERE p.code IN ('models.read','devices.read','devices.manage','deployments.read','deployments.manage','deployments.rollback','telemetry.read','reviews.manage')
ON CONFLICT DO NOTHING;

-- ReleaseApprover: decides, never prepares
INSERT INTO role_permissions (role_id, permission_id)
SELECT 'b0000000-0000-7000-8000-000000000005', p.id FROM permissions p
WHERE p.code IN ('models.read','devices.read','deployments.read','deployments.approve','deployments.rollback','telemetry.read','audit.read')
ON CONFLICT DO NOTHING;

-- Viewer: every *.read
INSERT INTO role_permissions (role_id, permission_id)
SELECT 'b0000000-0000-7000-8000-000000000004', p.id FROM permissions p
WHERE p.code LIKE '%.read'
ON CONFLICT DO NOTHING;
