import { Injectable, inject } from '@angular/core';
import { Observable, map, of, switchMap, tap } from 'rxjs';
import { ApiClient, Page } from '../../core/api-client';
import { CampaignDto, DeviceDetailDto, DeviceGroupDto, DeviceSummaryDto, ModelVersionDto } from '../../core/api.models';

export type System = 'windows' | 'linux';
export type SensorSource = 'system' | 'simulated' | 'mqtt';

/** Optional file downloads/agents.json next to the console: where devices reach the platform and which agent packages can be downloaded. */
export interface AgentDownloads {
  platformUrl?: string;
  windows?: string;
  linux?: string;
}

export interface StartFileOptions {
  system: System;
  platformUrl: string;
  code: string;
  name: string;
  classCode: string;
  token: string;
  sensorSource: SensorSource;
}

/** The agent measures ten values of its own machine (SystemSensorSource in the agent). */
const REAL_METRICS = 10;
const CONSOLE_PORT = '8443';
const DEVICE_PORT = '7443';
const LOCAL = /^(localhost|127\.|\[::1\])/;

/** Devices present their certificate on another port than the console. Empty when the console was opened as localhost: a device would look for the platform on itself. */
export function platformAddress(at: { protocol: string; hostname: string; port: string }): string {
  if (LOCAL.test(at.hostname)) {
    return '';
  }
  const port = at.port === CONSOLE_PORT ? DEVICE_PORT : at.port;
  return `${at.protocol}//${at.hostname}${port ? `:${port}` : ''}`;
}

/** Where a device downloads the agent package. agents.json names a file next to the console or gives a full https address, for example on the device port when the console runs elsewhere. */
export function packageLink(name: string | undefined, platformUrl: string, consolePort: string): string | null {
  if (!name) {
    return null;
  }
  if (/^https:\/\//.test(name)) {
    return name;
  }
  try {
    return new URL(`/downloads/${encodeURIComponent(name)}`, `https://${new URL(platformUrl.trim()).hostname}${consolePort ? `:${consolePort}` : ''}`).href;
  } catch {
    return null;
  }
}

export function isDeviceAddress(url: string): boolean {
  return /^https:\/\/[A-Za-z0-9.-]+(:\d{1,5})?$/.test(url) && !LOCAL.test(url.slice('https://'.length));
}

export function suggestedCode(address: string): string {
  return address ? `DEV-${address.trim().replace(/[^A-Za-z0-9]+/g, '-')}`.slice(0, 64) : '';
}

/** A model must receive the values it was trained with. The agent fills missing values with zero, so a wrong source gives scores without meaning. */
export function sensorSourceFor(version: ModelVersionDto | null): SensorSource {
  return !version || version.inputs[0]?.shape.at(-1) === REAL_METRICS ? 'system' : 'simulated';
}

/** Script that starts the agent with the settings of one device. It belongs into the folder of the agent package, next to bin. Real metrics are recorded too: a model for this machine is trained on them. */
export function startFile(o: StartFileOptions): { name: string; text: string } {
  const settings: [string, string][] = [
    ['ApiBaseUrl', o.platformUrl], ['MqttHost', ''], ['DeviceCode', o.code], ['DeviceName', o.name], ['DeviceClassCode', o.classCode],
    ['EnrollmentToken', o.token], ['SensorSource', o.sensorSource],
  ];
  if (o.system === 'windows') {
    // Characters with a meaning in a command file would end the value or start another command.
    const plain = (value: string) => value.replace(/["%!^&<>|\r\n]/g, ' ').trim();
    return {
      name: 'start-agent.cmd',
      text: [
        '@echo off', 'chcp 65001 >nul', 'setlocal', 'set "HERE=%~dp0"',
        ...settings.map(([key, value]) => `set "EDGEAGENT_Agent__${key}=${plain(value)}"`),
        'set "EDGEAGENT_Agent__DataDirectory=%HERE%data"',
        ...(o.sensorSource === 'system' ? ['set "EDGEAGENT_Agent__SampleLogFile=%HERE%data\\samples.csv"'] : []),
        'if exist "%HERE%platform-ca.pem" set "EDGEAGENT_Agent__CaCertificateFile=%HERE%platform-ca.pem"',
        'if not exist "%HERE%data" mkdir "%HERE%data"',
        'if not exist "%HERE%bin\\edgeai-agent.exe" echo Put this file into the folder of the agent package, next to the folder bin. & pause & exit /b 1',
        '"%HERE%bin\\edgeai-agent.exe"', 'echo The agent has stopped. The reason is in the lines above.', 'pause', '',
      ].join('\r\n'),
    };
  }
  const quoted = (value: string) => `'${value.replace(/[\r\n]/g, ' ').replaceAll("'", `'\\''`)}'`;
  return {
    name: 'start-agent.sh',
    text: [
      '#!/bin/sh', 'HERE=$(cd "$(dirname "$0")" && pwd)',
      ...settings.map(([key, value]) => `export EDGEAGENT_Agent__${key}=${quoted(value)}`),
      'export EDGEAGENT_Agent__DataDirectory="$HERE/data"',
      ...(o.sensorSource === 'system' ? ['export EDGEAGENT_Agent__SampleLogFile="$HERE/data/samples.csv"'] : []),
      '[ -f "$HERE/platform-ca.pem" ] && export EDGEAGENT_Agent__CaCertificateFile="$HERE/platform-ca.pem"',
      'mkdir -p "$HERE/data"', 'exec "$HERE/bin/edgeai-agent"', '',
    ].join('\n'),
  };
}

/** Steps that bring one device and one model together. */
@Injectable({ providedIn: 'root' })
export class Onboarding {
  private readonly api = inject(ApiClient);

  /** Not every installation offers downloads; then the user enters the address and copies the package by hand. */
  async downloads(): Promise<AgentDownloads> {
    try {
      const answer = await fetch('/downloads/agents.json', { cache: 'no-store' });
      return answer.ok ? ((await answer.json()) as AgentDownloads) : {};
    } catch {
      return {};
    }
  }

  find(code: string): Observable<DeviceSummaryDto | null> {
    return this.api.get<Page<DeviceSummaryDto>>('devices', { search: code, pageSize: 100 }).pipe(map((page) => page.items.find((d) => d.deviceCode.toLowerCase() === code.toLowerCase()) ?? null));
  }

  configure(deviceId: string, sensorSource: SensorSource, anomalyThreshold: number): Observable<unknown> {
    return this.api.get<DeviceDetailDto>(`devices/${deviceId}`).pipe(switchMap((d) => this.api.put(`devices/${deviceId}/configuration`, { ...d.configuration, sensorSource, anomalyThreshold })));
  }

  /** Prepares a rollout to this device alone. A campaign goes to whole groups, so the device gets a group of its own. Nothing is sent before approval and start. */
  prepareRollout(device: { id: string; deviceCode: string; name: string }, version: ModelVersionDto): Observable<CampaignDto> {
    const name = `Only ${device.deviceCode}`;
    return this.api.get<DeviceGroupDto[]>('device-groups').pipe(
      switchMap((groups) => {
        const own = groups.find((g) => g.name === name);
        return own ? of(own) : this.api.post<DeviceGroupDto>('device-groups', { name, description: `Rollouts to ${device.name} alone` });
      }),
      switchMap((group) => this.api.post<DeviceGroupDto>(`device-groups/${group.id}/devices`, { deviceIds: [device.id] })),
      tap((group) => {
        if (group.deviceCount !== 1) {
          throw new Error(`The group "${name}" contains other devices as well. Remove them under Device groups first.`);
        }
      }),
      switchMap((group) => this.api.post<CampaignDto>('deployments', {
        name: `${version.modelName} ${version.version} to ${device.deviceCode}`.slice(0, 128), modelVersionId: version.id, deviceGroupIds: [group.id],
        canaryPercent: 100, healthWindowSeconds: 60, maxErrorRate: 0.05, maxP95LatencyMs: 500, minInferenceSamples: 20, autoRollback: true,
      })),
    );
  }
}
