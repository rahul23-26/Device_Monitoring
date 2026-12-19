// Performs the main work of the console in the installed Chrome against a running platform with devices:
// upload + package + sign + verify + release + test, a deployment approved by a second person that succeeds, a faulty
// version that is rolled back, a deployment to one device, the start file of a new device, documents, anomaly review, reports, an organisation, a user with one role, a changed
// setting, and every situation of the Demo Control Center. Uses synthetic models only.
//   EDGEAI_DEMO_PASSWORD=... node e2e/flows.mjs <good model> <faulty model> <baseline json> <screenshot folder> [base url]
import { mkdirSync, readFileSync } from 'node:fs';
import { chromium } from 'playwright-core';

const [good, faulty, baseline, out, base = 'http://localhost:4200'] = process.argv.slice(2);
const run = Math.floor(Date.now() / 1000) % 100000;
mkdirSync(out, { recursive: true });
const browser = await chromium.launch({ channel: 'chrome' });
const problems = [];
async function open() {
  const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, ignoreHTTPSErrors: true });
  const page = await context.newPage();
  page.setDefaultTimeout(20_000);
  page.on('pageerror', (e) => problems.push(`${page.url()}: ${e.message}`));
  // Not every installation offers the agent package for download; the page then asks for the address.
  page.on('response', (r) => r.status() >= 400 && !r.url().endsWith('/downloads/agents.json') && problems.push(`${page.url()}: ${r.request().method()} ${r.url()} ${r.status()}`));
  return page;
}
const page = await open();

const started = Date.now();
process.on('uncaughtException', async (e) => {
  console.error(e.message, '\n', problems.join('\n'));
  await page.screenshot({ path: `${out}/failure.png`, fullPage: true }).catch(() => undefined);
  process.exit(1);
});
const log = (text) => console.log(`${((Date.now() - started) / 1000).toFixed(0).padStart(4)} s  ${text}`);
const button = (name) => page.getByRole('button', { name, exact: true });
const confirm = (name) => page.locator('dialog').getByRole('button', { name, exact: true }).click();
const shot = (name) => page.screenshot({ path: `${out}/${name}.png`, fullPage: true });

async function signIn(username, password, page_ = page) {
  await page_.goto(`${base}/login`);
  await page_.locator('input[name=username]').fill(username);
  await page_.locator('input[name=password]').fill(password);
  await page_.locator('form button.primary').click();
}

/** Creates a user with one role and returns the temporary password. */
async function createUser(username, fullName, role) {
  await page.goto(`${base}/users`);
  await button('New User').click();
  await page.locator('input[name=fullName]').fill(fullName);
  await page.locator('input[name=username]').fill(username);
  await page.locator('input[name=email]').fill(`${username}@example.test`);
  await page.locator('dialog label', { hasText: role }).locator('input').check();
  await shot(`user-${role}`);
  await button('Save User').click();
  const password = (await page.locator('dialog pre').textContent()).trim();
  await page.getByRole('button', { name: 'Close' }).click();
  return password;
}

/** The platform refuses a file that is already registered, so each run adds its own ONNX doc_string (field 6). */
function unique(file, version) {
  const text = Buffer.from(`console test ${version}`);
  return { name: `anomaly-${version}.onnx`, mimeType: 'application/octet-stream', buffer: Buffer.concat([readFileSync(file), Buffer.from([0x32, text.length]), text]) };
}

async function publish(file, version) {
  await page.goto(`${base}/models/upload`);
  await page.locator('input[accept=".onnx,.tflite"]').setInputFiles(unique(file, version));
  await page.locator('input[name=version]').fill(version);
  await page.locator('input[accept=".json"]').setInputFiles(baseline);
  await shot(`upload-${version}-form`);
  await button('Upload and Sign Model').click();
  await page.getByText('Your Model Is Signed and Verified').waitFor({ timeout: 60_000 });
  await page.waitForTimeout(600);
  await shot(`upload-${version}-done`);
  await button('Release for Deployment').click();
  await page.getByText('It is released and ready to deploy.').waitFor();
  await page.getByRole('link', { name: 'View Model Details' }).click();
  await button(`Test Version ${version}`).click();
  await page.locator('dialog').getByText('generated samples').waitFor({ timeout: 60_000 });
  await shot(`test-${version}`);
  await page.getByRole('button', { name: 'Close' }).click();
  await page.getByRole('link', { name: 'Deploy Model', exact: true }).waitFor();
  log(`version ${version} uploaded, packaged, signed, verified, released and tested`);
}

async function deploy(version, result, banner) {
  const next = page.locator('button.next');
  await page.getByRole('link', { name: 'Deploy Model', exact: true }).click();
  await page.locator('input[name=name]').fill(`console ${version}`);
  await shot(`deploy-${version}-1`);
  await next.click();
  await page.locator('label.choice input[type=checkbox]').first().check();
  await shot(`deploy-${version}-2`);
  await next.click();
  await page.getByText(/can run this model/).waitFor();
  await page.waitForTimeout(500);
  await shot(`deploy-${version}-3`);
  await next.click();
  await page.locator('label.choice', { hasText: 'Demonstration' }).click();
  await shot(`deploy-${version}-4`);
  await next.click();
  await button('Ask for Approval').waitFor();
  await shot(`deploy-${version}-5`);
  await button('Ask for Approval').click();
  await button('Withdraw Request').waitFor();
  if (await button('Start Deployment').count()) throw new Error('A deployment can start before it is approved.');
  await shot(`rollout-${version}-waiting`);
  await approver.goto(`${base}/approvals`);
  const request = approver.locator('tbody tr', { hasText: `console ${version}` });
  await request.getByRole('button', { name: 'Approve' }).click();
  await approver.screenshot({ path: `${out}/approve-${version}.png` });
  await approver.locator('dialog').getByRole('button', { name: 'Approve', exact: true }).click();
  await request.getByText('Approved').waitFor();
  await page.reload();
  await button('Start Deployment').click();
  await page.locator('dialog').waitFor();
  await page.waitForTimeout(300);
  await page.screenshot({ path: `${out}/rollout-${version}-confirm.png` });
  await confirm('Start Deployment');
  await page.waitForTimeout(6000);
  await shot(`rollout-${version}-canary`);
  await page.locator('app-page-header').getByText(result).waitFor({ timeout: 180_000 });
  await page.locator('.banner').getByText(banner).waitFor();
  await page.waitForTimeout(1500);
  await shot(`rollout-${version}-end`);
  log(`deployment of ${version}: ${result}`);
}

await signIn('admin', process.env.EDGEAI_DEMO_PASSWORD);
await page.waitForURL(`${base}/`);
log('signed in');

const approver = await open();
const approverPassword = await createUser(`approver${run}`, 'Console Test Approver', 'Release approver');
await signIn(`approver${run}`, approverPassword, approver);
await approver.locator('h1').waitFor();
log('second person signed in');

await publish(good, `2.${run}.0`);
await deploy(`2.${run}.0`, 'Successful', 'Deployment Complete');
await publish(faulty, `2.${run}.1`);
await deploy(`2.${run}.1`, 'Rolled back', 'Fleet Recovered');

const documents = page.locator('app-documents');
await documents.locator('input[type=file]').setInputFiles({ name: 'site-note.txt', mimeType: 'text/plain', buffer: Buffer.from('synthetic note') });
await documents.getByText('site-note.txt').waitFor();
await documents.getByRole('button', { name: 'Delete site-note.txt' }).click();
await confirm('Delete File');
await documents.getByText('No files').waitFor();
log('document added to the deployment and deleted');

await page.goto(`${base}/devices`);
await page.locator('tbody tr a').first().click();
await button('Deploy Model').click();
await page.locator('dialog select[name=version]').selectOption({ index: 1 });
await page.waitForTimeout(300);
await page.screenshot({ path: `${out}/deploy-to-one-device.png` });
await button('Prepare Deployment').click();
await page.waitForURL(/\/deployments\/[0-9a-f-]+$/);
await button('Cancel Deployment').click();
await confirm('Cancel Deployment');
await page.locator('app-page-header').getByText('Cancelled').waitFor();
log('deployment to one device prepared and cancelled');

await page.goto(`${base}/devices/add`);
await page.locator('input[name=address]').fill(`10.0.${run % 250}.${(run % 99) + 1}`);
await page.locator('input[name=platform]').fill('https://10.0.0.1:7443');
await button('Create Start File').click();
await page.getByText('Waiting for the device to register').waitFor();
const [startFile] = await Promise.all([page.waitForEvent('download'), button('Download Start File').click()]);
if (!readFileSync(await startFile.path(), 'utf8').includes('https://10.0.0.1:7443')) throw new Error('The start file does not name the platform.');
await shot('add-device');
log('start file for a new device created');

await page.goto(`${base}/reviews`);
const verdicts = page.getByRole('button', { name: 'Real Fault' });
await page.locator('app-toolbar').waitFor();
await page.waitForTimeout(1500);
if (await verdicts.count()) {
  await verdicts.first().click();
  await page.getByText('Recorded as a real fault').waitFor();
  log('anomaly judged');
} else {
  log('no open anomaly to judge');
}
await shot('reviews');

await page.goto(`${base}/reports`);
const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Download Deployments' }).click()]);
const csv = readFileSync(await file.path(), 'utf8');
if (!csv.includes(`console 2.${run}.0`)) throw new Error('The deployment is missing in the report.');
await shot('reports');
log(`report ${file.suggestedFilename()}: ${csv.trim().split('\n').length - 1} deployments`);

await page.goto(`${base}/organisations`);
await button('New Organisation').first().click();
await page.locator('input[name=name]').fill(`Test plant ${run}`);
await page.locator('input[name=code]').fill(`PLANT-${run}`);
await button('Save Organisation').click();
await page.locator('tbody tr', { hasText: `PLANT-${run}` }).waitFor();
await shot('organisations');
log('organisation created');

await page.goto(`${base}/jobs`);
await page.locator('tbody tr').first().waitFor();
const jobs = await page.locator('tbody app-badge').allTextContents();
if (jobs.some((j) => j.includes('Failed') || j.includes('Late'))) throw new Error(`A background job is not healthy: ${jobs}`);
log(`${jobs.length} background jobs run`);

await page.goto(`${base}/settings`);
const row = page.locator('li', { hasText: 'Results in one upload' });
await row.getByRole('button').click();
const value = page.locator('dialog input[name=value]');
const before = await value.inputValue();
for (const next of [String(Number(before) + 1), before]) {
  if (!(await value.isVisible())) await row.getByRole('button').click();
  await value.fill(next);
  await page.locator('dialog button.primary').click();
  await row.getByText(next, { exact: true }).waitFor();
}
log('setting changed and restored');

await page.goto(`${base}/demo`);
const devices = page.locator('.devices button');
await devices.first().waitFor();
const stopAll = button('Return Everything to Normal');
if (await stopAll.isEnabled()) {
  await stopAll.click();
  await page.locator('.banner.warning').waitFor({ state: 'detached', timeout: 60_000 });
}
for (const title of ['Changing Inputs', 'Failing Predictions', 'Machine Fault', 'Network Loss']) {
  await page.goto(`${base}/demo`);
  await devices.nth(2).click();
  await page.locator('article', { hasText: title }).getByRole('button', { name: 'Start' }).click();
  await page.locator('.banner.warning').getByText('A simulation is running').waitFor();
  await page.waitForTimeout(400);
  await shot(`demo-${title.toLowerCase().replace(' ', '-')}`);
  await stopAll.click();
  await page.locator('.banner.warning').waitFor({ state: 'detached', timeout: 60_000 });
}
log('situations of the demo page started and stopped');

const password = await createUser(`viewer${run}`, 'Console Test Viewer', 'Viewer');
await page.locator('app-user-menu .trigger').click();
await button('Sign Out').click();
await page.locator('input[name=username]').waitFor();
await signIn(`viewer${run}`, password);
await page.locator('h1').waitFor();
await page.waitForTimeout(1500);
await shot('viewer');
log(`viewer signed in, sees: ${(await page.locator('nav a').allTextContents()).map((t) => t.trim()).join(', ') || page.url()}`);

await browser.close();
console.log(problems.length ? problems.join('\n') : 'No failed calls.');
process.exitCode = problems.length ? 1 : 0;
