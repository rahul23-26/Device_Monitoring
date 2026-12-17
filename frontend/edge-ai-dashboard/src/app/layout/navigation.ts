import { Feature } from '../core/features.service';

export interface NavItem {
  label: string;
  link: string;
  icon: string;
  permission?: string;
  exact?: boolean;
  feature?: Feature;
}

export interface NavSection {
  title: string;
  items: NavItem[];
}

/** The menu. Items are shown only with the permission and, where set, the feature. */
export const NAVIGATION: NavSection[] = [
  { title: 'Overview', items: [{ label: 'Dashboard', link: '/', icon: 'dashboard', permission: 'telemetry.read', exact: true }] },
  {
    title: 'Models',
    items: [
      { label: 'Model registry', link: '/models', icon: 'box', permission: 'models.read', exact: true },
      { label: 'Upload and package', link: '/models/upload', icon: 'upload', permission: 'models.manage' },
    ],
  },
  {
    title: 'Devices',
    items: [
      { label: 'Device inventory', link: '/devices', icon: 'cpu', permission: 'devices.read', exact: true },
      { label: 'Device groups', link: '/devices/groups', icon: 'layers', permission: 'devices.read' },
      { label: 'Enrolment', link: '/devices/enrolment', icon: 'key', permission: 'devices.read' },
    ],
  },
  {
    title: 'Deployments',
    items: [
      { label: 'Campaigns', link: '/deployments', icon: 'rocket', permission: 'deployments.read', exact: true },
      { label: 'Approvals', link: '/approvals', icon: 'check-square', permission: 'deployments.read', feature: 'approval' },
      { label: 'Rollback history', link: '/deployments/rollbacks', icon: 'undo', permission: 'deployments.read' },
    ],
  },
  {
    title: 'Monitoring',
    items: [
      { label: 'Edge telemetry', link: '/telemetry', icon: 'activity', permission: 'telemetry.read' },
      { label: 'Model performance', link: '/performance', icon: 'bar-chart', permission: 'telemetry.read' },
      { label: 'Drift monitoring', link: '/drift', icon: 'trending-up', permission: 'telemetry.read' },
      { label: 'Anomaly review', link: '/reviews', icon: 'eye', permission: 'telemetry.read', feature: 'anomaly_review' },
      { label: 'Reports', link: '/reports', icon: 'file-text', feature: 'reports' },
    ],
  },
  {
    title: 'Administration',
    items: [
      { label: 'Users and roles', link: '/users', icon: 'users', permission: 'users.read' },
      { label: 'Organisations', link: '/organisations', icon: 'building', permission: 'users.read' },
      { label: 'Audit log', link: '/audit', icon: 'list', permission: 'audit.read' },
      { label: 'System configuration', link: '/settings', icon: 'settings', permission: 'system.manage' },
      { label: 'Connected systems', link: '/connections', icon: 'link', permission: 'system.manage', feature: 'webhooks' },
      { label: 'Background jobs', link: '/jobs', icon: 'clock', permission: 'system.manage' },
    ],
  },
];

/** The section and item of the menu that a page belongs to: the longest link that starts the path. */
export function locate(path: string): { section: NavSection; item: NavItem } | null {
  let best: { section: NavSection; item: NavItem } | null = null;
  for (const section of NAVIGATION) {
    for (const item of section.items) {
      const match = item.link === '/' ? path === '/' : path === item.link || path.startsWith(item.link + '/');
      if (match && (!best || item.link.length > best.item.link.length)) {
        best = { section, item };
      }
    }
  }
  return best;
}

/** "Platform Administrator" -> "PA" */
export function initials(name: string): string {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]!.toUpperCase()).join('') || '?';
}
