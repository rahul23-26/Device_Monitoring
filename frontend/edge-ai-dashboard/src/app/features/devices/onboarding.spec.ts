import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthResponse, CampaignDto, ModelVersionDto } from '../../core/api.models';
import { AuthService } from '../../core/auth.service';
import { AddDevice } from './add-device';
import { Onboarding, StartFileOptions, autostartName, isDeviceAddress, packageFor, packageLink, platformAddress, sensorSourceFor, serviceName, startFile, suggestedCode } from './onboarding';

const version = (width: number) => ({ id: 'v1', modelName: 'pump', version: '1.0.0', status: 'Released', inputs: [{ name: 'input', dtype: 'float32', shape: [-1, width] }], targetDeviceClasses: [{ id: 'x64', code: 'GATEWAY_X64' }] }) as unknown as ModelVersionDto;
const options: StartFileOptions = { system: 'windows', platformUrl: 'https://10.0.0.1:7443', code: 'DEV-1', name: 'Press', classCode: 'GATEWAY_X64', token: 'eat_abc', sensorSource: 'system' };

describe('onboarding', () => {
  it('sends devices to the device port, never to localhost', () => {
    expect(platformAddress({ protocol: 'https:', hostname: '10.0.0.1', port: '8443' })).toBe('https://10.0.0.1:7443');
    expect(platformAddress({ protocol: 'https:', hostname: 'edge.example.test', port: '' })).toBe('https://edge.example.test');
    expect(platformAddress({ protocol: 'https:', hostname: 'localhost', port: '8443' })).toBe('');
    expect(isDeviceAddress('https://10.0.0.1:7443')).toBe(true);
    expect(['https://localhost:7443', 'https://127.0.0.1:7443', 'http://10.0.0.1', 'https://10.0.0.1/x', ''].some(isDeviceAddress)).toBe(false);
  });

  it('links the agent package where a device can reach it', () => {
    expect(packageLink('agent.zip', 'https://10.0.0.1:7443', '8443')).toBe('https://10.0.0.1:8443/downloads/agent.zip');
    expect(packageLink('https://10.0.0.1:7443/downloads/agent.zip', 'https://10.0.0.1:7443', '4200')).toBe('https://10.0.0.1:7443/downloads/agent.zip');
    expect(packageLink(undefined, 'https://10.0.0.1:7443', '4200')).toBeNull();
    expect(packageLink('agent.zip', '', '4200')).toBeNull();
  });

  it('suggests a valid device code for an address', () => expect(suggestedCode('172.20.1.40')).toBe('DEV-172-20-1-40'));

  it('chooses the sensor data the model was trained with', () => {
    expect(sensorSourceFor(version(10))).toBe('system');
    expect(sensorSourceFor(version(16))).toBe('simulated');
    expect(sensorSourceFor(null)).toBe('system');
  });

  it('keeps a device name from adding commands to the start file', () => {
    const windows = startFile({ ...options, name: 'Press" & del x %PATH%\r\ncalc' }).text;
    expect(windows).toContain('DeviceName=Press    del x  PATH   calc"\r\n');
    expect(startFile({ ...options, system: 'linux', name: "Bob's\n$(id)" }).text).toContain(`DeviceName='Bob'\\''s $(id)'\n`);
  });

  it('records training data only for real metrics', () => {
    expect(startFile(options).text).toContain('SampleLogFile=%HERE%data\\samples.csv"');
    expect(startFile({ ...options, sensorSource: 'simulated' }).text).not.toContain('SampleLogFile');
  });

  it('starts the agent with Windows and in the background on the first run', () => {
    const lines = startFile(options).text.split('\r\n');
    // The entry in the Startup folder belongs to this device and starts this very file again, minimised, in background mode.
    expect(lines).toContain('set "AUTOSTART=%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\Startup\\EdgeAI agent DEV-1.cmd"');
    expect(lines).toContain('>> "%AUTOSTART%" echo start "" /min "%~f0" /autostart');
    expect(lines.indexOf('"%AGENT%" --background')).toBeGreaterThan(lines.indexOf('>> "%AUTOSTART%" echo start "" /min "%~f0" /autostart'));
    // Started with Windows: in the background, without waiting and without a pause.
    const autostart = lines.indexOf(':autostart');
    expect(lines.slice(autostart, autostart + 3)).toEqual([':autostart', '"%AGENT%" --background --quiet', 'exit /b']);
    // Every way to run it has its label, and /remove takes the entry away again.
    for (const mode of ['autostart', 'console', 'status', 'stop', 'remove']) {
      expect(lines).toContain(`if /i "%~1"=="/${mode}" goto ${mode}`);
      expect(lines).toContain(`:${mode}`);
    }
    expect(lines).toContain('if exist "%AUTOSTART%" del "%AUTOSTART%"');
    // No block in brackets: a folder like "Program Files (x86)" in %~dp0 would end it early.
    expect(lines.filter((l) => /^\s*if .*\($|^\s*\)/.test(l))).toEqual([]);
  });

  it('makes the agent a Windows service when the file runs as administrator', () => {
    const lines = startFile({ ...options, name: 'Press*A' }).text.split('\r\n');
    // fltmc answers only an administrator: then the service, before the Startup folder is touched.
    expect(lines.indexOf('if not errorlevel 1 goto service')).toBe(lines.indexOf('fltmc >nul 2>&1') + 1);
    expect(lines.indexOf('fltmc >nul 2>&1')).toBeLessThan(lines.indexOf('> "%AUTOSTART%" echo @echo off'));
    expect(lines).toContain('set "SERVICE=edgeai-agent-DEV-1"');
    expect(lines).toContain('sc.exe create "%SERVICE%" binPath= "\\"%AGENT%\\"" start= delayed-auto DisplayName= "EdgeAI agent DEV-1" >nul');
    expect(lines).toContain('sc.exe failure "%SERVICE%" reset= 86400 actions= restart/10000/restart/30000/restart/60000 >nul');
    // The settings of the device are the environment of the service, separated by "*", which no value may contain.
    const environment = lines.find((l) => l.startsWith('set "ENVIRONMENT=EDGEAGENT_'))!;
    expect(environment.split('*')).toContain('EDGEAGENT_Agent__DeviceName=Press A');
    expect(environment.split('*')).toContain('EDGEAGENT_Agent__MqttHost=');
    expect(environment).toContain('*EDGEAGENT_Agent__DataDirectory=%HERE%data*');
    expect(lines).toContain('reg add "HKLM\\SYSTEM\\CurrentControlSet\\Services\\%SERVICE%" /v Environment /t REG_MULTI_SZ /s * /d "%ENVIRONMENT%" /f >nul');
    // A service replaces an agent of an earlier start; /status, /stop and /remove know the service.
    expect(lines.slice(lines.indexOf(':service'), lines.indexOf(':service') + 4)).toContain('if exist "%AUTOSTART%" del "%AUTOSTART%"');
    expect(lines).toContain('sc.exe delete "%SERVICE%" >nul');
    // Every label that is jumped to exists, and still no block in brackets.
    const targets = new Set(lines.flatMap((l) => [...l.matchAll(/goto (\w+)/g)].map((m) => m[1])));
    expect([...targets].filter((t) => !lines.includes(`:${t}`))).toEqual([]);
    expect(lines.filter((l) => /^\s*if .*\($|^\s*\)/.test(l))).toEqual([]);
  });

  it('makes the agent a systemd service on Linux with sudo, and starts it with the machine without', () => {
    const text = startFile({ ...options, system: 'linux' }).text;
    expect(text.startsWith('#!/bin/sh\n')).toBe(true);
    expect(text).toContain('SERVICE=edgeai-agent-DEV-1\n');
    // A zip made on Windows loses the executable bit.
    expect(text).toContain('chmod a+x "$AGENT" "$HERE/bin/createdump" 2>/dev/null\n');
    // With sudo and systemd: a unit that restarts the agent, with the settings in a file only root can read.
    expect(text).toContain('if is_root && has_systemd; then\n');
    expect(text).toContain('chmod 600 "$SETTINGS"');
    expect(text).toContain('EnvironmentFile=$SETTINGS\n');
    expect(text).toContain('Restart=always\n');
    expect(text).toContain('systemctl daemon-reload && systemctl enable "$SERVICE" && systemctl restart "$SERVICE" || exit 1\n');
    // Without: in the background, and again after a restart through the crontab.
    expect(text).toContain(`echo "@reboot sh '$HERE/start-agent.sh' boot # $SERVICE"`);
    expect(text).toContain('  boot) exec "$AGENT" --background --quiet ;;\n');
    for (const mode of ['console', 'status', 'stop', 'remove']) {
      expect(text).toContain(`  ${mode})`);
    }
  });

  it('offers the package of the system and the architecture of the device', () => {
    const downloads = { windows: 'w.zip', linux: 'l.zip', linuxArm64: 'a.zip' };
    expect(packageFor(downloads, 'windows', 'x64')).toBe('w.zip');
    expect(packageFor(downloads, 'linux', 'x64')).toBe('l.zip');
    expect(packageFor(downloads, 'linux', 'ARM64')).toBe('a.zip');
    // No ARM package: none, rather than one that does not run on the device.
    expect(packageFor({ linux: 'l.zip' }, 'linux', 'arm64')).toBeUndefined();
  });

  it('names the service after the device', () => expect(serviceName('line 2/press:A')).toBe('edgeai-agent-line-2-press-A'));

  it('names the Startup entry after the device, in characters a file name may hold', () => {
    expect(autostartName('DEV-172-20-0-246')).toBe('EdgeAI agent DEV-172-20-0-246.cmd');
    expect(autostartName('line 2/press:A')).toBe('EdgeAI agent line-2-press-A.cmd');
  });

  describe('with the platform', () => {
    let http: HttpTestingController;
    beforeEach(() => {
      TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
      http = TestBed.inject(HttpTestingController);
      vi.stubGlobal('fetch', () => Promise.reject(new Error('offline')));
    });
    afterEach(() => {
      vi.useRealTimers();
      vi.unstubAllGlobals();
    });

    it('rolls out to the one device only', () => {
      const done = vi.fn();
      TestBed.inject(Onboarding).prepareRollout({ id: 'd1', deviceCode: 'DEV-1', name: 'Press' }, version(10)).subscribe(done);
      http.expectOne('/api/device-groups').flush([]);
      http.expectOne('/api/device-groups').flush({ id: 'g1', deviceCount: 0 });
      http.expectOne('/api/device-groups/g1/devices').flush({ id: 'g1', deviceCount: 1 });
      const call = http.expectOne('/api/deployments');
      expect(call.request.body).toMatchObject({ modelVersionId: 'v1', deviceGroupIds: ['g1'] });
      call.flush({ id: 'c1' });
      expect(done).toHaveBeenCalledWith({ id: 'c1' });
    });

    it('refuses a group that holds other devices too', () => {
      const error = vi.fn();
      TestBed.inject(Onboarding).prepareRollout({ id: 'd1', deviceCode: 'DEV-1', name: 'Press' }, version(10)).subscribe({ error });
      http.expectOne('/api/device-groups').flush([{ id: 'g1', name: 'Only DEV-1' }]);
      http.expectOne('/api/device-groups/g1/devices').flush({ id: 'g1', deviceCount: 2 });
      http.expectNone('/api/deployments');
      expect(error).toHaveBeenCalled();
    });

    it('waits for the registration, then prepares the chosen model', () => {
      vi.useFakeTimers();
      TestBed.inject(AuthService).login('u', 'p').subscribe();
      http.expectOne('/api/auth/login').flush({ accessToken: 'a', refreshToken: 'r', expiresAt: new Date(Date.now() + 9e5).toISOString(), user: { id: 'me', fullName: 'Me', permissions: ['devices.manage', 'deployments.manage', 'models.read'] } } as unknown as AuthResponse);
      const fixture = TestBed.createComponent(AddDevice);
      const page = fixture.componentInstance;
      http.expectOne('/api/device-classes').flush([{ id: 'arm', code: 'GATEWAY_ARM64', name: 'ARM', architecture: 'arm64' }, { id: 'x64', code: 'GATEWAY_X64', name: 'PC', architecture: 'x64' }]);
      http.expectOne((r) => r.url === '/api/models').flush({ items: [{ id: 'm1' }] });
      http.expectOne('/api/models/m1/versions').flush([version(10)]);
      fixture.detectChanges();
      page.address.set('172.20.1.40');
      page.platformUrl.set('https://10.0.0.1:7443');
      page.versionId.set('v1');
      page.threshold.set(3.5);
      const devices = (items: unknown[]) => http.expectOne((r) => r.url === '/api/devices').flush({ items });

      page.create();
      devices([]);
      const token = http.expectOne('/api/devices/enrollment-tokens');
      expect(token.request.body).toMatchObject({ deviceClassId: 'x64' });
      token.flush({ token: 'eat_abc', expiresAt: new Date().toISOString(), details: { deviceClassCode: 'GATEWAY_X64' } });
      expect(page.step()).toBe(1);
      expect(page.file()!.text).toContain('DeviceCode=DEV-172-20-1-40"');

      vi.advanceTimersByTime(5000);
      devices([{ id: 'd9', deviceCode: 'DEV-172-20-1-401' }]);
      expect(page.step()).toBe(1);
      vi.advanceTimersByTime(5000);
      devices([{ id: 'd1', deviceCode: 'DEV-172-20-1-40', name: 'Device 172.20.1.40' }]);
      expect(page.step()).toBe(2);

      http.expectOne('/api/devices/d1').flush({ id: 'd1', configuration: { windowSeconds: 10, anomalyThreshold: 1, sensorSource: 'simulated' } });
      const configuration = http.expectOne('/api/devices/d1/configuration');
      expect(configuration.request.body).toEqual({ windowSeconds: 10, anomalyThreshold: 3.5, sensorSource: 'system' });
      configuration.flush({});
      http.expectOne('/api/device-groups').flush([{ id: 'g1', name: 'Only DEV-172-20-1-40' }]);
      http.expectOne('/api/device-groups/g1/devices').flush({ id: 'g1', deviceCount: 1 });
      http.expectOne('/api/deployments').flush({ id: 'c1', modelName: 'pump', version: '1.0.0', approvalRequired: true } as CampaignDto);
      fixture.detectChanges();
      expect((fixture.nativeElement as HTMLElement).textContent).toContain('Ask for Approval');
      vi.advanceTimersByTime(20000);
      http.expectNone((r) => r.url === '/api/devices');
    });

    it('does not create a token for a code that is in use', () => {
      const page = TestBed.createComponent(AddDevice).componentInstance;
      http.expectOne('/api/device-classes').flush([{ id: 'x64', code: 'GATEWAY_X64', name: 'PC' }]);
      page.address.set('172.20.1.40');
      page.platformUrl.set('https://10.0.0.1:7443');
      page.create();
      http.expectOne((r) => r.url === '/api/devices').flush({ items: [{ id: 'd1', deviceCode: 'dev-172-20-1-40', name: 'Old' }] });
      http.expectNone('/api/devices/enrollment-tokens');
      expect(page.error()).toContain('already in use by Old');
      expect(page.step()).toBe(0);
    });
  });
});
