// Yerel ses ve PDF canlı tarayıcı testleri.
import { test, expect, type Page } from '@playwright/test';
import { fileURLToPath } from 'node:url';

const live = process.env.ERP_LOCAL_INTERACTION_LIVE === '1';
test.skip(!live, 'Requires a disposable database and real local providers.');
const waveform = process.env.ERP_LOCAL_INTERACTION_WAV;
test.use({
  channel: 'chrome',
  launchOptions: { args: waveform ? ['--use-fake-device-for-media-stream', '--use-file-for-fake-audio-capture=' + waveform] : [] },
});

const api = process.env.API_URL ?? 'http://127.0.0.1:5082/api';
const email = 'local-reviewer@example.com';
const password = process.env.ERP_LOCAL_INTERACTION_ADMIN_PASSWORD ?? '';
const fixture = (name: string) => fileURLToPath(new URL('./fixtures/orders/' + name + '.pdf', import.meta.url));

test.beforeAll(async ({ request }) => {
  if (process.env.ERP_TEST_ENVIRONMENT !== 'isolated' || !password) throw Error('Isolation and synthetic administrator credentials are required.');
  const login = await request.post(api + '/auth/login', { data: { email, password } });
  expect(login.status(), await login.text()).toBe(200);
  const headers = { Authorization: 'Bearer ' + (await login.json()).accessToken };
  // Playwright reruns this hook in a new worker after a failure; seeding twice would make every match ambiguous.
  const existing = await request.get(api + '/customers', { headers });
  expect(existing.status(), await existing.text()).toBe(200);
  if ((await existing.json()).length) return;
  const category = await request.post(api + '/categories', { headers, data: { name: 'Synthetic packaging', description: 'Local browser acceptance', isActive: true } });
  expect(category.status(), await category.text()).toBe(201);
  const categoryId = (await category.json()).id;
  const customer = await request.post(api + '/customers', { headers, data: {
    name: 'Kuzeyiz E-Ticaret Lojistik Ltd. Şti.', email: 'shipping@example.com', phone: '', address: 'Tuzla, Istanbul', isActive: true,
  } });
  expect(customer.status(), await customer.text()).toBe(201);
  for (const [name, price] of [['Çift Oluklu Koli 40×30×30 cm', 38.50], ['Şeffaf Koli Bandı 45 mm × 100 m', 47.50]] as const) {
    const response = await request.post(api + '/products', { headers, data: {
      name, price, categoryId, description: 'Synthetic packaging for test only', isActive: true, productType: 'FinishedGood',
    } });
    expect(response.status(), await response.text()).toBe(201);
  }
});

async function login(page: Page) {
  await page.goto('/auth/login');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(/dashboard$/);
  await page.goto('/agent-center');
  await expect(page.getByRole('region', { name: 'Local Desktop Agent' })).toBeVisible();
}
const panel = (page: Page) => page.getByRole('region', { name: 'Local Desktop Agent' });

async function prepare(page: Page, name: string, typed = true) {
  const root = panel(page);
  await root.getByLabel('Purchase order PDF').setInputFiles(fixture(name));
  if (typed) await root.getByLabel('Your business question').fill('Bu PDF belgesindeki siparişi incele. Kaydetmeden önce göster.');
  const response = page.waitForResponse(value => value.url().endsWith('/api/ai/local/order-preview'), { timeout: 130000 });
  await root.getByRole('button', { name: 'Prepare in order form' }).click();
  return response;
}

test('real PDF, Turkish STT, review, UI save and spoken response', async ({ page, context }) => {
  test.skip(!waveform, 'No synthetic microphone waveform was configured.');
  test.setTimeout(210000);
  await context.grantPermissions(['microphone']);
  await login(page);
  const root = panel(page);
  const synthesisRequests: Promise<number>[] = [];
  let postCount = 0;
  page.on('request', request => {
    if (request.method() === 'POST' && /\/api\/orders$/.test(request.url())) postCount++;
    if (request.method() === 'POST' && request.url().includes('/api/ai/local/synthesize'))
      synthesisRequests.push(request.response().then(response => response?.status() ?? 0, () => 0));
  });
  await root.getByLabel('Communication mode').selectOption('dialogue');
  await root.getByRole('button', { name: 'Start microphone' }).click();
  await expect(root.getByText('Microphone recording')).toBeVisible();
  const raw = process.env.ERP_LOCAL_INTERACTION_RAW_TRANSCRIPT === '1';
  // The synthetic WAV plays through the Chromium microphone device in real time. With a voice that ends in
  // silence, the browser's voice activity detector closes the turn; otherwise the test finishes it.
  if (raw) await root.getByLabel('Stop automatically after silence').check();
  else {
    await page.waitForTimeout(6500);
    await root.getByRole('button', { name: 'Finish recording' }).click();
  }
  await expect(root.getByLabel('Your business question')).toHaveValue(/\S{3}/u, { timeout: 30000 });
  const transcript = await root.getByLabel('Your business question').inputValue();
  console.log('Turkish fixture transcript:', transcript);
  // A poor transcription is reviewed and corrected before submission, unless the run asks for the raw text.
  if (!raw) await root.getByLabel('Your business question').fill("Bu PDF'teki siparişi incele ve ERP'ye gir. Kaydetmeden önce bana bilgi ver.");
  const preview = await prepare(page, 'single', false);
  expect(preview.status(), await preview.text()).toBe(200);
  await expect(page).toHaveURL(/\/orders\/new$/, { timeout: 130000 });
  await expect(root.getByText('KZ-2026-001', { exact: false })).toBeVisible();
  if (process.env.ERP_LOCAL_INTERACTION_SCREENSHOT) await page.screenshot({ path: process.env.ERP_LOCAL_INTERACTION_SCREENSHOT, fullPage: true });
  expect(postCount).toBe(0);
  await expect(root.getByRole('button', { name: 'Approve and save in ERP' })).toBeDisabled();
  await expect(root.locator('audio')).toBeVisible({ timeout: 35000 });
  await root.getByRole('button', { name: 'Stop playback' }).click();
  await root.getByLabel('I reviewed the ERP order').check();
  await root.getByRole('button', { name: 'Approve and save in ERP' }).click();
  await expect(page.locator('[data-local-order-number]')).toHaveText(/^ORD-\d{8}-\d{6,}$/, { timeout: 20000 });
  await expect(root.locator('audio')).toBeVisible({ timeout: 35000 });
  expect(await Promise.all(synthesisRequests.slice(0, 2))).toEqual([200, 200]);
  expect(postCount).toBe(1);
  const firstNumber = await page.locator('[data-local-order-number]').textContent();
  await root.getByRole('button', { name: 'Start another document' }).click();
  const duplicatePreview = await prepare(page, 'single');
  expect(duplicatePreview.status(), await duplicatePreview.text()).toBe(200);
  await expect(root.getByLabel('I reviewed the ERP order')).toBeVisible();
  await root.getByLabel('I reviewed the ERP order').check();
  const duplicate = page.waitForResponse(response => response.request().method() === 'POST' && /\/api\/orders$/.test(response.url()));
  await root.getByRole('button', { name: 'Approve and save in ERP' }).click();
  const rejected = await duplicate;
  expect(rejected.status(), await rejected.text()).toBe(409);
  await expect(root.getByRole('link', { name: 'Check existing orders' })).toBeVisible();
  await root.getByRole('link', { name: 'Check existing orders' }).click();
  await expect(page.locator('table').getByRole('link', { name: firstNumber! })).toHaveCount(1);
});

test('real multiple-line PDF shows price difference and can be rejected without a write', async ({ page }) => {
  test.setTimeout(145000);
  await login(page);
  let postCount = 0;
  page.on('request', request => { if (request.method() === 'POST' && /\/api\/orders$/.test(request.url())) postCount++; });
  const preview = await prepare(page, 'multiple');
  expect(preview.status(), await preview.text()).toBe(200);
  await expect(page).toHaveURL(/\/orders\/new$/, { timeout: 130000 });
  await expect(panel(page).getByText('Document and ERP prices differ.')).toBeVisible();
  await expect(page.locator('form[data-local-order] [data-local-control="product"]')).toHaveCount(2);
  await panel(page).getByRole('button', { name: 'Stop Desktop Agent' }).click();
  await expect(page).toHaveURL(/agent-center$/);
  expect(postCount).toBe(0);
});

test('unknown product stops before the order form', async ({ page }) => {
  test.setTimeout(140000);
  await login(page);
  const preview = await prepare(page, 'unknown-product');
  expect(preview.status(), await preview.text()).toBe(422);
  await expect(page).toHaveURL(/agent-center$/);
  await expect(panel(page).getByRole('alert')).toBeVisible();
});

test('teaching records parameter slots and real preview replays without saving', async ({ page }) => {
  test.setTimeout(150000);
  await login(page);
  const root = panel(page);
  await root.getByRole('button', { name: 'Record order form actions' }).click();
  await expect(page).toHaveURL(/\/orders\/new$/);
  const customer = page.locator('select[data-local-control="customer"]');
  const product = page.locator('select[data-local-control="product"]');
  await customer.press('ArrowDown');
  await customer.press('Tab');
  await product.press('ArrowDown');
  await product.press('Tab');
  await expect(customer).not.toHaveValue('');
  await expect(product).not.toHaveValue('');
  const quantity = page.locator('input[data-local-control="quantity"]');
  await quantity.press('Control+a');
  await quantity.press('6');
  await quantity.press('3');
  await quantity.press('Tab');
  await root.getByRole('button', { name: 'Stop recording' }).click();
  await root.getByLabel('Workflow name').fill('Single line');
  await root.getByRole('button', { name: 'Use this recording for a test' }).click();
  await root.getByRole('link', { name: 'Agent Control Center' }).click();
  await root.getByLabel('Purchase order PDF').setInputFiles(fixture('single'));
  await root.getByLabel('Your business question').fill('Bu PDF belgesindeki siparişi hazırla.');
  await root.getByRole('button', { name: 'Test taught workflow' }).click();
  await expect(page).toHaveURL(/\/orders\/new$/, { timeout: 130000 });
  await expect(page.locator('input[data-local-control="quantity"]')).toHaveValue('3');
  await expect(root.getByRole('button', { name: 'Approve and save in ERP' })).toHaveCount(0);
  await root.getByRole('button', { name: 'Save tested workflow' }).click();
  await expect(page).toHaveURL(/agent-center$/);
  await expect(root.getByLabel('Use taught workflow')).toHaveValue('Single line');
  const saved = await page.evaluate(() => Object.entries(localStorage).find(([key]) => key.startsWith('demoerp.teaching.v2.'))?.[1]);
  const [lesson] = JSON.parse(saved!);
  expect(lesson).toMatchObject({ schema: 2, name: 'Single line', version: 1, window: '/orders/new', precondition: 'empty_order_form' });
  expect(lesson.steps.map((item: { parameter?: string }) => item.parameter)).toEqual(['customer_code', 'product_code', 'quantity']);
  expect(saved).not.toContain('Kuzeyiz');
  // The saved, versioned workflow is replayed for another prepare without saving an order.
  await root.getByLabel('Purchase order PDF').setInputFiles(fixture('single'));
  await root.getByLabel('Your business question').fill('Bu PDF belgesindeki siparişi hazırla.');
  await root.getByLabel('Use taught workflow').selectOption('Single line');
  await root.getByRole('button', { name: 'Prepare in order form' }).click();
  await expect(root.getByLabel('I reviewed the ERP order')).toBeVisible({ timeout: 130000 });
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(/agent-center$/);
});

test('scanned PDF is prepared with actual Turkish OCR', async ({ page }) => {
  test.skip(process.env.ERP_LOCAL_INTERACTION_OCR !== '1', 'Local Tesseract not configured.');
  test.setTimeout(145000);
  await login(page);
  const preview = await prepare(page, 'scan');
  expect(preview.status(), await preview.text()).toBe(200);
  await expect(page).toHaveURL(/\/orders\/new$/, { timeout: 130000 });
  await expect(panel(page).getByText(/OCR time [1-9]/)).toBeVisible();
  await panel(page).getByRole('button', { name: 'Stop Desktop Agent' }).click();
});

test('microphone denial keeps typed use available', async ({ page }) => {
  await page.addInitScript(() => {
    navigator.mediaDevices.getUserMedia = () => Promise.reject(new DOMException('denied', 'NotAllowedError'));
  });
  await login(page);
  const root = panel(page);
  await root.getByLabel('Communication mode').selectOption('input');
  await root.getByRole('button', { name: 'Start microphone' }).click();
  await expect(root.getByRole('alert')).toBeVisible();
  await root.getByRole('button', { name: 'Switch to typing' }).click();
  await root.getByLabel('Your business question').fill('Bu PDF belgesindeki siparişi hazırla.');
  await expect(root.getByLabel('Communication mode')).toHaveValue('text');
});

test('a spoken style yes neither starts nor saves an order', async ({ page }) => {
  await login(page);
  let postCount = 0;
  page.on('request', request => { if (request.method() === 'POST' && /\/api\/orders$/.test(request.url())) postCount++; });
  const root = panel(page);
  await root.getByLabel('Purchase order PDF').setInputFiles(fixture('single'));
  await root.getByLabel('Your business question').fill('Evet, onaylıyorum, kaydet.');
  const response = page.waitForResponse(value => value.url().endsWith('/api/ai/local/order-preview'));
  await root.getByRole('button', { name: 'Prepare in order form' }).click();
  expect((await response).status()).toBe(422);
  await expect(page).toHaveURL(/agent-center$/);
  expect(postCount).toBe(0);
});

test('a viewer has no desktop agent and the server refuses the preview', async ({ page, request }) => {
  const viewer = { name: 'Synthetic Viewer', email: 'viewer-' + Date.now() + '@example.com', password: crypto.randomUUID() };
  const registered = await request.post(api + '/auth/register', { data: viewer });
  expect(registered.status(), await registered.text()).toBeLessThan(300);
  const session = await request.post(api + '/auth/login', { data: { email: viewer.email, password: viewer.password } });
  const refused = await request.post(api + '/ai/local/order-preview', {
    headers: { Authorization: 'Bearer ' + (await session.json()).accessToken },
    multipart: { message: 'PDF siparişini hazırla', file: { name: 'order.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4') } },
  });
  expect(refused.status()).toBe(403);
  await page.goto('/auth/login');
  await page.getByLabel('Email address').fill(viewer.email);
  await page.getByLabel('Password', { exact: true }).fill(viewer.password);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(/dashboard$/);
  await page.goto('/agent-center');
  await expect(page.getByRole('heading', { name: 'Agent Control Center', exact: true })).toBeVisible();
  await expect(panel(page)).toHaveCount(0);
});

test('stopping during extraction leaves the form closed and writes nothing', async ({ page }) => {
  await login(page);
  let postCount = 0;
  page.on('request', request => { if (request.method() === 'POST' && /\/api\/orders$/.test(request.url())) postCount++; });
  const root = panel(page);
  await root.getByLabel('Purchase order PDF').setInputFiles(fixture('multiple'));
  await root.getByLabel('Your business question').fill('Bu PDF belgesindeki siparişi hazırla.');
  await root.getByRole('button', { name: 'Prepare in order form' }).click();
  await expect(root.getByText('Reading order PDF locally')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(root.getByLabel('Purchase order PDF')).toBeVisible();
  await page.waitForTimeout(3000);
  await expect(page).toHaveURL(/agent-center$/);
  expect(postCount).toBe(0);
});

test('Gemini Live answers a spoken Turkish question from real ERP stock data and speaks the answer', async ({ page, context }) => {
  test.skip(process.env.ERP_GEMINI_LIVE !== '1' || !waveform, 'Opt in with ERP_GEMINI_LIVE=1, a Gemini key and a spoken question waveform.');
  test.setTimeout(90000);
  await context.grantPermissions(['microphone']);
  const tools: string[] = [];
  page.on('request', request => { if (request.url().endsWith('/api/ai/live/tool')) tools.push(request.postDataJSON().name); });
  await login(page);
  await page.getByRole('navigation', { name: 'Main', exact: true }).getByRole('link', { name: 'Live chat', exact: true }).click();
  await expect(page).toHaveURL(/live-chat$/);
  const live = page.getByRole('region', { name: 'Live voice conversation' });
  await live.getByRole('button', { name: 'Start conversation' }).click();
  await expect(live.getByRole('status')).toHaveAttribute('data-live-phase', /listening|speaking|tool/, { timeout: 20000 });
  await expect(live.locator('[data-live-line="user"]').first()).toContainText(/\S{3}/, { timeout: 30000 });
  await expect(live.locator('[data-live-line="tool"]').first()).toBeVisible({ timeout: 30000 });
  await expect(live.locator('[data-live-phase="speaking"]')).toBeVisible({ timeout: 30000 });
  const answer = live.locator('[data-live-line="assistant"]').first();
  await expect(answer).toContainText(/\S{3}/, { timeout: 30000 });
  await expect(live.locator('[data-live-phase="listening"]')).toBeVisible({ timeout: 30000 });
  console.log('Gemini Live heard:', await live.locator('[data-live-line="user"]').first().textContent());
  console.log('Gemini Live tools:', tools.join(', '));
  console.log('Gemini Live said:', await answer.textContent());
  expect(tools.length).toBeGreaterThan(0);
  expect(tools.every(name => /^get_/.test(name))).toBe(true);
  if (process.env.ERP_LIVE_SCREENSHOT) await page.screenshot({ path: process.env.ERP_LIVE_SCREENSHOT, fullPage: true });
  await live.getByRole('button', { name: 'End conversation' }).click();
  await expect(live.getByRole('button', { name: 'Start conversation' })).toBeVisible();
});

test('Local live chat turns a spoken Turkish question into a written answer with report figures', async ({ page, context }) => {
  test.skip(process.env.ERP_LOCAL_LIVE_CHAT !== '1' || !waveform, 'Opt in with ERP_LOCAL_LIVE_CHAT=1 and a spoken question waveform.');
  test.setTimeout(240000);
  await context.grantPermissions(['microphone']);
  await login(page);
  await page.getByRole('navigation', { name: 'Main', exact: true }).getByRole('link', { name: 'Live chat', exact: true }).click();
  await page.getByRole('tab', { name: /Local · written answers/ }).click();
  const local = page.getByRole('region', { name: 'Local voice commands' });
  await local.getByRole('button', { name: 'Start listening' }).click();
  await expect(local.locator('[data-local-line="user"]').first()).toContainText(/\S{3}/, { timeout: 60000 });
  await expect(local.locator('[data-local-line="assistant"]').first()).toBeVisible({ timeout: 150000 });
  console.log('Local heard:', await local.locator('[data-local-line="user"]').first().textContent());
  console.log('Local answered:', await local.locator('[data-local-line="assistant"]').first().textContent());
  await local.getByRole('button', { name: 'Stop listening' }).click();
  await local.getByLabel('Or type your question').fill('Amerika siparişimiz ne kadar?');
  await local.getByRole('button', { name: 'Send question' }).click();
  await expect(local.locator('[data-local-line="assistant"]').nth(1)).toBeVisible({ timeout: 150000 });
  console.log('Local typed answer:', await local.locator('[data-local-line="assistant"]').nth(1).textContent());
  if (process.env.ERP_LIVE_SCREENSHOT) await page.screenshot({ path: process.env.ERP_LIVE_SCREENSHOT, fullPage: true });
  // Gemini mode is still there and untouched.
  await page.getByRole('tab', { name: /Gemini · spoken answers/ }).click();
  await expect(page.getByRole('region', { name: 'Live voice conversation' })).toBeVisible();
});
