import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { AuthResponse } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { HINDI, HINDI_PATTERNS } from '../../core/texts.hi';
import { REGISTRY_HINDI } from '../../core/texts.registry.hi';
import { TRAINING_HINDI, TRAINING_PATTERNS } from '../../core/texts.training.hi';
import { translator } from '../../core/translate';
import { NAVIGATION } from '../../layout/navigation';
import { toneOf } from '../../shared/ui';
import { Training } from './training';
import { RUN_STATUS, TrainingOverviewDto, TrainingRunDto, TrainingRunStatus } from './training.models';

const at = '2026-12-19T06:00:00Z';
const page = <T>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });

const run = (over: Partial<TrainingRunDto>): TrainingRunDto => ({
  id: 'r1', scope: 'Device', trainedOn: 'Device', deviceId: 'd1', deviceCode: 'WS-01', deviceClass: 'Gateway x64', deviceCategory: null, deviceCodes: ['WS-01'],
  schemaKey: 'a1b2c3d4e5f6', features: ['cpu_pct', 'mem_used_pct', 'net_rx_kbps'], leftOut: [], samples: 8640, trainingSamples: 6912, holdoutSamples: 1728,
  components: 2, explainedVariance: 0.84, threshold: 1.6, falseAlarmRate: 0.006, currentFalseAlarmRate: 0.031, currentModelVersion: '1.0.1', status: 'Deployed',
  reason: 'The rollout finished: the device runs the model trained on its own readings.', modelId: 'm1', modelName: 'auto-ws-01', modelVersionId: 'v2', modelVersion: '1.0.2',
  campaignId: 'c1', deviceResults: [], startedAt: at, finishedAt: at, ...over,
});

const shared = run({
  id: 'r2', scope: 'Shared', trainedOn: 'Platform', deviceId: null, deviceCode: null, deviceCodes: ['PC-A', 'PC-B'], leftOut: ['disk_used_pct'], status: 'AwaitingApproval',
  reason: 'Passed its tests and is released.', modelName: 'shared-gateway-x64-a1b2c3d4e5f6', modelVersion: '1.0.1', campaignId: null, currentFalseAlarmRate: null,
  deviceResults: [{ deviceCode: 'PC-A', samples: 400, falseAlarmRate: 0.005, fits: true }, { deviceCode: 'PC-B', samples: 400, falseAlarmRate: 0.01, fits: true }],
});

const overview: TrainingOverviewDto = {
  settings: { enabled: true, autoDeployDeviceModels: true, minSamples: 1080, sharedMinDevices: 2, maxFalseAlarmRate: 0.02, sharedRetrainGrowth: 0.25, readingsRetentionDays: 14 },
  datasets: [{ id: 's1', deviceId: 'd1', deviceCode: 'WS-01', deviceName: 'Workstation 1', deviceClass: 'Gateway x64', deviceCategory: null, schemaKey: 'a1b2c3d4e5f6',
    features: ['cpu_pct', 'mem_used_pct', 'net_rx_kbps'], sampleCount: 9000, deviceSampleCount: 9100, firstReadingAt: at, lastReadingAt: at, currentModel: 'auto-ws-01 1.0.2', ownModel: true }],
  sharedGroups: [{ groupKey: 'GATEWAY_X64.a1b2c3d4e5f6', deviceClassId: 'k1', deviceClass: 'Gateway x64', deviceCategory: null, schemaKey: 'a1b2c3d4e5f6', features: ['cpu_pct', 'mem_used_pct'],
    deviceCodes: ['PC-A', 'PC-B', 'PC-C'], readyDeviceCodes: ['PC-A', 'PC-B'], sampleCount: 30000, ready: true, state: 'AwaitingApproval', latestRun: shared }],
  recentRuns: [], devicesWithOwnModel: 1, runsLast24Hours: 3, awaitingApproval: 1,
};

describe('automatic training page', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '**', children: [] }]), provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });

  const signIn = (permissions: string[]) => {
    TestBed.inject(AuthService).login('u', 'p').subscribe();
    http.expectOne('/api/auth/login').flush({ accessToken: 'a', refreshToken: 'r', expiresAt: new Date(Date.now() + 9e5).toISOString(), user: { id: 'me', fullName: 'Me', permissions } } as unknown as AuthResponse);
  };

  const answer = (fixture: ComponentFixture<unknown>, data: Record<string, unknown>) => {
    for (let round = 0; round < 6; round++) {
      fixture.detectChanges();
      const open = http.match(() => true);
      if (!open.length) break;
      for (const call of open) {
        const known = Object.keys(data).find((path) => call.request.url === `/api/${path}`);
        call.flush(known ? (data[known] as object) : null);
      }
    }
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).textContent ?? '';
  };

  it('shows the readings of each device, the devices that can share a model and every run with its test result', () => {
    signIn(['models.read', 'models.manage', 'deployments.read', 'deployments.manage']);
    const fixture = TestBed.createComponent(Training);
    const text = answer(fixture, { 'training/overview': overview, 'training/runs': page([run({}), shared]) });

    expect(text).toContain('Devices with their own model');
    expect(text).toContain('Workstation 1');
    expect(text).toContain('Own model');
    expect(text).toContain('2 of 3 have enough readings');
    expect(text).toContain('Train Now');
    expect(text).toContain('Here, shared by 2 devices');
    expect(text).toContain('disk_used_pct');
    expect(text).toContain('0.60%'); // the new model's false alarms
    expect(text).toContain('in use 1.0.1: 3.10%'); // and those of the model it replaced
    expect(text).toContain('Waiting for distribution');
    expect(text).toContain('Distribute');
    expect(text).toContain('A model may flag at most 2% of the newest normal readings.');
    fixture.destroy();
  });

  it('offers training and distribution only to those who may do them', () => {
    signIn(['models.read']);
    const fixture = TestBed.createComponent(Training);
    const text = answer(fixture, { 'training/overview': overview, 'training/runs': page([shared]) });
    expect(text).not.toContain('Train Now');
    expect(text).not.toContain('Distribute');
    fixture.destroy();
  });

  it('prepares the rollout of a shared model after the person confirms', async () => {
    signIn(['models.read', 'deployments.manage']);
    const fixture = TestBed.createComponent(Training);
    answer(fixture, { 'training/overview': overview, 'training/runs': page([shared]) });
    const feedback = (fixture.componentInstance as Training)['feedback'];
    const confirm = vi.spyOn(feedback, 'confirm').mockResolvedValue('');
    await (fixture.componentInstance as Training).distribute(shared);
    const call = http.expectOne('/api/training/runs/r2/distribute');
    expect(call.request.method).toBe('POST');
    call.flush({ id: 'c9' });
    await fixture.whenStable();
    expect(TestBed.inject(Router).url).toBe('/deployments/c9');
    expect(confirm.mock.calls[0]![0].points).toContain('Goes to: PC-A, PC-B');
    fixture.destroy();
  });

  it('shows every status with a known colour and symbol', () => {
    const statuses: TrainingRunStatus[] = ['Kept', 'Rejected', 'Failed', 'Received', 'AwaitingApproval', 'Deploying', 'Deployed', 'RolledBack'];
    expect(Object.keys(RUN_STATUS).sort()).toEqual([...statuses].sort());
    expect(statuses.filter((s) => RUN_STATUS[s].state !== 'Pending' && toneOf(RUN_STATUS[s].state) === 'neutral')).toEqual([]);
  });

  it('has a Hindi text for every fixed text of the page', () => {
    const tr = translator({ ...TRAINING_HINDI, ...REGISTRY_HINDI, ...HINDI }, [...HINDI_PATTERNS, ...TRAINING_PATTERNS]);
    const english = [
      ...Object.values(RUN_STATUS).map((s) => s.text),
      ...NAVIGATION.flatMap((s) => s.items).filter((i) => i.link === '/training').map((i) => i.label),
      'Own model of a device', 'Shared model', 'Devices sending readings', 'Devices with their own model', 'Readings of Each Device', 'Devices That Can Share a Model', 'Training Runs',
      'Collecting: 1 of 2 devices have 1,080 readings', '2 of 3 have enough readings', 'Here, shared by 2 devices', '8640 readings, 3 inputs', 'Goes to: PC-A, PC-B',
      'A model may flag at most 2% of the newest normal readings.',
    ];
    expect(english.filter((text) => tr(text) === text)).toEqual([]);
    expect(tr('Collecting: 1 of 2 devices have 1,080 readings')).toContain('1,080');
  });

  it('uses every number and name of the English text in Hindi', () => {
    const uneven = TRAINING_PATTERNS.filter(([english, hindi]) => (english.match(/[#*]/g) ?? []).some((_, i) => !hindi.includes(`$${i + 1}`)));
    expect(uneven).toEqual([]);
    expect(Object.entries(TRAINING_HINDI).filter(([, hindi]) => !hindi.trim())).toEqual([]);
  });
});
