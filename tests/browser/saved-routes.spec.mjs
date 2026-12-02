import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('saved routes edit ordered waypoints, preserve metadata and reject stale writes', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  const name = 'route-browser-' + randomUUID().slice(0, 10);
  const headers = async () => {
    await context.request.get('/api/auth/csrf');
    return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
  };
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#ecebe7"/><path d="M0 60H256M60 0V256" stroke="white" stroke-width="6"/></svg>' }));
  await page.goto('/');
  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  let id;
  try {
    await page.getByRole('link', { name: 'Маршрути', exact: true }).click();
    await page.getByRole('button', { name: 'Новий маршрут' }).click();
    await expect(page.locator('#zone-name')).toHaveValue('Новий маршрут');
    await expect(page.getByRole('button', { name: 'Зберегти маршрут' })).toBeEnabled();
    await page.locator('#zone-name').fill(name);
    const map = page.getByRole('region', { name: 'Карта маршрутів' });
    await map.click({ position: { x: 180, y: 150 } });
    await map.click({ position: { x: 300, y: 210 } });
    await map.click({ position: { x: 450, y: 280 } });
    await expect(page.locator('.route-point')).toHaveCount(3);
    await page.getByRole('textbox', { name: 'Назва точки 1', exact: true }).fill('Start');
    await page.getByRole('textbox', { name: 'Назва точки 2', exact: true }).fill('Middle');
    await page.getByRole('button', { name: 'Перемістити точку 2 вгору' }).click();
    await expect(page.getByRole('textbox', { name: 'Назва точки 1', exact: true })).toHaveValue('Middle');
    await page.getByRole('button', { name: 'Видалити точку 3', exact: true }).click();
    const handle = await page.locator('.route-point').first().boundingBox();
    await page.mouse.move(handle.x + 12, handle.y + 12); await page.mouse.down();
    await page.mouse.move(handle.x + 40, handle.y + 35, { steps: 5 }); await page.mouse.up();
    const created = page.waitForResponse(r => r.url().endsWith('/api/saved-routes/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти маршрут' }).click();
    const result = await created; expect(result.status(), await result.text()).toBe(200); id = (await result.json()).id;
    await expect(page.locator('.zone-list button').filter({ hasText: name })).toBeVisible();
    const before = await (await context.request.get(`/api/saved-routes/${id}`)).json();
    const points = JSON.parse(before.data); expect(points).toHaveLength(2); expect(points.map(p => p.name)).toEqual(['Middle', 'Start']);
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: before })).status()).toBe(400);
    points[0].options = { allowUTurn: true, legacy: 'preserved' };
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: { ...before, data: JSON.stringify(points) }, headers: await headers() })).status()).toBe(200);
    const refreshed = page.waitForResponse(r => r.url().endsWith(`/api/saved-routes/${id}`) && r.request().method() === 'GET');
    await page.getByRole('button', { name: 'Оновити', exact: true }).click();
    await refreshed;
    await expect(page.getByRole('button', { name: 'Зберегти маршрут' })).toBeEnabled();
    await page.locator('#zone-name').fill(name + '-edited');
    await page.getByRole('spinbutton', { name: 'Широта точки 1', exact: true }).fill('50.45');
    await page.getByRole('spinbutton', { name: 'Широта точки 1', exact: true }).blur();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Показати маршрут' }).click();
    await page.screenshot({ path: '.local/screenshots/saved-routes-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    await page.getByRole('button', { name: 'Показати маршрут' }).click();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/saved-routes-mobile.png', fullPage: true });
    const saved = page.waitForResponse(r => r.url().endsWith(`/api/saved-routes/${id}`) && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти маршрут' }).click();
    expect((await saved).status()).toBe(200);
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toHaveCount(0);
    const after = await (await context.request.get(`/api/saved-routes/${id}`)).json();
    expect(after.name).toBe(name + '-edited'); expect(JSON.parse(after.data)[0].options).toEqual(points[0].options);
    expect(JSON.parse(after.data)[0].latLng.lat).toBe(50.45);
    expect((await context.request.put(`/api/saved-routes/${id}`, { data: before, headers: await headers() })).status()).toBe(409);
    expect((await context.request.delete(`/api/saved-routes/${id}`, { headers: { ...await headers(), 'If-Match': before.version } })).status()).toBe(409);
    await page.locator('#zone-name').fill('discard'); page.once('dialog', dialog => dialog.accept());
    await page.getByRole('button', { name: 'Скасувати зміни' }).click();
    await expect(page.locator('#zone-name')).toHaveValue(name + '-edited');
    await page.getByRole('button', { name: 'Видалити маршрут', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Ні', exact: true }).click();
    expect((await context.request.get(`/api/saved-routes/${id}`)).status()).toBe(200);
    await page.getByRole('button', { name: 'Видалити маршрут', exact: true }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Так', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect((await context.request.get(`/api/saved-routes/${id}`)).status()).toBe(404);
  } finally {
    page.on('dialog', dialog => dialog.accept());
    const list = await context.request.get('/api/saved-routes');
    if (list.ok()) for (const row of (await list.json()).filter(r => r.id === id || r.name.startsWith(name))) {
      const card = await (await context.request.get(`/api/saved-routes/${row.id}`)).json();
      await context.request.delete(`/api/saved-routes/${row.id}`, { headers: { ...await headers(), 'If-Match': card.version } });
    }
  }
});
