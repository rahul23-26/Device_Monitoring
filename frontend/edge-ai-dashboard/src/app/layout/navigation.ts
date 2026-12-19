import { Feature } from '../core/features.service';

export interface NavItem {
  label: string;
  link: string;
  icon: string;
  permission?: string;
  exact?: boolean;
  feature?: Feature;
  /** Page this one belongs to. It is then a tab of that page, and stands in the menu only for people who cannot open the other. */
  parent?: string;
  /** Name of the tab, where it differs from the name in the menu. */
  tab?: string;
}

export interface NavSection {
  title: string;
  items: NavItem[];
}

/** The menu. Items are shown only with the permission and, where set, the feature. */
export const NAVIGATION: NavSection[] = [
  { title: '', items: [{ label: 'Overview', link: '/', icon: 'overview', permission: 'telemetry.read', exact: true }] },
  {
    title: 'Models',
    items: [
      { label: 'Model Registry', link: '/models', icon: 'box', permission: 'models.read', exact: true },
      { label: 'Model Packaging', link: '/models/upload', icon: 'package', permission: 'models.manage' },
      { label: 'Automatic Training', link: '/training', icon: 'refresh', permission: 'models.read' },
      { label: 'Compatibility Checker', link: '/compatibility', icon: 'check-square', permission: 'models.read' },
    ],
  },
  {
    title: 'Devices',
    items: [
      { label: 'Device Fleet', link: '/devices', icon: 'cpu', permission: 'devices.read', exact: true },
      { label: 'Device Groups', link: '/devices/groups', icon: 'layers', permission: 'devices.read' },
      { label: 'Add Device', link: '/devices/add', icon: 'plus', permission: 'devices.manage', parent: '/devices' },
      { label: 'Access Keys', link: '/devices/enrolment', icon: 'key', permission: 'devices.read', parent: '/devices' },
      { label: 'Device Registry', link: '/registry', icon: 'server', permission: 'devices.read', exact: true, tab: 'All Devices' },
      { label: 'Categories & Types', link: '/registry/categories', icon: 'tag', permission: 'devices.read', parent: '/registry' },
      { label: 'Protocols & Adapters', link: '/registry/adapters', icon: 'link', permission: 'devices.read', parent: '/registry' },
      { label: 'Projects', link: '/projects', icon: 'grid', permission: 'devices.read' },
    ],
  },
  {
    title: 'Deployments',
    items: [
      { label: 'Deployment Manager', link: '/deployments', icon: 'rocket', permission: 'deployments.read', exact: true },
      { label: 'Rollout Monitoring', link: '/rollouts', icon: 'radio', permission: 'deployments.read' },
      { label: 'Approvals', link: '/approvals', icon: 'check-square', permission: 'deployments.read', feature: 'approval' },
      { label: 'Rollback History', link: '/deployments/rollbacks', icon: 'history', permission: 'deployments.read' },
    ],
  },
  {
    title: 'Monitoring',
    items: [
      { label: 'Inference Monitoring', link: '/telemetry', icon: 'activity', permission: 'telemetry.read', tab: 'Live Activity' },
      { label: 'Model Performance', link: '/performance', icon: 'bar-chart', permission: 'telemetry.read', parent: '/telemetry' },
      { label: 'Drift Detection', link: '/drift', icon: 'waves', permission: 'telemetry.read' },
      { label: 'Error Center', link: '/errors', icon: 'alert-circle', permission: 'telemetry.read' },
      { label: 'Anomaly Review', link: '/reviews', icon: 'eye', permission: 'telemetry.read', feature: 'anomaly_review' },
      { label: 'Reports', link: '/reports', icon: 'file-text', feature: 'reports' },
    ],
  },
  {
    title: 'Administration',
    items: [
      { label: 'Audit Logs', link: '/audit', icon: 'logs', permission: 'audit.read' },
      { label: 'Users & Roles', link: '/users', icon: 'users', permission: 'users.read' },
      { label: 'Settings', link: '/settings', icon: 'settings', permission: 'system.manage', tab: 'Configuration' },
      { label: 'Organisations', link: '/organisations', icon: 'building', permission: 'users.read', parent: '/settings' },
      { label: 'Integrations', link: '/connections', icon: 'link', permission: 'system.manage', feature: 'webhooks', parent: '/settings' },
      { label: 'Background Jobs', link: '/jobs', icon: 'clock', permission: 'system.manage', parent: '/settings' },
      { label: 'Demo Control Center', link: '/demo', icon: 'sliders', permission: 'devices.manage' },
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
