// Opens every screen in the installed Chrome, reports page errors and failed calls, and saves a screenshot of each.
//   EDGEAI_DEMO_PASSWORD=... node e2e/screens.mjs <output folder> [base url] [light|dark] [width] [en|hi]
import { mkdirSync } from 'node:fs';
import { chromium } from 'playwright-core';

const [out = 'screens', base = 'http://localhost:4200', theme = 'light', width = '1440', language = 'en'] = process.argv.slice(2);
const pages = ['/', '/models', '/models/upload', 'model', '/devices', '/devices/groups', '/devices/enrolment', '/devices/add', 'device', '/deployments', '/deployments/new', 'campaign', 'faulty', '/rollouts', '/deployments/rollbacks', '/approvals', '/telemetry', '/performance', '/drift', '/reviews', '/reports', '/users', '/organisations', '/connections', '/jobs', '/demo', '/help', '/audit', '/settings', '/notifications', '/account', '/no-such-page'];
mkdirSync(out, { recursive: true });
const browser = await chromium.launch({ channel: 'chrome' });
const context = await browser.newContext({ viewport: { width: Number(width), height: 900 }, colorScheme: theme, ignoreHTTPSErrors: true });
await context.addInitScript((l) => localStorage.setItem('edgeai.language', l), language);
const page = await context.newPage();
const problems = [];
const notes = [];
page.on('pageerror', (e) => problems.push(`${page.url()}: ${e.message}`));
// Not every installation offers the agent package for download; the page then asks for the address.
const optional = (url) => url.endsWith('/downloads/agents.json');
page.on('console', (m) => m.type() === 'error' && !optional(m.location().url) && problems.push(`${page.url()}: ${m.text()}`));
page.on('response', (r) => r.status() >= 400 && !optional(r.url()) && problems.push(`${page.url()}: ${r.request().method()} ${r.url()} ${r.status()}`));

await page.goto(`${base}/login`);
await page.locator('input[name=username]').waitFor();
await page.waitForTimeout(700);
await page.screenshot({ path: `${out}/login.png` });
await page.locator('input[name=username]').fill(process.env.EDGEAI_DEMO_USER ?? 'admin');
await page.locator('input[name=password]').fill(process.env.EDGEAI_DEMO_PASSWORD);
await page.locator('form button.primary').click();
await page.waitForURL(`${base}/`);

const first = async (list, text = '') => {
  await page.goto(base + list);
  const link = page.locator('tbody tr', { hasText: text }).locator('a').first();
  await link.waitFor();
  return link.getAttribute('href');
};
const details = { model: await first('/models'), device: await first('/devices'), campaign: await first('/deployments', /Successful|सफल/), faulty: await first('/deployments/rollbacks') };
for (const target of pages) {
  await page.goto(base + (details[target] ?? target));
  await page.locator('h1, .state strong').first().waitFor();
  await page.waitForTimeout(900);
  const extra = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
  if (extra > 0) problems.push(`${target}: ${extra}px wider than the window`);
  const cut = await page.evaluate(() => [...document.querySelectorAll('main *, header *, aside *, nav *')].filter((e) => e.childElementCount === 0 && e.textContent.trim() && e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).overflowX !== 'visible').map((e) => e.textContent.trim().slice(0, 60)));
  if (cut.length) notes.push(`${target}: cut text: ${[...new Set(cut)].join(' | ')}`);
  await page.screenshot({ path: `${out}/${target.replace(/\W+/g, '-').replace(/^-/, '') || 'dashboard'}.png`, fullPage: true });
}
await browser.close();
if (notes.length) console.log(notes.join('\n'));
console.log(problems.length ? problems.join('\n') : 'No errors on any screen.');
process.exitCode = problems.length ? 1 : 0;
