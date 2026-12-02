import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

async function open(page) {
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#ecebe7"/></svg>' }));
  await page.goto('/');
  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  await page.getByRole('link', { name: 'Маршрути', exact: true }).click();
  await page.getByRole('button', { name: 'Новий маршрут' }).click();
  await expect(page.locator('#zone-name')).toHaveValue('Новий маршрут');
  await expect(page.getByRole('button', { name: 'Зберегти маршрут' })).toBeEnabled();
}
async function headers(context) {
  await context.request.get('/api/auth/csrf');
  return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
}

test('local Nominatim finds Kyiv streets and adds persistent named route points', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || process.env.TRACKNET_TEST_NOMINATIM !== '1', 'Run Test-Login.ps1 -Geocoding with local Nominatim.');
  const name = 'address-browser-' + randomUUID().slice(0, 10); let id;
  try {
    await open(page); await page.locator('#zone-name').fill(name);
    await page.locator('#address-query').fill('Хрещатик, Київ');
    const response = page.waitForResponse(r => r.url().endsWith('/api/geocoding/search'));
    await page.locator('#address-query').press('Enter');
    const found = await response; expect(found.status(), await found.text()).toBe(200);
    const results = await found.json(); expect(results.length).toBeGreaterThan(0);
    await expect(page.locator('.address-results')).toContainText('Хрещатик');
    await page.getByRole('button', { name: 'Показати на карті', exact: true }).first().click();
    await expect(page.locator('.route-point')).toHaveCount(0);
    await page.screenshot({ path: '.local/screenshots/geocoding-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/geocoding-mobile.png', fullPage: true });
    await page.getByRole('button', { name: 'Додати точку', exact: true }).first().click();
    await expect(page.locator('.route-point')).toHaveCount(1);
    await expect(page.getByRole('textbox', { name: 'Назва точки 1', exact: true })).toHaveValue(results[0].name);
    await page.locator('#address-query').fill('Володимирська, Київ');
    await page.getByRole('button', { name: 'Знайти адресу' }).click();
    await page.getByRole('button', { name: 'Додати точку', exact: true }).first().click();
    await expect(page.locator('.route-point')).toHaveCount(2);
    if (process.env.TRACKNET_TEST_OSRM === '1') await expect(page.locator('.road-route')).toHaveCount(1);
    const saved = page.waitForResponse(r => r.url().endsWith('/api/saved-routes/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти маршрут' }).click();
    const result = await saved; expect(result.status()).toBe(200); id = (await result.json()).id;
    const card = await (await context.request.get(`/api/saved-routes/${id}`)).json();
    const points = JSON.parse(card.data); expect(points).toHaveLength(2);
    expect(points[0]).toMatchObject({ name: results[0].name, latLng: { lat: results[0].lat, lng: results[0].lng } });
    expect((await context.request.post('/api/geocoding/search', { data: { query: 'Київ' } })).status()).toBe(400);
    expect((await context.request.post('/api/geocoding/search', { data: { query: 'a' }, headers: await headers(context) })).status()).toBe(400);
  } finally {
    page.on('dialog', d => d.accept());
    const list = await context.request.get('/api/saved-routes');
    if (list.ok()) for (const row of (await list.json()).filter(r => r.id === id || r.name === name)) {
      const card = await (await context.request.get(`/api/saved-routes/${row.id}`)).json();
      await context.request.delete(`/api/saved-routes/${row.id}`, { headers: { ...await headers(context), 'If-Match': card.version } });
    }
  }
});

test('address search is explicit, ignores old responses and clears on revoked access', async ({ page }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run Test-Login.ps1.');
  let calls = 0; let release; let arrived;
  const pending = new Promise(resolve => { arrived = resolve; });
  await page.route('**/api/geocoding/search', async route => {
    calls++; const query = route.request().postDataJSON().query;
    if (query === 'slow') { arrived(); await new Promise(resolve => { release = resolve; }); }
    try {
      if (query === 'empty') await route.fulfill({ json: [] });
      else if (query === 'fail') await route.fulfill({ status: 502, json: { message: 'Сервіс пошуку адрес тимчасово недоступний.' } });
      else if (query === 'denied') await route.fulfill({ status: 403 });
      else await route.fulfill({ json: [{ name: query === 'slow' ? 'OLD RESULT' : '<img src=x onerror=alert(1)>', lat: 50.45, lng: 30.52 }] });
    } catch { /* Cancelled request. */ }
  });
  try {
    await open(page);
    await page.locator('#address-query').fill('slow'); expect(calls).toBe(0);
    await page.getByRole('button', { name: 'Знайти адресу' }).click(); await pending;
    await page.locator('#address-query').fill('empty');
    await page.locator('#address-query').press('Enter');
    await expect(page.getByText('Адрес не знайдено. Уточніть запит або перевірте покриття карти.')).toBeVisible();
    release(); await expect(page.locator('.address-results')).toHaveCount(0);
    await page.locator('#address-query').fill('fail'); await page.locator('#address-query').press('Enter');
    await expect(page.getByRole('alert')).toHaveText('Сервіс пошуку адрес тимчасово недоступний.');
    await page.locator('#address-query').fill('safe'); await page.locator('#address-query').press('Enter');
    await expect(page.locator('.address-results')).toContainText('<img src=x onerror=alert(1)>');
    await expect(page.locator('.address-results img')).toHaveCount(0);
    await page.getByRole('button', { name: 'Додати точку', exact: true }).click();
    await expect(page.locator('.route-point')).toHaveCount(1);
    await page.locator('#address-query').fill('denied'); await page.locator('#address-query').press('Enter');
    await expect(page.getByRole('alert')).toHaveText('Недостатньо прав для маршрутів.');
    await expect(page.locator('.route-point')).toHaveCount(0);
    await expect(page.locator('#address-query')).toHaveCount(0);
  } finally { release?.(); }
});
