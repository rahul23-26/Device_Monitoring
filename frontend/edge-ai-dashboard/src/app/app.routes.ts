import { Routes } from '@angular/router';
import { requires, signedIn } from './core/auth.service';

export const routes: Routes = [
  { path: 'login', title: 'Sign in', loadComponent: () => import('./features/account/login').then((m) => m.Login) },
  { path: 'unavailable', title: 'Platform not available', loadComponent: () => import('./features/account/message-pages').then((m) => m.Unavailable) },
  {
    path: '',
    canActivate: [signedIn],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      { path: '', pathMatch: 'full', title: 'Dashboard', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/dashboard/dashboard').then((m) => m.Dashboard) },

      { path: 'models', title: 'Model registry', canActivate: [requires('models.read')], loadComponent: () => import('./features/models/model-list').then((m) => m.ModelList) },
      { path: 'models/upload', title: 'Upload and package', canActivate: [requires('models.manage')], loadComponent: () => import('./features/models/model-upload').then((m) => m.ModelUpload) },
      { path: 'models/:id', title: 'Model versions', canActivate: [requires('models.read')], loadComponent: () => import('./features/models/model-detail').then((m) => m.ModelDetail) },

      { path: 'devices', title: 'Device inventory', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-list').then((m) => m.DeviceList) },
      { path: 'devices/groups', title: 'Device groups', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-groups').then((m) => m.DeviceGroups) },
      { path: 'devices/enrolment', title: 'Enrolment', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/enrolment').then((m) => m.Enrolment) },
      { path: 'devices/add', title: 'Add device', canActivate: [requires('devices.manage')], loadComponent: () => import('./features/devices/add-device').then((m) => m.AddDevice) },
      { path: 'devices/:id', title: 'Device', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-detail').then((m) => m.DeviceDetail) },

      { path: 'deployments', title: 'Deployment campaigns', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/campaign-list').then((m) => m.CampaignList) },
      { path: 'deployments/new', title: 'New campaign', canActivate: [requires('deployments.manage')], loadComponent: () => import('./features/deployments/campaign-form').then((m) => m.CampaignForm) },
      { path: 'deployments/rollbacks', title: 'Rollback history', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/rollback-list').then((m) => m.RollbackList) },
      { path: 'deployments/:id', title: 'Rollout', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/rollout').then((m) => m.Rollout) },

      { path: 'telemetry', title: 'Edge telemetry', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/telemetry').then((m) => m.Telemetry) },
      { path: 'performance', title: 'Model performance', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/performance').then((m) => m.Performance) },
      { path: 'drift', title: 'Drift monitoring', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/drift').then((m) => m.Drift) },

      { path: 'users', title: 'Users and roles', canActivate: [requires('users.read')], loadComponent: () => import('./features/admin/users').then((m) => m.Users) },
      { path: 'audit', title: 'Audit log', canActivate: [requires('audit.read')], loadComponent: () => import('./features/admin/audit-log').then((m) => m.AuditLog) },
      { path: 'settings', title: 'System configuration', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/settings').then((m) => m.Settings) },

      { path: 'approvals', title: 'Approvals', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/approvals').then((m) => m.Approvals) },
      { path: 'reviews', title: 'Anomaly review', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/reviews').then((m) => m.Reviews) },
      { path: 'reports', title: 'Reports', loadComponent: () => import('./features/reports/reports').then((m) => m.Reports) },
      { path: 'organisations', title: 'Organisations', canActivate: [requires('users.read')], loadComponent: () => import('./features/admin/organisations').then((m) => m.Organisations) },
      { path: 'connections', title: 'Connected systems', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/webhooks').then((m) => m.Webhooks) },
      { path: 'jobs', title: 'Background jobs', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/jobs').then((m) => m.Jobs) },

      { path: 'notifications', title: 'Notifications', loadComponent: () => import('./features/account/notifications').then((m) => m.Notifications) },
      { path: 'help', title: 'Help', loadComponent: () => import('./features/account/help').then((m) => m.Help) },
      { path: 'account', title: 'My account', loadComponent: () => import('./features/account/account').then((m) => m.Account) },
      { path: 'no-access', title: 'No access', loadComponent: () => import('./features/account/message-pages').then((m) => m.NoAccess) },
      { path: '**', title: 'Page not found', loadComponent: () => import('./features/account/message-pages').then((m) => m.NotFound) },
    ],
  },
];
