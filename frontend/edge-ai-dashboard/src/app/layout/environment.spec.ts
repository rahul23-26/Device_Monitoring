import { EnvironmentDto } from '../core/api.models';
import { HINDI } from '../core/texts.hi';
import { environmentView } from './environment';

const base: EnvironmentDto = {
  mode: 'Real',
  simulationAllowed: true,
  database: { connected: true, server: 'PostgreSQL 17.5', name: 'edgeai', latencyMs: 1 },
  broker: { enabled: true, connected: true, since: '2026-12-18T05:15:24Z' },
  devices: { total: 3, online: 2, realOnline: 2, simulatedOnline: 0, unknownOnline: 0, lastHeartbeatAt: '2026-12-18T05:16:30Z' },
  serverTime: '2026-12-18T05:16:44Z',
};

describe('environment indicator', () => {
  it('shows nothing when the platform does not know the answer', () => expect(environmentView(null, true)).toBeNull());

  it('says real only when every connected device sends measured data', () => {
    expect(environmentView(base, true)).toMatchObject({ label: 'REAL ENVIRONMENT', tone: 'good' });
    expect(environmentView(base, true)?.text).toContain('2 devices connected');
  });

  it('names simulation and mixed data as a warning, never as real', () => {
    const simulated = { ...base, mode: 'Simulation' as const, devices: { ...base.devices!, realOnline: 0, simulatedOnline: 2 } };
    const mixed = { ...base, mode: 'Mixed' as const, devices: { ...base.devices!, realOnline: 1, simulatedOnline: 1 } };
    expect(environmentView(simulated, true)).toMatchObject({ label: 'SIMULATION MODE', tone: 'warning' });
    expect(environmentView(mixed, true)).toMatchObject({ label: 'REAL AND SIMULATED DATA', tone: 'warning' });
    expect(environmentView({ ...base, mode: 'Unknown' }, true)).toMatchObject({ label: 'DATA SOURCE UNKNOWN', tone: 'warning' });
  });

  it('puts a database outage before everything else', () => {
    const down: EnvironmentDto = { ...base, mode: 'Unknown', database: { connected: false }, devices: null };
    expect(environmentView(down, true)).toMatchObject({ label: 'DATABASE DISCONNECTED', tone: 'critical' });
  });

  it('says so when no device is connected or the platform is gone', () => {
    const none = { ...base, mode: 'NoDevices' as const, devices: { ...base.devices!, online: 0, realOnline: 0 } };
    expect(environmentView(none, true)).toMatchObject({ label: 'NO DEVICE CONNECTED', tone: 'neutral' });
    expect(environmentView(base, false)).toMatchObject({ label: 'PLATFORM NOT REACHABLE', tone: 'critical' });
  });

  it('has a Hindi text for every label', () => {
    const keys = new Set(Object.keys(HINDI).map((k) => k.toLowerCase()));
    const labels = ['REAL ENVIRONMENT', 'SIMULATION MODE', 'REAL AND SIMULATED DATA', 'NO DEVICE CONNECTED', 'DATA SOURCE UNKNOWN', 'DATABASE DISCONNECTED', 'PLATFORM NOT REACHABLE'];
    expect(labels.filter((l) => !keys.has(l.toLowerCase()))).toEqual([]);
  });
});
