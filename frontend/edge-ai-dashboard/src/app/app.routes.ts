import { Routes } from '@angular/router';
import { requires, signedIn } from './core/auth.service';

export const routes: Routes = [
  { path: 'login', title: 'Sign In', loadComponent: () => import('./features/account/login').then((m) => m.Login) },
  { path: 'unavailable', title: 'Platform Not Available', loadComponent: () => import('./features/account/message-pages').then((m) => m.Unavailable) },
  {
    path: '',
    canActivate: [signedIn],
    loadComponent: () => import('./layout/shell').then((m) => m.Shell),
    children: [
      { path: '', pathMatch: 'full', title: 'Overview', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/dashboard/dashboard').then((m) => m.Dashboard) },

      { path: 'models', title: 'Model Registry', canActivate: [requires('models.read')], loadComponent: () => import('./features/models/model-list').then((m) => m.ModelList) },
      { path: 'models/upload', title: 'Model Packaging', canActivate: [requires('models.manage')], loadComponent: () => import('./features/models/model-upload').then((m) => m.ModelUpload) },
      { path: 'training', title: 'Automatic Training', canActivate: [requires('models.read')], loadComponent: () => import('./features/training/training').then((m) => m.Training) },
      { path: 'models/:id', title: 'Model', canActivate: [requires('models.read')], loadComponent: () => import('./features/models/model-detail').then((m) => m.ModelDetail) },

      { path: 'devices', title: 'Device Fleet', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-list').then((m) => m.DeviceList) },
      { path: 'devices/groups', title: 'Device Groups', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-groups').then((m) => m.DeviceGroups) },
      { path: 'devices/add', title: 'Add Device', canActivate: [requires('devices.manage')], loadComponent: () => import('./features/devices/add-device').then((m) => m.AddDevice) },
      { path: 'devices/enrolment', title: 'Access Keys', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/enrolment').then((m) => m.Enrolment) },
      { path: 'devices/:id', title: 'Device', canActivate: [requires('devices.read')], loadComponent: () => import('./features/devices/device-detail').then((m) => m.DeviceDetail) },

      { path: 'registry', title: 'Device Registry', canActivate: [requires('devices.read')], loadComponent: () => import('./features/registry/registry-list').then((m) => m.RegistryList) },
      { path: 'registry/register', title: 'Register Device', canActivate: [requires('devices.manage')], loadComponent: () => import('./features/registry/register-device').then((m) => m.RegisterDevice) },
      { path: 'registry/categories', title: 'Categories & Types', canActivate: [requires('devices.read')], loadComponent: () => import('./features/registry/taxonomy').then((m) => m.Taxonomy) },
      { path: 'registry/adapters', title: 'Protocols & Adapters', canActivate: [requires('devices.read')], loadComponent: () => import('./features/registry/adapters').then((m) => m.Adapters) },
      { path: 'registry/:id', title: 'Device', canActivate: [requires('devices.read')], loadComponent: () => import('./features/registry/registry-detail').then((m) => m.RegistryDetail) },
      { path: 'projects', title: 'Projects', canActivate: [requires('devices.read')], loadComponent: () => import('./features/registry/projects').then((m) => m.Projects) },
      { path: 'compatibility', title: 'Compatibility Checker', canActivate: [requires('models.read')], loadComponent: () => import('./features/registry/compatibility').then((m) => m.Compatibility) },
      { path: 'errors', title: 'Error Center', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/registry/error-center').then((m) => m.ErrorCenter) },

      { path: 'deployments', title: 'Deployment Manager', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/campaign-list').then((m) => m.CampaignList) },
      { path: 'deployments/new', title: 'Create Deployment', canActivate: [requires('deployments.manage')], loadComponent: () => import('./features/deployments/campaign-form').then((m) => m.CampaignForm) },
      { path: 'deployments/rollbacks', title: 'Rollback History', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/rollback-list').then((m) => m.RollbackList) },
      { path: 'deployments/:id', title: 'Deployment', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/rollout').then((m) => m.Rollout) },

      { path: 'rollouts', title: 'Rollout Monitoring', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/rollouts').then((m) => m.Rollouts) },

      { path: 'telemetry', title: 'Inference Monitoring', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/telemetry').then((m) => m.Telemetry) },
      { path: 'performance', title: 'Model Performance', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/performance').then((m) => m.Performance) },
      { path: 'drift', title: 'Drift Detection', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/drift').then((m) => m.Drift) },

      { path: 'users', title: 'Users & Roles', canActivate: [requires('users.read')], loadComponent: () => import('./features/admin/users').then((m) => m.Users) },
      { path: 'audit', title: 'Audit Logs', canActivate: [requires('audit.read')], loadComponent: () => import('./features/admin/audit-log').then((m) => m.AuditLog) },
      { path: 'settings', title: 'Settings', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/settings').then((m) => m.Settings) },

      { path: 'approvals', title: 'Approvals', canActivate: [requires('deployments.read')], loadComponent: () => import('./features/deployments/approvals').then((m) => m.Approvals) },
      { path: 'reviews', title: 'Anomaly Review', canActivate: [requires('telemetry.read')], loadComponent: () => import('./features/monitoring/reviews').then((m) => m.Reviews) },
      { path: 'reports', title: 'Reports', loadComponent: () => import('./features/reports/reports').then((m) => m.Reports) },
      { path: 'organisations', title: 'Organisations', canActivate: [requires('users.read')], loadComponent: () => import('./features/admin/organisations').then((m) => m.Organisations) },
      { path: 'connections', title: 'Integrations', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/webhooks').then((m) => m.Webhooks) },
      { path: 'jobs', title: 'Background Jobs', canActivate: [requires('system.manage')], loadComponent: () => import('./features/admin/jobs').then((m) => m.Jobs) },

      { path: 'demo', title: 'Demo Control Center', canActivate: [requires('devices.manage')], loadComponent: () => import('./features/demo/demo').then((m) => m.Demo) },

      { path: 'notifications', title: 'Notifications', loadComponent: () => import('./features/account/notifications').then((m) => m.Notifications) },
      { path: 'help', title: 'Help', loadComponent: () => import('./features/account/help').then((m) => m.Help) },
      { path: 'account', title: 'My Account', loadComponent: () => import('./features/account/account').then((m) => m.Account) },
      { path: 'no-access', title: 'No Access', loadComponent: () => import('./features/account/message-pages').then((m) => m.NoAccess) },
      { path: '**', title: 'Page Not Found', loadComponent: () => import('./features/account/message-pages').then((m) => m.NotFound) },
    ],
  },
];
