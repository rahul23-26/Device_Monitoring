import { AuditLogDto } from '../../core/api.models';
import { words } from '../../core/format';

/** Parts of the platform, by the first word of the recorded action. */
export const AREAS = [
  { value: 'auth.', label: 'Sign-in' },
  { value: 'model.', label: 'Models' },
  { value: 'device.', label: 'Devices' },
  { value: 'deployment.', label: 'Deployments' },
  { value: 'approval.', label: 'Approvals' },
  { value: 'review.', label: 'Anomaly review' },
  { value: 'document.', label: 'Documents' },
  { value: 'user.', label: 'Users' },
  { value: 'role.', label: 'Roles' },
  { value: 'system.', label: 'Settings' },
  { value: 'connector.', label: 'Integrations' },
  { value: 'assistant.', label: 'AI assistant' },
];

const ACTIONS: Record<string, string> = {
  'auth.login': 'Signed in', 'auth.logout': 'Signed out', 'auth.refresh': 'Session extended', 'auth.password.change': 'Changed the password', 'auth.change_password': 'Changed the password',
  'model.create': 'Created a model', 'model.update': 'Changed a model', 'model.version.upload': 'Uploaded a model version', 'model.version.update': 'Changed a model version', 'model.package': 'Built a package', 'model.sign': 'Signed a package',
  'model.verify': 'Verified a signature', 'model.version.release': 'Released a model version', 'model.version.deprecate': 'Retired a model version', 'model.version.revoke': 'Withdrew a model version', 'model.evaluate': 'Tested a model version', 'model.download': 'Downloaded a package',
  'device.register': 'Device joined the fleet', 'device.update': 'Changed a device', 'device.decommission': 'Removed a device', 'device.status.set': 'Changed maintenance', 'device.configuration.push': 'Sent a configuration to a device',
  'device.certificate.renew': 'Device certificate renewed', 'device.certificate.revoke': 'Revoked a device certificate', 'device.enrollment_token.create': 'Created an access key', 'device.enrollment_token.revoke': 'Revoked an access key',
  'device.group.create': 'Created a device group', 'device.group.update': 'Changed a device group', 'device.group.delete': 'Deleted a device group', 'device.group.add_devices': 'Added devices to a group', 'device.group.remove_device': 'Removed a device from a group',
  'deployment.create': 'Created a deployment', 'deployment.update': 'Changed a deployment', 'deployment.start': 'Started a deployment', 'deployment.promote': 'Sent a deployment to all devices', 'deployment.pause': 'Paused a deployment', 'deployment.resume': 'Resumed a deployment',
  'deployment.cancel': 'Cancelled a deployment', 'deployment.rollback': 'Rolled back a deployment', 'deployment.target.retry': 'Sent an update again',
  'approval.request': 'Asked for approval', 'approval.approve': 'Approved a deployment', 'approval.reject': 'Rejected a deployment', 'approval.withdraw': 'Withdrew an approval request', 'approval.decide': 'Decided on a deployment',
  'review.decide': 'Judged an anomaly', 'document.upload': 'Added a document', 'document.delete': 'Deleted a document', 'user.create': 'Created a user', 'user.update': 'Changed a user', 'role.create': 'Created a role',
  'system.config.update': 'Changed a setting', 'signing.key.rotate': 'Created a new signing key', 'report.export': 'Downloaded a report', 'assistant.ask': 'Asked the AI assistant',
  'organisation.create': 'Created an organisation', 'organisation.update': 'Changed an organisation', 'organisation.assign_groups': 'Moved device groups to an organisation',
  'connector.create': 'Created an integration', 'connector.update': 'Changed an integration', 'connector.delete': 'Deleted an integration', 'connector.test': 'Tested an integration', 'connector.show_secret': 'Viewed an integration key',
  // device registry, projects and the error center
  'device.profile_update': 'Changed the description of a device', 'device.relationship_add': 'Linked a device to a gateway or parent', 'device.relationship_remove': 'Removed the link of a device', 'device.capability_set': 'Entered a capability of a device',
  'device.capability_remove': 'Removed a capability of a device', 'device.discover': 'Ran discovery on a device', 'device.adapter_configure': 'Changed the connection of a device', 'device.adapter_remove': 'Removed the connection of a device',
  'device.adapter_test': 'Tested the connection of a device', 'device.input_mapping_save': 'Changed a mapping to a model input', 'device.input_mapping_remove': 'Removed a mapping to a model input', 'device_category.create': 'Created a device category',
  'device_category.update': 'Changed a device category', 'device_type.create': 'Created a device type', 'device_type.update': 'Changed a device type', 'manufacturer.create': 'Created a manufacturer',
  'manufacturer.update': 'Changed a manufacturer', 'project.create': 'Created a project', 'project.update': 'Changed a project', 'project.device_add': 'Added a device to a project',
  'project.device_remove': 'Removed a device from a project', 'error.resolution': 'Changed the state of an error',
};

export const actionText = (action: string): string => ACTIONS[action] ?? words(action);

const OBJECTS: Record<string, { name: string; page?: string }> = {
  User: { name: 'User' }, Role: { name: 'Role' }, Model: { name: 'Model', page: '/models' }, ModelVersion: { name: 'Model version' }, Device: { name: 'Device', page: '/devices' }, DeviceGroup: { name: 'Device group' },
  DeploymentCampaign: { name: 'Deployment', page: '/deployments' }, Project: { name: 'Project' }, DeviceType: { name: 'Device type' }, DeviceCategory: { name: 'Device category' }, Manufacturer: { name: 'Manufacturer' }, SystemConfiguration: { name: 'Setting' }, EnrollmentToken: { name: 'Access key' }, WebhookConnector: { name: 'Integration' },
};

export const objectText = (type: string | null | undefined): string => (type ? (OBJECTS[type]?.name ?? words(type)) : '');

/** The page of the object an entry is about, where one exists. */
export const objectPage = (type: string | null | undefined, id: string | null | undefined): string | null => {
  const page = type ? OBJECTS[type]?.page : undefined;
  return page && id ? `${page}/${id}` : null;
};

/** Details of an entry as names and values. Nested values are joined, so that no raw data format reaches the reader. */
export function facts(details: string | null | undefined): [string, string][] {
  if (!details) return [];
  let value: unknown;
  try {
    value = JSON.parse(details);
  } catch {
    return [['Note', details]];
  }
  if (typeof value !== 'object' || value === null) return [['Note', String(value)]];
  const text = (v: unknown): string => (Array.isArray(v) ? v.map(text).join(', ') : typeof v === 'object' && v !== null ? Object.entries(v).map(([k, x]) => `${words(k)}: ${text(x)}`).join(', ') : typeof v === 'boolean' ? (v ? 'Yes' : 'No') : String(v));
  return Object.entries(value).filter(([, v]) => v !== null && v !== '').map(([k, v]) => [words(k), text(v)]);
}

export interface AuditRow {
  /** The newest of the entries. */
  entry: AuditLogDto;
  times: number;
}

/** The same action by the same person several times in a row becomes one row with a count. Entries arrive newest first. */
export function foldRepeats(entries: AuditLogDto[]): AuditRow[] {
  const key = (a: AuditLogDto) => [a.username, a.deviceId, a.action, a.outcome, a.entityId].join('|');
  const rows: AuditRow[] = [];
  for (const entry of entries) {
    const last = rows.at(-1);
    if (last && key(last.entry) === key(entry)) last.times++;
    else rows.push({ entry, times: 1 });
  }
  return rows;
}
