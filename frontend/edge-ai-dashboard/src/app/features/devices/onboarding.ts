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

/** Name of the entry in the Startup folder of Windows: one per device, so two agents on one machine do not replace each other's. */
export function autostartName(code: string): string {
  return `EdgeAI agent ${code.replace(/[^A-Za-z0-9._-]+/g, '-').slice(0, 64)}.cmd`;
}

/**
 * Script that starts the agent with the settings of one device. It belongs into the folder of the agent package, next to bin. Real metrics
 * are recorded too: a model for this machine is trained on them.
 *
 * On Windows the first run puts an entry into the Startup folder of the user and starts the agent in the background, under a supervisor
 * that starts it again after a crash: the window may be closed, and the agent runs whenever the device is on and the user signed in. It
 * ends when Windows shuts down. The other ways to run it: /console (in the window), /status, /stop, /remove (stop, and no longer with Windows).
 * Only labels and goto: a block in brackets would break on a folder such as "Program Files (x86)".
 *
 * No window is left behind: the one of the first run closes by itself after its message, and the one Windows opens at sign-in ends with
 * "exit" (it is started with "start", which keeps a window open after "exit /b"). A file saved next to the extracted package instead of
 * into it (the usual place: Downloads) uses that package.
 */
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
        'rem Saved next to the extracted agent package instead of into it: use that package.',
        'if exist "%HERE%bin\\edgeai-agent.exe" goto here',
        'for /d %%D in ("%HERE%edgeai-agent-win-*") do if exist "%%D\\bin\\edgeai-agent.exe" set "HERE=%%D\\"',
        ':here',
        'rem EdgeAI agent of one device. Run it once: from then on the agent runs in the background and starts by itself with Windows.',
        'rem   start-agent.cmd /console   runs it in this window instead, to watch it',
        'rem   start-agent.cmd /status    says whether it runs and shows the end of its log',
        'rem   start-agent.cmd /stop      stops it; it starts again at the next sign-in to Windows',
        'rem   start-agent.cmd /remove    stops it and no longer starts it with Windows',
        ...settings.map(([key, value]) => `set "EDGEAGENT_Agent__${key}=${plain(value)}"`),
        'set "EDGEAGENT_Agent__DataDirectory=%HERE%data"',
        ...(o.sensorSource === 'system' ? ['set "EDGEAGENT_Agent__SampleLogFile=%HERE%data\\samples.csv"'] : []),
        'if exist "%HERE%platform-ca.pem" set "EDGEAGENT_Agent__CaCertificateFile=%HERE%platform-ca.pem"',
        'if not exist "%HERE%data" mkdir "%HERE%data"',
        'set "AGENT=%HERE%bin\\edgeai-agent.exe"',
        `set "AUTOSTART=%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\Startup\\${autostartName(o.code)}"`,
        'if not exist "%AGENT%" goto missing',
        'if /i "%~1"=="/autostart" goto autostart',
        'if /i "%~1"=="/console" goto console',
        'if /i "%~1"=="/status" goto status',
        'if /i "%~1"=="/stop" goto stop',
        'if /i "%~1"=="/remove" goto remove',
        '',
        'rem First start: with Windows from now on, and in the background now.',
        '> "%AUTOSTART%" echo @echo off',
        '>> "%AUTOSTART%" echo rem Starts the EdgeAI agent of this device in the background when you sign in. Remove with: start-agent.cmd /remove',
        '>> "%AUTOSTART%" echo start "" /min "%~f0" /autostart',
        'if exist "%AUTOSTART%" goto installed',
        'echo The agent could not be added to the Startup folder of Windows. It runs now, but not by itself after a restart.',
        'goto background',
        ':installed',
        'echo The agent starts by itself whenever you sign in to Windows.',
        ':background',
        '"%AGENT%" --background',
        'if errorlevel 1 goto failed',
        'echo.',
        'echo You can close this window: the agent keeps running in the background and stops when the device shuts down.',
        'echo Its log is in "%HERE%data\\logs". Problems it finds, and what it repaired, appear in the Error Center of the platform.',
        'echo Other ways to run this file: /status  /stop  /remove  /console',
        'echo This window closes by itself.',
        'timeout /t 20 >nul',
        'exit /b 0',
        '',
        ':autostart',
        '"%AGENT%" --background --quiet',
        'exit',
        '',
        ':console',
        '"%AGENT%"',
        'echo The agent has stopped. The reason is in the lines above.',
        'pause',
        'exit /b',
        '',
        ':status',
        '"%AGENT%" --status',
        'if exist "%AUTOSTART%" echo Starts with Windows: yes',
        'if not exist "%AUTOSTART%" echo Starts with Windows: no',
        'pause',
        'exit /b',
        '',
        ':stop',
        '"%AGENT%" --stop',
        'pause',
        'exit /b',
        '',
        ':remove',
        '"%AGENT%" --stop',
        'if exist "%AUTOSTART%" del "%AUTOSTART%"',
        'echo The agent no longer starts with Windows. Run start-agent.cmd again to start it.',
        'pause',
        'exit /b',
        '',
        ':failed',
        'echo.',
        'echo The agent did not start in the background; the reason is above. start-agent.cmd /console runs it in this window to show more.',
        'pause',
        'exit /b 1',
        '',
        ':missing',
        'echo The agent program was not found: "%AGENT%"',
        'echo Extract the agent package (edgeai-agent-win-x64-....zip) and put this file into the extracted folder, next to the folder bin.',
        'echo Then run this file again.',
        'pause',
        'exit /b 1',
        '',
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
