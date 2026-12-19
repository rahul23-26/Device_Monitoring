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
  /** Linux on ARM 64-bit: Raspberry Pi 4/5, NVIDIA Jetson and most ARM gateways. */
  linuxArm64?: string;
}

/** The package for the system of the device and the architecture of its device class (x64 or arm64). No ARM package: none, not the x64 one, which would not run. */
export function packageFor(downloads: AgentDownloads, system: System, architecture: string | undefined): string | undefined {
  if (system === 'windows') {
    return downloads.windows;
  }
  return architecture?.toLowerCase() === 'arm64' ? downloads.linuxArm64 : downloads.linux;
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

/** Name of the Windows service and of the systemd unit of one device: one per device, so two agents on one machine have their own. */
export function serviceName(code: string): string {
  return `edgeai-agent-${code.replace(/[^A-Za-z0-9._-]+/g, '-').slice(0, 64)}`;
}

/**
 * Script that starts the agent with the settings of one device. It belongs into the folder of the agent package, next to bin. Real metrics
 * are recorded too: a model for this machine is trained on them.
 *
 * Windows, run as administrator: the agent becomes a Windows service (start delayed-auto, restarted by Windows after a crash). It runs
 * from the start of Windows, before anybody signs in: the way for servers, kiosks and gateways. The settings of the device are the
 * environment of the service (registry value Environment of the service).
 * Windows, run normally: an entry in the Startup folder of the user, and the agent runs in the background under a supervisor that starts it
 * again after a crash. It runs whenever the device is on and the user signed in. The other ways to run it: /console (in the window),
 * /status, /stop, /remove (stop, and no longer with Windows). Only labels and goto: a block in brackets would break on a folder such as
 * "Program Files (x86)".
 *
 * Linux, with sudo on a machine with systemd: the agent becomes the systemd service edgeai-agent-<code>; its settings are in
 * /etc/edgeai/<service>.env (root only: the registration key is in it until the first start). It runs as the owner of the folder, or as the
 * system user edgeai when root owns the folder. Without sudo or systemd: in the background, and at every start of the machine through the
 * crontab of the user. Arguments: console, status, stop, remove. It makes bin/edgeai-agent executable: a zip made on Windows loses that.
 */
export function startFile(o: StartFileOptions): { name: string; text: string } {
  const settings: [string, string][] = [
    ['ApiBaseUrl', o.platformUrl], ['MqttHost', ''], ['DeviceCode', o.code], ['DeviceName', o.name], ['DeviceClassCode', o.classCode],
    ['EnrollmentToken', o.token], ['SensorSource', o.sensorSource],
  ];
  const service = serviceName(o.code);
  if (o.system === 'windows') {
    // Characters with a meaning in a command file would end the value or start another command. "*" separates the values of the service.
    const plain = (value: string) => value.replace(/["%!^&<>|*\r\n]/g, ' ').trim();
    const serviceEnvironment = [
      ...settings.map(([key, value]) => `EDGEAGENT_Agent__${key}=${plain(value)}`),
      'EDGEAGENT_Agent__DataDirectory=%HERE%data',
      ...(o.sensorSource === 'system' ? ['EDGEAGENT_Agent__SampleLogFile=%HERE%data\\samples.csv'] : []),
    ].join('*');
    return {
      name: 'start-agent.cmd',
      text: [
        '@echo off', 'chcp 65001 >nul', 'setlocal', 'set "HERE=%~dp0"',
        'rem EdgeAI agent of one device. Run it once: from then on the agent runs in the background and starts by itself with Windows.',
        'rem   Run as administrator: a Windows service that runs from the start of Windows, also when nobody signs in (servers).',
        'rem   start-agent.cmd /console   runs it in this window instead, to watch it',
        'rem   start-agent.cmd /status    says whether it runs and shows the end of its log',
        'rem   start-agent.cmd /stop      stops it; it starts again at the next start of Windows or sign-in',
        'rem   start-agent.cmd /remove    stops it and no longer starts it with Windows (as administrator for the service)',
        ...settings.map(([key, value]) => `set "EDGEAGENT_Agent__${key}=${plain(value)}"`),
        'set "EDGEAGENT_Agent__DataDirectory=%HERE%data"',
        ...(o.sensorSource === 'system' ? ['set "EDGEAGENT_Agent__SampleLogFile=%HERE%data\\samples.csv"'] : []),
        'if exist "%HERE%platform-ca.pem" set "EDGEAGENT_Agent__CaCertificateFile=%HERE%platform-ca.pem"',
        'if not exist "%HERE%data" mkdir "%HERE%data"',
        'set "AGENT=%HERE%bin\\edgeai-agent.exe"',
        `set "AUTOSTART=%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\Startup\\${autostartName(o.code)}"`,
        `set "SERVICE=${service}"`,
        'if not exist "%AGENT%" goto missing',
        'if /i "%~1"=="/autostart" goto autostart',
        'if /i "%~1"=="/console" goto console',
        'if /i "%~1"=="/status" goto status',
        'if /i "%~1"=="/stop" goto stop',
        'if /i "%~1"=="/remove" goto remove',
        '',
        'rem As administrator: a Windows service. Otherwise: with every sign-in of this user.',
        'fltmc >nul 2>&1',
        'if not errorlevel 1 goto service',
        'sc.exe query "%SERVICE%" >nul 2>&1',
        'if not errorlevel 1 goto service_exists',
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
        'echo For a server that runs without anybody signed in, run this file as administrator: the agent then becomes a Windows service.',
        ':background',
        '"%AGENT%" --background',
        'if errorlevel 1 goto failed',
        'echo.',
        'echo You can close this window: the agent keeps running in the background and stops when the device shuts down.',
        'echo Its log is in "%HERE%data\\logs". Problems it finds, and what it repaired, appear in the Error Center of the platform.',
        'echo Other ways to run this file: /status  /stop  /remove  /console',
        'pause',
        'exit /b 0',
        '',
        ':service',
        'rem An agent of an earlier start (in the background, or with the sign-in) gives way to the service.',
        '"%AGENT%" --stop >nul 2>&1',
        'if exist "%AUTOSTART%" del "%AUTOSTART%"',
        `set "ENVIRONMENT=${serviceEnvironment}"`,
        'if exist "%HERE%platform-ca.pem" set "ENVIRONMENT=%ENVIRONMENT%*EDGEAGENT_Agent__CaCertificateFile=%HERE%platform-ca.pem"',
        'sc.exe query "%SERVICE%" >nul 2>&1',
        'if errorlevel 1 goto service_create',
        'sc.exe stop "%SERVICE%" >nul 2>&1',
        'ping -n 6 127.0.0.1 >nul',
        'sc.exe config "%SERVICE%" binPath= "\\"%AGENT%\\"" start= delayed-auto >nul',
        'if errorlevel 1 goto failed',
        'goto service_settings',
        ':service_create',
        `sc.exe create "%SERVICE%" binPath= "\\"%AGENT%\\"" start= delayed-auto DisplayName= "EdgeAI agent ${plain(o.code)}" >nul`,
        'if errorlevel 1 goto failed',
        ':service_settings',
        `sc.exe description "%SERVICE%" "EdgeAI edge agent of the device ${plain(o.code)}. Folder: %HERE%" >nul`,
        'sc.exe failure "%SERVICE%" reset= 86400 actions= restart/10000/restart/30000/restart/60000 >nul',
        'reg add "HKLM\\SYSTEM\\CurrentControlSet\\Services\\%SERVICE%" /v Environment /t REG_MULTI_SZ /s * /d "%ENVIRONMENT%" /f >nul',
        'if errorlevel 1 goto failed',
        'sc.exe start "%SERVICE%" >nul',
        'if errorlevel 1 goto failed',
        'echo.',
        'echo The agent runs as the Windows service %SERVICE%. It starts with Windows, also when nobody signs in,',
        'echo and Windows starts it again after a crash. You can close this window.',
        'echo Its log is in "%HERE%data\\logs". Problems it finds, and what it repaired, appear in the Error Center of the platform.',
        'echo Other ways to run this file: /status  /stop  /remove (as administrator)',
        'pause',
        'exit /b 0',
        '',
        ':service_exists',
        'echo The agent is installed as the Windows service %SERVICE%. Run this file as administrator to change or start it.',
        'sc.exe query "%SERVICE%" | findstr /i "STATE"',
        'pause',
        'exit /b 0',
        '',
        ':autostart',
        '"%AGENT%" --background --quiet',
        'exit /b',
        '',
        ':console',
        '"%AGENT%"',
        'echo The agent has stopped. The reason is in the lines above.',
        'pause',
        'exit /b',
        '',
        ':status',
        '"%AGENT%" --status',
        'sc.exe query "%SERVICE%" >nul 2>&1',
        'if errorlevel 1 goto status_user',
        'echo Runs as the Windows service %SERVICE%, which starts with Windows:',
        'sc.exe query "%SERVICE%" | findstr /i "STATE"',
        'pause',
        'exit /b',
        ':status_user',
        'if exist "%AUTOSTART%" echo Starts with Windows: yes',
        'if not exist "%AUTOSTART%" echo Starts with Windows: no',
        'pause',
        'exit /b',
        '',
        ':stop',
        'sc.exe query "%SERVICE%" >nul 2>&1',
        'if errorlevel 1 goto stop_user',
        'sc.exe stop "%SERVICE%" >nul',
        'if errorlevel 1 echo The service could not be stopped: run this file as administrator.',
        'if not errorlevel 1 echo The service %SERVICE% stops. It starts again with Windows.',
        'pause',
        'exit /b',
        ':stop_user',
        '"%AGENT%" --stop',
        'pause',
        'exit /b',
        '',
        ':remove',
        'sc.exe query "%SERVICE%" >nul 2>&1',
        'if errorlevel 1 goto remove_user',
        'sc.exe stop "%SERVICE%" >nul 2>&1',
        'sc.exe delete "%SERVICE%" >nul',
        'if errorlevel 1 goto remove_denied',
        'echo The service %SERVICE% is removed.',
        ':remove_user',
        '"%AGENT%" --stop',
        'if exist "%AUTOSTART%" del "%AUTOSTART%"',
        'echo The agent no longer starts with Windows. Run start-agent.cmd again to start it.',
        'pause',
        'exit /b',
        ':remove_denied',
        'echo The service could not be removed: run this file as administrator.',
        'pause',
        'exit /b 1',
        '',
        ':failed',
        'echo.',
        'echo The agent did not start; the reason is above. start-agent.cmd /console runs it in this window to show more.',
        'pause',
        'exit /b 1',
        '',
        ':missing',
        'echo Put this file into the folder of the agent package, next to the folder bin.',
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
      '#!/bin/sh',
      '# EdgeAI agent of one device. Run it once, best with sudo: from then on the agent starts by itself with the machine.',
      '#   sudo sh start-agent.sh     a systemd service: runs from the start of the machine, restarted after a crash (servers, gateways)',
      '#   sh start-agent.sh          without sudo: in the background, and at every start of the machine through your crontab',
      '#   sh start-agent.sh console | status | stop | remove',
      'HERE=$(cd "$(dirname "$0")" && pwd)',
      ...settings.map(([key, value]) => `export EDGEAGENT_Agent__${key}=${quoted(value)}`),
      'export EDGEAGENT_Agent__DataDirectory="$HERE/data"',
      ...(o.sensorSource === 'system' ? ['export EDGEAGENT_Agent__SampleLogFile="$HERE/data/samples.csv"'] : []),
      '[ -f "$HERE/platform-ca.pem" ] && export EDGEAGENT_Agent__CaCertificateFile="$HERE/platform-ca.pem"',
      'AGENT="$HERE/bin/edgeai-agent"',
      `SERVICE=${service}`,
      'UNIT="/etc/systemd/system/$SERVICE.service"',
      'SETTINGS="/etc/edgeai/$SERVICE.env"',
      'if [ ! -f "$AGENT" ]; then echo "Put this file into the folder of the agent package, next to the folder bin."; exit 1; fi',
      '# A zip made on Windows carries no Unix modes: the agent must be executable.',
      'chmod a+x "$AGENT" "$HERE/bin/createdump" 2>/dev/null',
      'if [ ! -x "$AGENT" ]; then echo "$AGENT is not executable and this user cannot change that: run with sudo."; exit 1; fi',
      'mkdir -p "$HERE/data" || exit 1',
      'is_root() { [ "$(id -u)" = 0 ]; }',
      'has_systemd() { [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; }',
      'no_crontab() { if command -v crontab >/dev/null 2>&1; then crontab -l 2>/dev/null | grep -v "# $SERVICE\\$" | crontab -; fi; }',
      '',
      'case "${1:-}" in',
      '  console) exec "$AGENT" ;;',
      '  boot) exec "$AGENT" --background --quiet ;;',
      '  status)',
      '    if [ -f "$UNIT" ]; then systemctl status "$SERVICE" --no-pager; echo "Log: journalctl -u $SERVICE"; else "$AGENT" --status; fi',
      '    exit ;;',
      '  stop)',
      '    if [ -f "$UNIT" ]; then systemctl stop "$SERVICE" || echo "Run with sudo to stop the service."; else "$AGENT" --stop; fi',
      '    exit ;;',
      '  remove)',
      '    if [ -f "$UNIT" ]; then',
      '      is_root || { echo "Run with sudo to remove the service $SERVICE."; exit 1; }',
      '      systemctl disable --now "$SERVICE"; rm -f "$UNIT" "$SETTINGS"; systemctl daemon-reload',
      '      echo "The service $SERVICE is removed."',
      '    fi',
      '    "$AGENT" --stop; no_crontab',
      '    echo "The agent no longer starts with the machine. Run start-agent.sh again to start it."',
      '    exit ;;',
      '  "") ;;',
      '  *) echo "Unknown argument $1. Use: console, status, stop or remove."; exit 2 ;;',
      'esac',
      '',
      'if is_root && has_systemd; then',
      '  # An agent of an earlier start without sudo gives way to the service.',
      '  "$AGENT" --stop >/dev/null 2>&1; no_crontab',
      '  # The service runs as the owner of the folder; when that is root, as the system user edgeai.',
      '  RUNAS=$(stat -c %U "$HERE" 2>/dev/null || echo root)',
      '  if [ "$RUNAS" = root ]; then',
      '    id edgeai >/dev/null 2>&1 || useradd --system --no-create-home --shell /usr/sbin/nologin edgeai 2>/dev/null || adduser --system --no-create-home edgeai >/dev/null 2>&1',
      '    id edgeai >/dev/null 2>&1 && RUNAS=edgeai',
      '  fi',
      '  chown -R "$RUNAS" "$HERE/data"',
      '  # The settings, with the registration key, readable by root only (systemd reads them before it starts the agent as $RUNAS).',
      '  mkdir -p /etc/edgeai && touch "$SETTINGS" && chmod 600 "$SETTINGS" || exit 1',
      '  env | grep "^EDGEAGENT_" | sed -e \'s/\\\\/\\\\\\\\/g\' -e \'s/"/\\\\"/g\' -e \'s/=/="/\' -e \'s/$/"/\' > "$SETTINGS"',
      '  esc() { printf "%s" "$1" | sed -e \'s/%/%%/g\' -e \'s/"/\\\\"/g\'; }',
      '  cat > "$UNIT" <<EOF',
      '[Unit]',
      'Description=EdgeAI agent of the device $EDGEAGENT_Agent__DeviceCode',
      'After=network-online.target',
      'Wants=network-online.target',
      '',
      '[Service]',
      'Type=simple',
      'User=$RUNAS',
      'EnvironmentFile=$SETTINGS',
      '# A path, not a command line: no quotes here, only "%" doubled (a systemd specifier otherwise).',
      'WorkingDirectory=$(printf "%s" "$HERE" | sed \'s/%/%%/g\')',
      'ExecStart="$(esc "$AGENT")"',
      '# The agent buffers on disk and continues where it stopped; a crash must not end the work of the device.',
      'Restart=always',
      'RestartSec=10',
      'NoNewPrivileges=true',
      '',
      '[Install]',
      'WantedBy=multi-user.target',
      'EOF',
      '  systemctl daemon-reload && systemctl enable "$SERVICE" && systemctl restart "$SERVICE" || exit 1',
      '  sleep 5',
      '  if ! systemctl is-active --quiet "$SERVICE"; then echo "The service did not start; the reason:"; journalctl -u "$SERVICE" -n 30 --no-pager; exit 1; fi',
      '  echo "The agent runs as the service $SERVICE (user $RUNAS). It starts with the machine, and systemd starts it again after a crash."',
      '  echo "Its log: journalctl -u $SERVICE -f, and $HERE/data/logs. Problems also appear in the Error Center of the platform."',
      '  exit 0',
      'fi',
      '',
      '[ -f "$UNIT" ] && { echo "The agent is installed as the service $SERVICE. Run this file with sudo to change or start it."; exit 0; }',
      'is_root || echo "Without sudo the agent runs as $(id -un). With sudo it becomes a systemd service that runs from the start of the machine."',
      '"$AGENT" --background || { echo "The agent did not start; the reason is above. sh start-agent.sh console runs it in this terminal to show more."; exit 1; }',
      'if command -v crontab >/dev/null 2>&1; then',
      `  { crontab -l 2>/dev/null | grep -v "# $SERVICE\\$"; echo "@reboot sh '$HERE/start-agent.sh' boot # $SERVICE"; } | crontab - && echo "The agent starts with the machine (crontab of $(id -un))."`,
      'else',
      '  echo "No crontab on this machine: the agent does not start by itself after a restart. Run this file with sudo for a service."',
      'fi',
      'echo "Its log is in $HERE/data/logs. Other ways to run this file: status, stop, remove, console."',
      '',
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
