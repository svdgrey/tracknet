import { test, expect } from '@playwright/test';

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
  const map = page.getByRole('region', { name: 'Карта маршрутів' });
  await map.click({ position: { x: 420, y: 140 } });
  await map.click({ position: { x: 530, y: 210 } });
}

test('local OSRM calculates real Kyiv roads through authenticated API', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || process.env.TRACKNET_TEST_OSRM !== '1', 'Run Test-Login.ps1 -Routing with local OSRM.');
  await open(page);
  await expect(page.locator('.road-route')).toHaveCount(1);
  await expect(page.locator('.routing-toolbar strong')).toContainText('хв');
  await page.locator('.route-instructions summary').click();
  await expect(page.locator('.route-instructions li')).not.toHaveCount(0);
  await page.getByRole('button', { name: 'Показати маршрут' }).click();
  const mapBox = await page.locator('.zone-map').boundingBox();
  const cardBox = await page.locator('.layout-content .card').boundingBox();
  expect(mapBox.y + mapBox.height).toBeLessThanOrEqual(cardBox.y + cardBox.height);
  await page.screenshot({ path: '.local/screenshots/osrm-desktop.png', fullPage: true });
  await page.setViewportSize({ width: 375, height: 812 });
  await page.getByRole('button', { name: 'Показати маршрут' }).click();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({ path: '.local/screenshots/osrm-mobile.png', fullPage: true });
  await context.request.get('/api/auth/csrf');
  const token = decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value);
  const response = await context.request.post('/api/routing/route', { headers: { 'X-XSRF-TOKEN': token }, data: { points: [{ lat: 50.45, lng: 30.52 }, { lat: 50.46, lng: 30.53 }] } });
  expect(response.status(), await response.text()).toBe(200);
  const route = await response.json(); expect(route.coordinates.length).toBeGreaterThan(2); expect(route.distance).toBeGreaterThan(100); expect(route.duration).toBeGreaterThan(0);
  expect((await context.request.post('/api/routing/route', { data: { points: [] } })).status()).toBe(400);
  const noRoute = await context.request.post('/api/routing/route', { headers: { 'X-XSRF-TOKEN': token }, data: { points: [{ lat: 0, lng: 0 }, { lat: 0, lng: 1 }] } });
  expect(noRoute.status()).toBe(422);
});

test('road recalculation clears stale geometry, handles failures and revoked access', async ({ page }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run Test-Login.ps1.');
  const response = { coordinates: [[30.52, 50.45], [30.53, 50.46]], distance: 1200, duration: 180, steps: [{ name: '<img src=x onerror=alert(1)>', type: 'turn', modifier: 'right', exit: null, distance: 1200, duration: 180 }] };
  let mode = 'ok'; let release; let arrived;
  const pending = new Promise(resolve => { arrived = resolve; });
  await page.route('**/api/routing/route', async route => {
    const current = mode;
    if (current === 'slow') { arrived(); await new Promise(resolve => { release = resolve; }); }
    try {
      if (current === 'fail') await route.fulfill({ status: 502, json: { message: 'Сервіс розрахунку тимчасово недоступний.' } });
      else if (current === 'denied') await route.fulfill({ status: 403 });
      else await route.fulfill({ json: { ...response, distance: current === 'slow' ? 999999 : 1200 } });
    } catch { /* A newer request may have cancelled this response. */ }
  });
  try {
    await open(page);
    await expect(page.locator('.road-route')).toHaveCount(1);
    await page.locator('.route-instructions summary').click();
    await expect(page.locator('.route-instructions li')).toContainText('<img src=x onerror=alert(1)>');
    await expect(page.locator('.route-instructions img')).toHaveCount(0);
    mode = 'slow'; await page.getByRole('button', { name: 'Розрахувати маршрут' }).click(); await pending;
    await expect(page.locator('.road-route')).toHaveCount(0);
    mode = 'fail'; await page.getByRole('button', { name: 'Перемістити точку 2 вгору' }).click();
    await expect(page.getByRole('alert')).toHaveText('Сервіс розрахунку тимчасово недоступний.');
    release();
    await expect(page.locator('.road-route')).toHaveCount(0);
    await expect(page.locator('.routing-toolbar strong')).toHaveCount(0);
    mode = 'ok'; await page.getByRole('button', { name: 'Розрахувати маршрут' }).click();
    await expect(page.locator('.road-route')).toHaveCount(1);
    await expect(page.locator('.routing-toolbar strong')).toContainText('3 хв');
    mode = 'denied'; await page.getByRole('button', { name: 'Розрахувати маршрут' }).click();
    await expect(page.getByRole('alert')).toHaveText('Недостатньо прав для маршрутів.');
    await expect(page.locator('.road-route')).toHaveCount(0);
    await expect(page.locator('.route-point')).toHaveCount(0);
  } finally { release?.(); }
});
