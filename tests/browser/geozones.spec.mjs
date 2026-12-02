import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('geozones draw holes, edit vertices, cancel, reject stale saves and delete safely', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  const name = 'zone-browser-' + randomUUID().slice(0, 10);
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
    await page.getByRole('link', { name: 'Геозони', exact: true }).click();
    await expect(page.getByRole('listitem')).toHaveCount(2);
    await page.locator('.zone-list button').first().click();
    await expect(page.getByText('Контури: 0', { exact: true })).toBeVisible();
    await page.locator('.zone-list button').last().click();
    await expect(page.locator('.zone-map .leaflet-overlay-pane path')).not.toHaveCount(0);
    await page.getByRole('button', { name: 'Нова геозона' }).click();
    await expect(page.locator('#zone-name')).toHaveValue('Нова геозона');
    await expect(page.getByRole('button', { name: 'Зберегти геозону' })).toBeEnabled();
    await page.locator('#zone-name').fill(name);
    await page.getByRole('button', { name: 'Прямокутник', exact: true }).click();
    const map = page.getByRole('region', { name: 'Карта геозон' });
    await map.click({ position: { x: 180, y: 140 } });
    await map.click({ position: { x: 500, y: 350 } });
    await expect(page.locator('.zone-vertex')).toHaveCount(4);
    await page.getByRole('button', { name: 'Отвір', exact: true }).click();
    await map.click({ position: { x: 260, y: 200 } });
    await map.click({ position: { x: 420, y: 200 } });
    await map.click({ position: { x: 330, y: 280 } });
    await page.getByRole('button', { name: 'Завершити контур' }).click();
    await expect(page.locator('.zone-vertex')).toHaveCount(7);
    const created = page.waitForResponse(r => r.url().endsWith('/api/geozones/0') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Зберегти геозону' }).click();
    const result = await created; expect(result.status(), await result.text()).toBe(200); id = (await result.json()).id;
    await expect(page.locator('.zone-list button').filter({ hasText: name })).toBeVisible();
    const before = await (await context.request.get(`/api/geozones/${id}`)).json();
    expect(JSON.parse(before.shapes).features[0].geometry.coordinates).toHaveLength(2);
    expect((await context.request.put(`/api/geozones/${id}`, { data: before })).status()).toBe(400);
    await page.locator('.zone-map .leaflet-overlay-pane path').first().click({ position: { x: 30, y: 30 } });
    const handle = page.locator('.zone-vertex').first();
    await expect(handle).toBeVisible(); const box = await handle.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2); await page.mouse.down();
    await page.mouse.move(box.x + 25, box.y + 20, { steps: 5 }); await page.mouse.up();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toBeVisible();
    await page.locator('.zone-midpoint').first().click();
    await expect(page.locator('.zone-vertex')).toHaveCount(8);
    await page.locator('#zone-name').fill(name + '-edited');
    await page.screenshot({ path: '.local/screenshots/geozones-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/geozones-mobile.png', fullPage: true });
    await page.getByRole('button', { name: 'Зберегти геозону' }).click();
    await expect(page.getByText('Є незбережені зміни', { exact: true })).toHaveCount(0);
    const after = await (await context.request.get(`/api/geozones/${id}`)).json();
    expect(after.name).toBe(name + '-edited'); expect(after.shapes).not.toBe(before.shapes);
    expect((await context.request.put(`/api/geozones/${id}`, { data: before, headers: await headers() })).status()).toBe(409);
    expect((await context.request.delete(`/api/geozones/${id}`, { headers: { ...await headers(), 'If-Match': before.version } })).status()).toBe(409);
    await page.locator('#zone-name').fill('discard this');
    page.once('dialog', dialog => dialog.accept());
    await page.getByRole('button', { name: 'Скасувати зміни', exact: true }).click();
    await expect(page.locator('#zone-name')).toHaveValue(name + '-edited');
    await page.getByRole('button', { name: 'Видалити геозону' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Ні', exact: true }).click();
    expect((await context.request.get(`/api/geozones/${id}`)).status()).toBe(200);
    await page.getByRole('button', { name: 'Видалити геозону' }).click();
    await page.getByRole('dialog').getByRole('button', { name: 'Так', exact: true }).click();
    await expect(page.getByRole('dialog')).not.toBeVisible();
    expect((await context.request.get(`/api/geozones/${id}`)).status()).toBe(404);
  } finally {
    page.on('dialog', dialog => dialog.accept());
    const list = await context.request.get('/api/geozones');
    if (list.ok()) for (const row of (await list.json()).filter(g => g.id === id || g.name.startsWith(name))) {
      const card = await (await context.request.get(`/api/geozones/${row.id}`)).json();
      await context.request.delete(`/api/geozones/${row.id}`, { headers: { ...await headers(), 'If-Match': card.version } });
    }
  }
});
