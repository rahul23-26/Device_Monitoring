// Load test against a running platform with invented data. Registers its own devices (synthetic class of the seed data),
// then for a fixed time every device uploads telemetry over mutual TLS while people use the console at the same time.
//   EDGEAI_DEMO_PASSWORD=... node scripts/load-test.mjs --api https://localhost:7443 [--console https://localhost:8443] \
//       [--devices 50] [--users 10] [--seconds 60] [--ca server.pem] [--report report.md]
// Use a separate test database: the invented values would change the figures of a real one. The platform allows 600 calls a
// minute per client; for this test start it with RateLimiting__GlobalPerMinute and RateLimiting__EnrollmentPerMinute raised.
// Needs Node 20+ and openssl.
import { execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { Agent, request } from 'node:https';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const option = (name, fallback) => { const at = process.argv.indexOf(`--${name}`); return at < 0 ? fallback : process.argv[at + 1]; };
const api = option('api', 'https://localhost:7443');
const consoleUrl = option('console', api);
const devices = Number(option('devices', 50));
const users = Number(option('users', 10));
const seconds = Number(option('seconds', 60));
const ca = option('ca') && readFileSync(option('ca'));
const WINDOWS_PER_UPLOAD = 6; // one minute of results, as the agent sends it
const features = Array.from({ length: 16 }, (_, i) => `feature_${i}`);

/** UUID version 7, like the agent: time first, so the index stays compact. */
function uuid7() {
  const b = randomBytes(16);
  b.writeUIntBE(Date.now(), 0, 6);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

function call(base, agent, method, path, body, token) {
  return new Promise((resolve, reject) => {
    const data = body === undefined ? undefined : Buffer.from(JSON.stringify(body));
    const started = performance.now();
    const r = request(base + path, { method, agent, headers: { ...(data && { 'Content-Type': 'application/json', 'Content-Length': data.length }), ...(token && { Authorization: `Bearer ${token}` }) } }, (res) => {
      const parts = [];
      res.on('data', (p) => parts.push(p));
      res.on('end', () => resolve({ status: res.statusCode, ms: performance.now() - started, text: Buffer.concat(parts).toString() }));
    });
    r.on('error', reject);
    r.end(data);
  });
}
async function must(promise) {
  const r = await promise;
  if (r.status >= 300) throw new Error(`The platform answered ${r.status}: ${r.text.slice(0, 300)}`);
  return r.text ? JSON.parse(r.text) : null;
}

const plain = new Agent({ keepAlive: true, ca, maxSockets: users + 10 });
const signIn = async () => (await must(call(consoleUrl, plain, 'POST', '/api/auth/login', { username: option('user', 'admin'), password: process.env.EDGEAI_DEMO_PASSWORD }))).accessToken;
const token = await signIn();
const classes = await must(call(consoleUrl, plain, 'GET', '/api/device-classes', undefined, token));
const models = (await must(call(consoleUrl, plain, 'GET', '/api/models?pageSize=50', undefined, token))).items;
const versions = models.length ? await must(call(consoleUrl, plain, 'GET', `/api/models/${models[0].id}/versions`, undefined, token)) : [];
if (!versions.length) throw new Error('Upload a model version first (for example with the demo runner).');

console.log(`Registering ${devices} devices ...`);
const folder = mkdtempSync(join(tmpdir(), 'edgeai-load-'));
const run = Date.now().toString(36);
const fleet = [];
try {
  writeFileSync(join(folder, 'csr.cnf'), '[req]\ndistinguished_name=dn\nprompt=no\n[dn]\nCN=placeholder\n');
  for (let i = 0; i < devices; i++) {
    const deviceClass = classes[i % classes.length];
    const code = `load-${run}-${i}`;
    const issued = await must(call(consoleUrl, plain, 'POST', '/api/devices/enrollment-tokens', { deviceClassId: deviceClass.id, ttlHours: 1 }, token));
    const [keyFile, csrFile] = [join(folder, `${i}.key`), join(folder, `${i}.csr`)];
    execFileSync('openssl', ['req', '-new', '-newkey', 'ec', '-pkeyopt', 'ec_paramgen_curve:prime256v1', '-nodes', '-config', join(folder, 'csr.cnf'), '-subj', `/CN=${code}`, '-keyout', keyFile, '-out', csrFile], { stdio: 'ignore', env: { ...process.env, MSYS_NO_PATHCONV: '1' } });
    const key = readFileSync(keyFile);
    const registered = await must(call(api, plain, 'POST', '/api/devices/register', {
      enrollmentToken: issued.token, deviceCode: code, name: code, deviceClassCode: deviceClass.code, csrPem: readFileSync(csrFile, 'utf8'), agentVersion: 'load-test', osVersion: 'synthetic',
      hardware: { architecture: 'synthetic', cpuCount: 4, memoryTotalMb: 4096, diskTotalMb: 32768 },
    }));
    fleet.push(new Agent({ keepAlive: true, ca, key, cert: registered.certificatePem, maxSockets: 2 }));
  }
} finally {
  rmSync(folder, { recursive: true, force: true });
}

const measured = { 'Inference results (6 windows)': [], 'Device measurements (6 samples)': [], 'Dashboard': [], 'Device list': [], 'Campaign list': [], 'Model performance': [] };
const refused = {};
const end = Date.now() + seconds * 1000;
const record = (name, r) => (r.status < 300 ? measured[name].push(r.ms) : (refused[r.status] = (refused[r.status] ?? 0) + 1));
const batch = () => {
  const now = Date.now();
  const at = (i, s = 0) => new Date(now - (WINDOWS_PER_UPLOAD - i) * 10_000 + s * 1000).toISOString();
  const list = [...Array(WINDOWS_PER_UPLOAD).keys()];
  return {
    windows: list.map((i) => ({ batchId: uuid7(), modelVersionId: versions[0].id, windowStart: at(i), windowEnd: at(i, 10), inferenceCount: 100, successCount: 100, failureCount: 0, anomalyCount: 0, latencyAvgMs: 0.2, latencyP50Ms: 0.2, latencyP95Ms: 0.4, latencyMaxMs: 1, bytesRawInput: 32000, bytesUploaded: 900,
      inputStats: Object.fromEntries(features.map((f) => [f, { count: 100, mean: 0, std: 1, min: -3, max: 3, histogramCounts: [1, 4, 10, 15, 20, 20, 15, 10, 4, 1] }])) })),
    samples: list.map((i) => ({ sampleId: uuid7(), collectedAt: at(i), cpuPercent: 20 + i, memoryUsedMb: 900, memoryTotalMb: 4096, diskUsedMb: 9000, diskTotalMb: 32768, uptimeSeconds: 1000, networkRxBytes: 0, networkTxBytes: 0, bufferedItems: 0, agentVersion: 'load-test' })),
  };
};

console.log(`${devices} devices send without a pause and ${users} people read for ${seconds} s ...`);
const work = fleet.map(async (agent) => {
  while (Date.now() < end) {
    const b = batch();
    record('Inference results (6 windows)', await call(api, agent, 'POST', '/api/telemetry/inference', { windows: b.windows }));
    record('Device measurements (6 samples)', await call(api, agent, 'POST', '/api/telemetry/device', { samples: b.samples }));
  }
});
const reads = [['Dashboard', '/api/telemetry/dashboard'], ['Device list', '/api/devices?pageSize=25'], ['Campaign list', '/api/deployments?pageSize=25'], ['Model performance', `/api/telemetry/models/${models[0].id}`]];
for (let u = 0; u < users; u++) {
  work.push((async () => {
    for (let i = u; Date.now() < end; i++) {
      const [name, path] = reads[i % reads.length];
      record(name, await call(consoleUrl, plain, 'GET', path, undefined, token));
      await new Promise((r) => setTimeout(r, 500)); // a person looks at the page
    }
  })());
}
await Promise.all(work);

const at = (list, q) => list[Math.min(list.length - 1, Math.floor(list.length * q))]?.toFixed(0) ?? '-';
const lines = ['| Call | Calls | Per second | Median | 95% below | 99% below | Slowest |', '|------|------:|-----------:|-------:|----------:|----------:|--------:|'];
for (const [name, list] of Object.entries(measured)) {
  list.sort((a, b) => a - b);
  lines.push(`| ${name} | ${list.length} | ${(list.length / seconds).toFixed(1)} | ${at(list, 0.5)} ms | ${at(list, 0.95)} ms | ${at(list, 0.99)} ms | ${list.at(-1)?.toFixed(0) ?? '-'} ms |`);
}
const windows = (measured['Inference results (6 windows)'].length * WINDOWS_PER_UPLOAD) / seconds;
lines.push('', `Stored result windows: ${windows.toFixed(0)} per second. A device sends one window every 10 seconds, so this equals the normal traffic of ${Math.floor(windows * 10).toLocaleString('en')} devices.`, `Refused or failed calls: ${Object.entries(refused).map(([s, n]) => `${n} x ${s}`).join(', ') || 'none'}.`);
console.log(`\n${lines.join('\n')}`);
if (option('report')) writeFileSync(option('report'), `${lines.join('\n')}\n`);
for (const agent of [plain, ...fleet]) agent.destroy();
process.exitCode = Object.keys(refused).length ? 1 : 0;
