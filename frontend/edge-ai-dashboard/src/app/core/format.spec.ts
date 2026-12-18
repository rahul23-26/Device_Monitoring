import { TestBed } from '@angular/core/testing';
import { ticks } from '../shared/charts';
import { connectivity, finished, latency, problems } from '../shared/telemetry';
import { InferencePointDto, ResourcePointDto } from './api.models';
import { AsPipe, bytes, duration, fixed, label, plain, relative, sensor, words } from './format';

describe('format', () => {
  it('shows durations in the two largest units', () => {
    expect([0.097, 3.25, 42, 125, 7260, 100_800].map(duration)).toEqual(['97 ms', '3.3 s', '42 s', '2 min 5 s', '2 h 1 min', '1 d 4 h']);
  });

  it('scales bytes', () => {
    expect([512, 1536, 427_000, 5_100_000].map(bytes)).toEqual(['512 B', '1.5 KB', '417 KB', '4.9 MB']);
  });

  it('never shows a negative zero', () => {
    expect(fixed(-0.0004, 3)).toBe('0.000');
    expect(fixed(-0.0016, 3)).toBe('-0.002');
  });

  it('turns codes into words', () => {
    expect(words('RolledBack')).toBe('Rolled back');
    expect(words('campaign.canary_started')).toBe('Campaign canary started');
  });

  it('names model inputs', () => {
    expect(['vib_kurtosis', 'bearing_temp', 'rpm', 'noise_db'].map(sensor)).toEqual(['Vibration kurtosis', 'Bearing temperature', 'RPM', 'Noise dB']);
  });

  it('says what a state means', () => {
    expect(label('DeploymentInProgress')).toBe('Updating');
    expect(label('RolledBack')).toBe('Rolled back');
  });

  it('puts messages of the platform in plain words', () => {
    expect(plain("Campaign 'Pump' rolled back automatically")).toBe("Deployment 'Pump' rolled back automatically");
    expect(plain('1 canary target(s) failed installation or health check.')).toBe('1 canary device failed installation or health check.');
    expect(plain('3 target(s) failed')).toBe('3 devices failed');
    expect(plain('pump 2.0.1 to 10 device(s) in plant')).toBe('pump 2.0.1 to 10 devices in plant');
    expect(plain('Install failed {"code":12}')).toBe('Install failed');
    expect(plain('3/10 device(s) restored')).toBe('3 of 10 devices restored');
    expect(plain("Campaign 'Rollout 1' failed")).toBe("Deployment 'Rollout 1' failed");
    expect(plain('Manages devices and deployment campaigns')).toBe('Manages devices and deployments');
    expect(plain('Campaign rolled back before the device was commanded.')).toBe('This device never received the new version.');
    expect(plain(null)).toBe('');
  });

  it('describes past and future times', () => {
    const now = Date.parse('2026-12-17T10:00:00Z');
    expect(relative('2026-12-17T09:57:00Z', now)).toBe('3 min ago');
    expect(relative('2026-12-17T12:00:00Z', now)).toBe('in 2 h');
    expect(relative('2026-12-17T09:59:58Z', now)).toBe('just now');
  });

  it('shows a dash for a missing value but keeps zero', () => {
    const pipe = TestBed.runInInjectionContext(() => new AsPipe());
    expect(pipe.transform(null, 'ms')).toBe('–');
    expect(pipe.transform(0, 'ms')).toBe('0.00 ms');
    expect(pipe.transform(0.015, 'percent')).toBe('1.50%');
  });
});

describe('chart data', () => {
  const point = (minute: number, values: Partial<InferencePointDto> = {}) => ({ bucketStart: new Date(Date.UTC(2026, 11, 17, 10, minute)).toISOString(), inferences: 10, failures: 0, anomalies: 0, latencyAvgMs: 1, latencyP95Ms: 2, ...values }) as InferencePointDto;

  it('uses clean axis steps that reach the highest value', () => {
    expect(ticks(5500)).toEqual([0, 2000, 4000, 6000]);
    expect(ticks(0.38)).toEqual([0, 0.1, 0.2, 0.3, 0.4]);
    expect(ticks(0)).toEqual([0, 1]);
  });

  it('leaves out the interval that is still being filled', () => {
    const points = [point(0), point(1), point(2)];
    expect(finished(points, Date.UTC(2026, 11, 17, 10, 2, 30)).length).toBe(2);
    expect(finished(points, Date.UTC(2026, 11, 17, 10, 3, 1)).length).toBe(2); // the last batch is still on its way
    expect(finished(points, Date.UTC(2026, 11, 17, 10, 4, 1)).length).toBe(3);
  });

  it('shows a gap, not zero, when a device made no request', () => {
    const points = [point(0), point(1, { inferences: 0, latencyAvgMs: 0 }), point(2, { failures: 1 })];
    expect(latency(points)[0].values).toEqual([1, null, 1]);
    expect(problems(points)[0].values).toEqual([0, null, 10]);
  });

  it('tells a connected device from one that sent its data later', () => {
    const at = (minute: number) => new Date(Date.UTC(2026, 11, 17, 10, minute)).toISOString();
    const measured = (minute: number, maxUploadDelaySeconds: number) => ({ bucketStart: at(minute), samples: 4, maxUploadDelaySeconds }) as ResourcePointDto;
    const links = connectivity([measured(1, 5), measured(2, 300), measured(4, 5)], at(0), at(5), 60, at(1));
    expect(links.map((l) => l.state)).toEqual(['live', 'later', 'none', 'live']);
  });
});
