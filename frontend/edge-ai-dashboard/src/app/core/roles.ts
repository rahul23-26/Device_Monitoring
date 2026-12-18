import { words } from './format';

/** "MLEngineer" -> "ML engineer" */
export const roleName = (role: string): string => words(role.replace(/^([A-Z]{2,})(?=[A-Z][a-z])/, '$1 ')).replace(/^Ml\b/, 'ML');

/** What a permission lets a person do, in the words of the menu. */
const ABILITIES: Record<string, string> = {
  'models.read': 'See AI models', 'models.manage': 'Upload and release AI models', 'models.sign': 'Sign model packages', 'devices.read': 'See the device fleet', 'devices.manage': 'Add, configure and remove devices',
  'deployments.read': 'See deployments and rollbacks', 'deployments.manage': 'Create and control deployments', 'deployments.approve': 'Approve deployments of other people', 'deployments.rollback': 'Roll back deployments', 'telemetry.read': 'See monitoring and drift',
  'reviews.manage': 'Review anomalies', 'audit.read': 'See the audit logs', 'users.read': 'See users and roles', 'users.manage': 'Manage users', 'roles.manage': 'Manage roles', 'system.manage': 'Change settings and keys',
};

export const ability = (permission: string): string => ABILITIES[permission] ?? words(permission);
