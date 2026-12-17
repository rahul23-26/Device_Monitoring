// Performs the main work of the console in the installed Chrome against a running platform with devices:
// upload + package + sign + verify + test + release, a rollout approved by a second person that succeeds, a faulty
// version that is rolled back, documents, anomaly review, reports, an organisation, a user with one role, and a changed
// setting. Uses synthetic models only.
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
  page.on('response', (r) => r.status() >= 400 && problems.push(`${page.url()}: ${r.request().method()} ${r.url()} ${r.status()}`));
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
  await button('New user').click();
  await page.locator('input[name=fullName]').fill(fullName);
  await page.locator('input[name=username]').fill(username);
  await page.locator('input[name=email]').fill(`${username}@example.test`);
  await page.locator('dialog label', { hasText: role }).locator('input').check();
  await shot(`user-${role}`);
  await button('Save user').click();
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
  await page.locator('input[name=version]').fill(version);
  await page.locator('.drop input').setInputFiles(unique(file, version));
  await page.locator('input[accept=".json"]').setInputFiles(baseline);
  await page.getByRole('button', { name: 'Upload, package and sign' }).click();
  await page.locator('.steps li.done').nth(3).waitFor();
  await shot(`upload-${version}`);
  await page.getByRole('link', { name: 'Open version' }).click();
  await button(`Test version ${version}`).click();
  await page.locator('dialog').getByText('generated samples').waitFor({ timeout: 60_000 });
  await shot(`test-${version}`);
  await page.getByRole('button', { name: 'Close' }).click();
  await button('Release').click();
  await page.locator('dialog').waitFor({ timeout: 2000 }).then(() => confirm('Release')).catch(() => undefined);
  await page.getByRole('link', { name: 'Deploy', exact: true }).waitFor();
  log(`version ${version} uploaded, packaged, signed, verified, tested and released`);
}

async function deploy(version, result) {
  await page.getByRole('link', { name: 'Deploy', exact: true }).click();
  await page.locator('input[name=name]').fill(`console ${version}`);
  await button('Next').click();
  await page.locator('fieldset .choice input[type=checkbox]').first().check();
  await button('Next').click();
  await page.locator('input[name=window]').fill('20');
  await button('Next').click();
  await button('Check devices').click();
  await button('Ask for approval').click();
  await button('Withdraw request').waitFor();
  if (await button('Start').count()) throw new Error('A rollout can start before it is approved.');
  await shot(`rollout-${version}-waiting`);
  await approver.goto(`${base}/approvals`);
  const request = approver.locator('tbody tr', { hasText: `console ${version}` });
  await request.getByRole('button', { name: 'Approve' }).click();
  await approver.screenshot({ path: `${out}/approve-${version}.png` });
  await approver.locator('dialog').getByRole('button', { name: 'Approve', exact: true }).click();
  await request.getByText('Approved').waitFor();
  await page.reload();
  await button('Start').click();
  await confirm('Start rollout');
  await page.locator('.stages').waitFor();
  await page.waitForTimeout(6000);
  await shot(`rollout-${version}-canary`);
  await page.locator('app-page-header').getByText(result).waitFor({ timeout: 180_000 });
  await page.waitForTimeout(1500);
  await shot(`rollout-${version}-end`);
  log(`campaign of ${version}: ${result}`);
}

await signIn('admin', process.env.EDGEAI_DEMO_PASSWORD);
await page.waitForURL(`${base}/`);
log('signed in');

const approver = await open();
const approverPassword = await createUser(`approver${run}`, 'Console Test Approver', 'ReleaseApprover');
await signIn(`approver${run}`, approverPassword, approver);
await approver.locator('h1').waitFor();
log('second person signed in');

await publish(good, `2.${run}.0`);
await deploy(`2.${run}.0`, 'Successful');
await publish(faulty, `2.${run}.1`);
await deploy(`2.${run}.1`, 'Rolled back');

const documents = page.locator('app-documents');
await documents.locator('input[type=file]').setInputFiles({ name: 'site-note.txt', mimeType: 'text/plain', buffer: Buffer.from('synthetic note') });
await documents.getByText('site-note.txt').waitFor();
await documents.getByRole('button', { name: 'Delete site-note.txt' }).click();
await confirm('Delete file');
await documents.getByText('No files').waitFor();
log('document added to the rollout and deleted');

await page.goto(`${base}/reviews`);
const verdicts = page.getByRole('button', { name: 'Real fault' });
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
const [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'Download Rollouts' }).click()]);
const csv = readFileSync(await file.path(), 'utf8');
if (!csv.includes(`console 2.${run}.0`)) throw new Error('The rollout is missing in the report.');
await shot('reports');
log(`report ${file.suggestedFilename()}: ${csv.trim().split('\n').length - 1} rollouts`);

await page.goto(`${base}/organisations`);
await button('New organisation').click();
await page.locator('input[name=name]').fill(`Test plant ${run}`);
await page.locator('input[name=code]').fill(`PLANT-${run}`);
await button('Save organisation').click();
await page.locator('tbody tr', { hasText: `PLANT-${run}` }).waitFor();
await shot('organisations');
log('organisation created');

await page.goto(`${base}/jobs`);
await page.locator('tbody tr').first().waitFor();
const jobs = await page.locator('tbody app-badge').allTextContents();
if (jobs.some((j) => j.includes('Failed') || j.includes('Late'))) throw new Error(`A background job is not healthy: ${jobs}`);
log(`${jobs.length} background jobs run`);

await page.goto(`${base}/settings`);
const row = page.locator('tr', { hasText: 'telemetry.max_batch_size' });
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

const password = await createUser(`viewer${run}`, 'Console Test Viewer', 'Viewer');
await page.locator('app-user-menu .trigger').click();
await button('Sign out').click();
await page.locator('input[name=username]').waitFor();
await signIn(`viewer${run}`, password);
await page.locator('h1').waitFor();
await page.waitForTimeout(1500);
await shot('viewer');
log(`viewer signed in, sees: ${(await page.locator('nav a').allTextContents()).map((t) => t.trim()).join(', ') || page.url()}`);

await browser.close();
console.log(problems.length ? problems.join('\n') : 'No failed calls.');
process.exitCode = problems.length ? 1 : 0;
