// The pictures of the README (docs/screenshots/README.md). Runs only through dev/screenshots.sh, on a fresh throwaway stack.
// "setup" makes the first account (setup code from the app's log, a random password nobody keeps) and a made-up household: areas, chores and
// a year of history, entered through the API. The tests "shot ..." each take one picture into /out/screenshots.
// Every name and text here is invented (SEC-06; scope rule 7: no real tasks or chores).
import { test, expect } from '@playwright/test';
import { createHmac, randomBytes, randomUUID } from 'node:crypto';
import { mkdirSync } from 'node:fs';

const SHOTS = '/out/screenshots';
const AUTH = '/out/auth.json';
const ZONE = 'Europe/Berlin';                     // the account's zone and the browser's zone (playwright.config.mjs)
const API = { 'X-Base': '1', Origin: 'http://127.0.0.1:8080' };   // the base refuses a change without the header and its own origin
const WIDE = { viewport: { width: 1440, height: 1000 } };
const PHONE = { viewport: { width: 375, height: 812 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 };

// ---------- days ----------

const ymdIn = (ms) => new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(ms));
const addDays = (ymd, n) => { const [y, m, d] = ymd.split('-').map(Number); return new Date(Date.UTC(y, m - 1, d + n)).toISOString().slice(0, 10); };
const dow = (ymd) => (new Date(ymd + 'T12:00:00Z').getUTCDay() + 6) % 7;     // 0 Monday .. 6 Sunday
const TODAY = ymdIn(Date.now());
const ago = (n) => addDays(TODAY, -n);

// ---------- the authenticator (RFC 6238, as the base checks it: SHA-1, 6 digits, 30 seconds) ----------

function totp(secret, step = Math.floor(Date.now() / 30000)) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const c of secret.replace(/[\s=]/g, '').toUpperCase()) bits += alphabet.indexOf(c).toString(2).padStart(5, '0');
  const key = Buffer.from(bits.match(/.{8}/g).map((b) => parseInt(b, 2)));
  const counter = Buffer.alloc(8); counter.writeBigUInt64BE(BigInt(step));
  const mac = createHmac('sha1', key).update(counter).digest();
  const o = mac[mac.length - 1] & 15;
  return String((mac.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

// ---------- the made-up household ----------

const AREAS = [['Kitchen', 'coffee', 1], ['Bathroom', 'drop', 4], ['Laundry', 'shirt', 6], ['Garden', 'sun', 2], ['Pets', 'paw', 3]];
// name, area, rule, the last time (days ago), how far one time strays from the rule (days), how much of the year it has been done
const MON = 1, THU = 8;
const CHORES = [
  ['Clean the bathroom', 'Bathroom', { kind: 'after', n: 7, unit: 'day' }, 8, 2, 365],
  ['Clean the litter box', 'Pets', { kind: 'after', n: 3, unit: 'day' }, 5, 1, 200],
  ['Wipe the kitchen counters', 'Kitchen', { kind: 'every', n: 1, unit: 'day' }, 1, 0, 60],
  ['Water the plants', 'Garden', { kind: 'after', n: 4, unit: 'day' }, 4, 1, 300],
  ['Wash the towels', 'Laundry', { kind: 'after', n: 5, unit: 'day' }, 5, 1, 365],
  ['Change the bed sheets', 'Laundry', { kind: 'after', n: 2, unit: 'week' }, 11, 2, 365],
  ['Mow the lawn', 'Garden', { kind: 'after', n: 2, unit: 'week' }, 10, 3, 150],
  ['Take out the bins', 'Kitchen', { kind: 'weekdays', n: 1, unit: 'week', days: MON | THU }, null, 0, 120],
  ['Descale the kettle', 'Kitchen', { kind: 'after', n: 1, unit: 'month' }, 18, 4, 365],
  ['Clean the windows', null, { kind: 'after', n: 3, unit: 'month' }, 40, 10, 365],
];
// a small fixed random source, so every run draws the same history
let seed = 7;
const rand = () => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed / 2147483648; };
const stepOf = (r) => (r.unit === 'month' ? 30 * r.n : r.unit === 'week' ? 7 * r.n : r.n);

/** The days a chore was done over the year: back from the last time in steps of its rule, each a little off. */
function historyOf([, , rule, last, stray, span]) {
  const days = [];
  if (rule.kind === 'weekdays') {
    for (let i = 1; i <= span; i++) { const d = ago(i); if (rule.days & (1 << dow(d))) days.push(d); }
    return days;
  }
  for (let back = last; back <= span; back += stepOf(rule) + Math.round((rand() * 2 - 1) * stray)) days.push(ago(back));
  return days;
}

test('setup', async ({ page }) => {
  mkdirSync(SHOTS, { recursive: true });
  const ok = async (res, what) => { expect(res.status(), what + ': ' + (await res.text().catch(() => ''))).toBeLessThan(300); return res.json().catch(() => ({})); };
  const post = async (url, data, what = url) => ok(await page.request.post(url, { headers: API, data }), what);
  const put = async (url, data, what = url) => ok(await page.request.put(url, { headers: API, data }), what);

  // the first account: the setup code from the log, a throwaway password, the authenticator code computed from the secret
  const code = process.env.SHOTS_SETUP_CODE || '';
  expect(code, 'setup code (dev/screenshots.sh reads it from the log)').not.toBe('');
  const user = 'anna', password = randomBytes(18).toString('base64url');
  const begin = await post('/api/setup/begin', { code, user, password }, 'setup begin');
  await post('/api/setup/finish', { code, user, totp: totp(begin.secret) }, 'setup finish');
  await put('/api/settings/lang', { value: 'en' }, 'language');
  await put('/api/settings/todo.zone', { value: ZONE }, 'zone');

  const areas = {};
  for (const [name, icon, cat] of AREAS) areas[name] = (await post('/api/areas', { name, icon, cat }, name)).id;
  for (const c of CHORES) {
    const [name, area, rule] = c;
    const history = historyOf(c);
    const startsOn = history.length ? history[history.length - 1] : TODAY;
    const chore = await post('/api/chores', { name, areaId: area ? areas[area] : null, ...rule, days: rule.days || 0, startsOn, note: '' }, name);
    // the oldest first, as they happened; the script marks them as ticked off afterwards (only the newest one of the bathroom stays "entered afterwards")
    for (const on of history.reverse()) await post(`/api/chores/${chore.id}/done`, { id: randomUUID(), on }, name + ' ' + on);
  }
  await page.context().storageState({ path: AUTH });
});

/** A page signed in as the account of "setup", in English, light or dark. */
async function open(browser, options, scheme) {
  const context = await browser.newContext({ ...options, colorScheme: scheme, storageState: AUTH });
  await context.addInitScript(() => localStorage.setItem('base.lang', 'en'));
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('response', (r) => { if (r.url().includes('/api/') && r.status() >= 400) errors.push(`${r.status()} ${r.url()}`); });
  return { context, page, errors };
}

/** The picture, once nothing loads any more, no toast stands and nothing sticks out at the right edge (MOBILE-02). */
async function shot(page, errors, name, { fit = false, toast = false } = {}) {
  await page.waitForLoadState('networkidle', { timeout: 10_000 }).catch(() => {});
  if (fit) {
    const { width, height } = page.viewportSize();
    const full = await page.evaluate(() => document.documentElement.scrollHeight);
    if (full > height) await page.setViewportSize({ width, height: full });
  }
  await page.waitForTimeout(800);
  if (!toast) await expect(page.locator('.toast')).toHaveCount(0, { timeout: 15_000 });
  await expect(page.locator('.skeleton')).toHaveCount(0);
  const over = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(over, 'the page is wider than the screen').toBeLessThanOrEqual(0);
  expect(errors).toEqual([]);
  await page.screenshot({ path: `${SHOTS}/${name}.png` });
}

const pictures = [
  // the hero: what is due today, wide and light
  ['today-wide-light', WIDE, 'light', '/#/', { fit: true }],
  ['today-phone-light', PHONE, 'light', '/#/', {}],
  ['today-phone-dark', PHONE, 'dark', '/#/', {}],
  ['chores-wide-dark', WIDE, 'dark', '/#/chores', { fit: true }],
  ['chore-wide-light', WIDE, 'light', '/#/chores/:bathroom', { fit: true }],
  ['chore-phone-dark', PHONE, 'dark', '/#/chores/:bathroom', {}],
  ['chore-phone-light', PHONE, 'light', '/#/chores/:bathroom', {}],
];
for (const [name, options, scheme, path, how] of pictures) {
  test('shot ' + name, async ({ browser }) => {
    const { context, page, errors } = await open(browser, options, scheme);
    let to = path;
    if (path.includes(':bathroom')) {
      const list = await (await page.request.get('/api/chores?limit=100')).json();
      to = path.replace(':bathroom', list.items.find((c) => c.name === 'Clean the bathroom').id);
    }
    await page.goto(to);
    await expect(page.locator('.page-title')).toBeVisible();
    await expect(page.locator('main').getByText('Clean the bathroom').first()).toBeVisible();
    await shot(page, errors, name, how);
    await context.close();
  });
}

test('shot new-chore-phone-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'light');
  await page.goto('/#/chores');
  await expect(page.getByText('Clean the bathroom').first()).toBeVisible();
  await page.locator('.action-bar').getByRole('button', { name: 'New chore' }).click();
  await page.getByLabel('Name', { exact: true }).fill('Defrost the freezer');
  await expect(page.locator('.dialog')).toBeVisible();
  await shot(page, errors, 'new-chore-phone-light');
  await context.close();
});

test('shot ticked-phone-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'light');
  await page.goto('/#/');
  await page.getByRole('button', { name: 'Tick off: Water the plants' }).click();
  await expect(page.locator('.toast')).toBeVisible();
  await shot(page, errors, 'ticked-phone-light', { toast: true });
  await context.close();
});

// pictures for looking at the phone layout (not in the README): the settings, entering afterwards, and the undo of a removal
test('shot settings-phone-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'light');
  await page.goto('/#/settings');
  await expect(page.getByRole('heading', { name: 'Areas' })).toBeVisible();
  await expect(page.getByText('Bathroom').first()).toBeVisible();
  await shot(page, errors, 'settings-phone-light', { fit: true });
  await context.close();
});

/** The detail page of the bathroom chore. */
async function bathroom(page) {
  const list = await (await page.request.get('/api/chores?limit=100')).json();
  await page.goto('/#/chores/' + list.items.find((c) => c.name === 'Clean the bathroom').id);
  await expect(page.locator('main').getByText('Clean the bathroom').first()).toBeVisible();
}

test('shot later-phone-dark', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'dark');
  await bathroom(page);
  await page.getByRole('button', { name: 'Enter afterwards' }).click();
  await expect(page.locator('.dialog')).toBeVisible();
  await expect(page.getByLabel('Day')).toBeVisible();
  await shot(page, errors, 'later-phone-dark');
  await context.close();
});

test('shot removal-undone-phone-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'light');
  await bathroom(page);
  const total = async () => (await (await page.request.get(page.url().replace(/.*#\/chores\//, '/api/chores/'))).json()).chore.total;
  const before = await total();
  await page.getByRole('button', { name: 'Remove' }).first().click();
  await page.locator('.dialog').getByRole('button', { name: 'Remove' }).click();
  await expect(page.locator('.toast')).toContainText('Completion removed');
  expect(await total()).toBe(before - 1);
  await page.locator('.toast').getByRole('button', { name: 'Undo' }).click();
  await expect.poll(total).toBe(before);
  await expect(page.locator('.dialog')).toHaveCount(0);
  await shot(page, errors, 'removal-undone-phone-light');
  await context.close();
});
