import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthResponse } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { DeviceCompatibilityDto, DeviceHealthViewDto, PlatformErrorDto, RegistryDeviceDetailDto, RegistryDeviceDto } from '../../core/registry.models';
import { Compatibility } from './compatibility';
import { ErrorCenter } from './error-center';
import { RegistryDetail } from './registry-detail';
import { RegistryList } from './registry-list';

const at = '2026-12-18T06:00:00Z';
const device = (over: Partial<RegistryDeviceDto>): RegistryDeviceDto => ({ id: 'd1', deviceCode: 'PLC-01', name: 'Line 1 PLC', integrationMode: 'PROTOCOL_CONNECTED_DEVICE', status: 'Offline', health: 'Unknown', dataSource: 'Unknown', registeredAt: at, childCount: 0, ...over });
const page = <T>(items: T[]) => ({ items, page: 1, pageSize: 25, totalCount: items.length });

describe('pages of the device registry', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });

  const signIn = (permissions: string[]) => {
    TestBed.inject(AuthService).login('u', 'p').subscribe();
    http.expectOne('/api/auth/login').flush({ accessToken: 'a', refreshToken: 'r', expiresAt: new Date(Date.now() + 9e5).toISOString(), user: { id: 'me', fullName: 'Me', permissions } } as unknown as AuthResponse);
  };

  /** Answers every open request: with the data given for its address, or with nothing. */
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

  it('lists a device without the agent with its connection, and its unknown health as not known', () => {
    const fixture = TestBed.createComponent(RegistryList);
    const text = answer(fixture, { 'registry/devices': page([device({}), device({ id: 'd2', deviceCode: 'GW-01', name: 'Gateway 1', integrationMode: 'NATIVE_EDGE_AGENT', status: 'Online', health: 'Healthy', dataSource: 'System', childCount: 0 })]) });
    expect(text).toContain('Protocol-connected device');
    expect(text).toContain('No execution path');
    expect(text).toContain('Not known');
    expect(text).toContain('No data yet');
    expect(text).toContain('Direct execution');
    expect(text).toContain('Real device');
    fixture.destroy();
  });

  const detail: RegistryDeviceDetailDto = {
    device: device({}), projects: [], parents: [], children: [], protocols: ['Modbus TCP'], connection: null,
    capabilities: [{ name: 'local_ai_execution', value: 'false', source: 'Administrator', recordedAt: at }, { name: 'memory_mb', value: '512', source: 'Manufacturer', recordedAt: at }],
  };

  it('shows a capability nobody supplied as unknown, and where each known one comes from', () => {
    const fixture = TestBed.createComponent(RegistryDetail);
    fixture.componentRef.setInput('id', 'd1');
    answer(fixture, { 'registry/devices/d1': detail });
    fixture.componentInstance.view.set('capabilities');
    const text = answer(fixture, {});
    expect(text).toContain('Capability unknown');
    expect(text).toContain('Administrator');
    expect(text).toContain('Manufacturer');
    expect(text.match(/Capability unknown/g)?.length).toBe(6);
    fixture.destroy();
  });

  it('shows a failed read as no value and lists what the device cannot report', () => {
    const health: DeviceHealthViewDto = {
      deviceId: 'd1', name: 'Line 1 PLC', integrationMode: 'PROTOCOL_CONNECTED_DEVICE', status: 'Offline', health: 'Unknown', dataSource: 'Unknown', metrics: [], history: [],
      latestReadings: [{ metric: 'temperature', dataType: 'number', number: 0, unit: 'C', timestamp: at, quality: 'Bad', detail: 'Timeout', protocol: 'Modbus TCP' }],
      notAvailable: ['CPU, memory and disk: this device has no agent that could measure them.'],
    };
    const fixture = TestBed.createComponent(RegistryDetail);
    fixture.componentRef.setInput('id', 'd1');
    answer(fixture, { 'registry/devices/d1': detail });
    fixture.componentInstance.view.set('health');
    const text = answer(fixture, { 'registry/devices/d1/health': health });
    expect(text).toContain('No value');
    expect(text).not.toContain('0 C');
    expect(text).toContain('this device has no agent that could measure them');
    fixture.destroy();
  });

  it('offers no connection and no mapping for a device that runs the agent', () => {
    const fixture = TestBed.createComponent(RegistryDetail);
    const views = fixture.componentInstance.views(device({ integrationMode: 'NATIVE_EDGE_AGENT' })).map((v) => v.value);
    expect(views).toEqual(['overview', 'health', 'capabilities', 'relations']);
    expect(fixture.componentInstance.views(device({})).map((v) => v.value)).toContain('adapter');
    fixture.destroy();
  });

  it('shows an unknown compatibility as unknown, with the reason and the failed checks first', () => {
    const result: DeviceCompatibilityDto = {
      modelVersionId: 'v1', modelName: 'Pump', modelVersion: '1.0.0', deviceId: 'd1', deviceCode: 'PLC-01', deviceName: 'Line 1 PLC', integrationMode: 'PROTOCOL_CONNECTED_DEVICE', result: 'COMPATIBILITY_UNKNOWN',
      executionPath: 'Gateway', executionDeviceId: 'd2', executionDeviceName: 'Gateway 1', evaluatedAt: at,
      checks: [{ check: 'runtime', outcome: 'Pass', reason: 'ONNX Runtime 1.20 is present.' }, { check: 'memory', outcome: 'Unknown', reason: 'The memory of the gateway is not known.' }],
    };
    const fixture = TestBed.createComponent(Compatibility);
    answer(fixture, {});
    fixture.componentInstance.versionId.set('v1');
    fixture.componentInstance.results.set([result]);
    const text = answer(fixture, {});
    expect(text).toContain('Compatibility unknown');
    expect(text).toContain('Runs on the gateway');
    expect(text).toContain('Gateway 1');
    expect(text).toContain('The memory of the gateway is not known.');
    expect(fixture.componentInstance.sorted(result.checks).map((c) => c.check)).toEqual(['memory', 'runtime']);
    fixture.destroy();
  });

  const failure: PlatformErrorDto = {
    id: 'e1', kind: 'adapter', deviceId: 'd1', deviceName: 'Line 1 PLC', component: 'adapter', category: 'Timeout', severity: 'Error', errorCode: 'MODBUS_TIMEOUT', originalError: 'No response within 2000 ms', message: 'The device did not answer in time.',
    occurredAt: at, lastOccurredAt: at, occurrences: 7, correlationId: 'c-1', resolution: 'Open', adapterKey: 'modbus-tcp',
  };
  const errorButtons = (permissions: string[]) => {
    signIn(permissions);
    const fixture = TestBed.createComponent(ErrorCenter);
    const text = answer(fixture, { errors: page([failure]), 'errors/summary': { open: 1, critical: 0, error: 1, warning: 0, info: 0, acknowledged: 0 } });
    const buttons = [...(fixture.nativeElement as HTMLElement).querySelectorAll('tbody button')].map((b) => b.textContent?.trim());
    fixture.destroy();
    return { text, buttons };
  };

  it('shows an error with its readable message, the words of the device and how often it happened', () => {
    const { text, buttons } = errorButtons(['telemetry.read', 'devices.manage']);
    expect(text).toContain('The device did not answer in time.');
    expect(text).toContain('No response within 2000 ms');
    expect(text).toContain('MODBUS_TIMEOUT');
    expect(buttons).toEqual(['Acknowledge', 'Resolve']);
  });

  it('lets nobody without the permission change the state of an error', () => {
    expect(errorButtons(['telemetry.read']).buttons).toEqual([]);
  });
});
