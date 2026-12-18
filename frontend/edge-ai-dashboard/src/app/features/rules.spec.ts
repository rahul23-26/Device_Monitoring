import { AuditLogDto, CampaignDto, DashboardDto, DriftMetricDto, HealthSnapshotDto } from '../core/api.models';
import { ability, roleName } from '../core/roles';
import { healthChecks } from '../core/system-health.service';
import { facts, foldRepeats } from './admin/audit-texts';
import { settingValue } from './admin/setting-texts';
import { activeKinds } from './demo/demo';
import { canaryChecks } from './deployments/canary-checks';
import { requestOf } from './deployments/decisions';
import { outcome, stagesOf } from './deployments/stages';
import { NO_SIMULATION } from './devices/device-detail';
import { nextVersion } from './models/model-upload';
import { proofs } from './models/proofs';
import { groupDrift, rangeOf } from './monitoring/drift';

const START = '2026-12-17T10:00:00Z';
const campaign = (values: Partial<CampaignDto>) =>
  ({
    status: 'Draft', canaryPercent: 10, healthWindowSeconds: 60, minInferenceSamples: 10, maxErrorRate: 0.05, maxP95LatencyMs: 500, approvalRequired: false, groups: [], targetsTotal: 10,
    waves: [{ wave: 'Canary', total: 1, byStatus: { Pending: 1 } }, { wave: 'Full', total: 9, byStatus: { Pending: 9 } }], ...values,
  }) as unknown as CampaignDto;
const health = (values: Partial<HealthSnapshotDto>) =>
  ({ verdict: 'Undecided', elapsedSeconds: 20, targetsTotal: 1, targetsHealthy: 1, targetsFailed: 0, inferenceCount: 4, errorRate: 0, p95LatencyMs: 3, reason: '', ...values }) as HealthSnapshotDto;

describe('deployment stages', () => {
  const states = (c: Partial<CampaignDto>) => stagesOf(campaign(c)).map((s) => s.state);

  it('waits for the approval before anything else', () => expect(states({ approvalRequired: true })[0]).toBe('paused'));

  it('shows the canary, then the health check, then all devices', () => {
    expect(states({ status: 'Canary', startedAt: START })).toEqual(['done', 'active', 'waiting', 'waiting', 'waiting']);
    const installed = { waves: [{ wave: 'Canary', total: 1, byStatus: { Healthy: 1 } }, { wave: 'Full', total: 9, byStatus: { Pending: 9 } }] } as unknown as Partial<CampaignDto>;
    expect(states({ status: 'Canary', startedAt: START, ...installed })).toEqual(['done', 'done', 'active', 'waiting', 'waiting']);
    expect(states({ status: 'InProgress', startedAt: START, canaryPassedAt: START, ...installed })).toEqual(['done', 'done', 'done', 'active', 'waiting']);
  });

  it('marks what a rollback undid and what was never reached', () => {
    const c = campaign({
      status: 'RolledBack', startedAt: START, completedAt: START, failureReason: 'Anomaly rate 100 % exceeds limit 50 %.',
      waves: [{ wave: 'Canary', total: 1, byStatus: { RolledBack: 1 } }, { wave: 'Full', total: 9, byStatus: { Skipped: 9 } }],
    } as unknown as Partial<CampaignDto>);
    expect(stagesOf(c).map((s) => [s.name, s.state])).toEqual([['Prepared', 'done'], ['10% Canary', 'undone'], ['Health Check', 'failed'], ['100% Rollout', 'waiting'], ['Rolled Back', 'undone']]);
    expect(outcome(c).map((s) => [s.name, s.value])).toEqual([['Successful', 0], ['Failed', 0], ['Restored', 1], ['Skipped', 9]]);
  });
});

describe('health check of the canary devices', () => {
  const state = (h: Partial<HealthSnapshotDto>) => Object.fromEntries(canaryChecks(campaign({}), health(h)).map((c) => [c.name, c.state]));

  it('judges a limit at once and waits for the rest', () => {
    expect(state({})).toEqual({ 'Devices healthy': 'Pass', 'Inference error rate': 'Pass', 'Response time (95th percentile)': 'Pass', 'Inferences observed': 'Undecided', 'Time observed': 'Undecided' });
    expect(state({ errorRate: 0.2 })['Inference error rate']).toBe('Fail');
  });

  it('names the check that the platform reports only as text', () => {
    const [first] = canaryChecks(campaign({}), health({ verdict: 'Fail', inferenceCount: 91, reason: 'Anomaly rate 100 % exceeds limit 50 %.' }));
    expect(first).toEqual({ name: 'Anomaly rate', measured: '100%', limit: '≤ 50%', state: 'Fail' });
  });

  it('does not call a check failed that had no time to finish', () => expect(state({ verdict: 'Fail', errorRate: 0.2 })['Time observed']).toBe('Skipped'));
});

describe('system health', () => {
  const dashboard = (kpis: object, more: object = {}) => ({ kpis: { offlineDevices: 0, totalDevices: 10, modelErrorRate: 0, ...kpis }, devicesByHealth: {}, activeDriftAlerts: 0, ...more }) as unknown as DashboardDto;
  const levels = (d: DashboardDto | null, reachable = true) => healthChecks(d, reachable).map((c) => c.level);

  it('shows only the database while it is not reachable, not the last figures', () => {
    expect(healthChecks(null, true, false)).toEqual([{ name: 'Database', level: 'critical', text: 'Not reachable. Nothing can be read or saved.', link: '/' }]);
    expect(healthChecks(null, true, true).map((c) => c.name)).toEqual(['Platform']);
    expect(healthChecks(null, false, false).map((c) => c.name)).toEqual(['Platform']);
  });

  it('is good when nothing needs attention', () => expect(levels(dashboard({}))).toEqual(['good', 'good', 'good', 'good']));
  it('warns about offline devices and drift, and alarms about unhealthy devices and many errors', () => {
    expect(levels(dashboard({ offlineDevices: 1 }, { activeDriftAlerts: 2 }))).toEqual(['good', 'warning', 'good', 'warning']);
    expect(levels(dashboard({ modelErrorRate: 0.2 }, { devicesByHealth: { Unhealthy: 1 } }))).toEqual(['good', 'critical', 'critical', 'good']);
  });
  it('says only that the platform is not reachable when it is not', () => expect(levels(dashboard({}), false)).toEqual(['critical']));
});

describe('drift', () => {
  const metric = (values: Partial<DriftMetricDto>) => ({ modelVersionId: 'v1', modelName: 'Pump', version: '1.0.0', featureName: 'rpm', psi: 0.01, level: 'None', computedAt: START, baselineMean: 10, baselineStd: 2, observedMean: 14, observedStd: 1, ...values }) as DriftMetricDto;

  it('takes the level from the fleet, not from one device, and puts the worst input first', () => {
    const [v] = groupDrift([metric({}), metric({ featureName: 'torque', psi: 0.2, level: 'Warning' }), metric({ deviceId: 'd1', psi: 3, level: 'Critical' })]);
    expect([v.level, v.features.map((f) => f.featureName), v.devices.length]).toEqual(['Warning', ['torque', 'rpm'], 1]);
  });

  it('measures the current range in deviations of the training data', () => expect(rangeOf(metric({}))).toEqual({ from: 1, to: 3, mean: 2 }));
});

describe('plain words for records and settings', () => {
  const entry = (id: number, action: string) => ({ id, action, username: 'admin', outcome: 'Success' }) as unknown as AuditLogDto;

  it('folds repeated entries and keeps the newest', () => {
    expect(foldRepeats([entry(5, 'auth.login'), entry(4, 'auth.refresh'), entry(3, 'auth.refresh'), entry(2, 'auth.login')]).map((r) => [r.entry.id, r.times])).toEqual([[5, 1], [4, 2], [2, 1]]);
  });

  it('shows details as names and values', () => {
    expect(facts('{"deviceCount":3,"autoRollback":true,"groups":["a","b"],"comment":null}')).toEqual([['Device count', '3'], ['Auto rollback', 'Yes'], ['Groups', 'a, b']]);
    expect(facts('no data format')).toEqual([['Note', 'no data format']]);
    expect(facts(null)).toEqual([]);
  });

  it('gives a setting its unit', () => {
    const show = (key: string, value: string, valueType = 'Integer') => settingValue({ key, value, valueType } as Parameters<typeof settingValue>[0]);
    expect([show('a.window_seconds', '60'), show('a.keep_days', '1'), show('a.max_error_rate', '0.05', 'Decimal'), show('a.canary_percent', '10'), show('a.on', 'true', 'Boolean'), show('a.types', '["onnx","tflite"]', 'Json')]).toEqual(['60 seconds', '1 day', '5%', '10%', 'On', 'onnx, tflite']);
  });

  it('separates the name of a request from its plan', () => {
    expect(requestOf('Pump: new campaign: pump-model 1.2.0 to 10 device(s) in plant; first 10%')).toEqual({ name: 'Pump: new campaign', plan: 'pump-model 1.2.0 to 10 devices in plant; first 10%' });
  });

  it('names roles and permissions', () => expect([roleName('MLEngineer'), roleName('FleetOperator'), ability('models.sign'), ability('new.one')]).toEqual(['ML engineer', 'Fleet operator', 'Sign model packages', 'New one']));
});

describe('model versions and demo situations', () => {
  it('proposes the next version', () => expect([nextVersion('1.2.3'), nextVersion('2.9.0-beta'), nextVersion(null)]).toEqual(['1.3.0', '2.10.0', '1.0.0']));
  it('sums up the checks of a package in plain words', () => {
    const check = (name: string, passed = true, detail = 'ok') => ({ name, passed, detail });
    expect(proofs([check('package-sha256'), check('manifest'), check('signature'), check('file:model.onnx'), check('file:samples/a.json'), check('extra-files'), check('manifest-version-id')]).map((p) => p.text))
      .toEqual(['The package is complete', 'The signature is genuine', 'The package description is unchanged', 'All files are unchanged', 'No unknown files']);
    expect(proofs([check('file:model.onnx', false, 'SHA-256 mismatch.'), check('file:a.json')])).toEqual([{ text: 'A file was changed or is missing', passed: false, detail: 'SHA-256 mismatch.' }]);
  });

  it('reads what is switched on at a device', () => {
    expect(activeKinds(NO_SIMULATION)).toEqual([]);
    expect(activeKinds({ ...NO_SIMULATION, disconnected: true, featureDrift: 2 })).toEqual(['offline', 'drift']);
    expect(activeKinds(null)).toEqual([]);
  });
});
