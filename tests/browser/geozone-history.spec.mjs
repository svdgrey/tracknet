import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('geozone history counts day and period transitions, preserves refresh and clears stale results', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_EDIT_VEHICLE_ID, 'Run Test-Login.ps1.');
  const name = 'zone-history-' + randomUUID().slice(0, 8); let zone;
  const shapes = JSON.stringify({ type: 'FeatureCollection', features: [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[[30.0005, 50.0005], [30.0025, 50.0005], [30.0025, 50.0025], [30.0005, 50.0025], [30.0005, 50.0005]]] } }] });
  async function headers() {
    await context.request.get('/api/auth/csrf');
    return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
  }
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#ecebe7"/></svg>' }));
  await page.goto('/'); await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME); await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD); await page.locator('input[type=submit]').click(); await expect(page).toHaveURL('http://localhost:4200/');
  try {
    const draft = await (await context.request.get('/api/geozones/0')).json();
    const created = await context.request.put('/api/geozones/0', { headers: await headers(), data: { ...draft, name, shapes } });
    expect(created.status()).toBe(200); zone = (await created.json()).id;
    const id = process.env.TRACKNET_EDIT_VEHICLE_ID;
    const vehicle = (await (await context.request.get('/api/monitoring')).json()).vehicles.find(v => v.id === Number(id));
    const response = await context.request.get(`/api/monitoring/vehicles/${id}/geozone-history?from=2001-12-15&to=2001-12-15&zoneId=${zone}`);
    expect(response.status()).toBe(200); expect(response.headers()['cache-control']).toBe('no-store');
    const day = await response.json(); expect(day.events.map(e => e.kind)).toEqual(['enter', 'exit']);
    expect(day.events[0].previousTime).toBe('2001-12-15T00:00:00'); expect(day.events[0].time).toBe('2001-12-15T00:01:00');
    expect((await context.request.get(`/api/monitoring/vehicles/${id}/geozone-history?from=2001-12-15&to=2001-12-15&zoneId=2147483647`)).status()).toBe(404);
    await page.goto('/monitoring'); await page.getByRole('searchbox').fill(vehicle.name); await page.locator('.vehicle-tree button').click();
    await page.getByRole('button', { name: 'Історія геозон', exact: true }).click();
    const panel = page.getByRole('region', { name: 'Історія геозон', exact: true });
    await panel.getByLabel('Дата', { exact: true }).fill('2001-12-15'); await panel.getByLabel('Геозона', { exact: true }).selectOption(String(zone), { timeout: 5000 });
    const show = panel.getByRole('button', { name: 'Показати історію геозон', exact: true });
    await show.click(); await expect(panel.locator('.summary')).toContainText('В’їзди: 1 · Виїзди: 1');
    await expect(panel.locator('.zone-event')).toHaveCount(2); await panel.locator('.zone-event').last().click();
    await expect(page.locator('.geozone-history-event')).toHaveCount(1); await expect(page.locator('.leaflet-popup')).toContainText(name);
    await page.getByRole('button', { name: 'Оновити', exact: true }).click(); await expect(page.getByRole('button', { name: 'Оновити', exact: true })).toBeEnabled();
    await expect(panel.locator('.summary')).toContainText('В’їзди: 1');
    await panel.getByRole('tab', { name: 'Період', exact: true }).click(); await expect(page.locator('.geozone-history-event')).toHaveCount(0);
    await panel.getByLabel('По', { exact: true }).fill('2001-12-16'); await show.click();
    await expect(panel.locator('.summary')).toContainText('В’їзди: 2 · Виїзди: 1'); await expect(panel.locator('.zone-event')).toHaveCount(3);
    await expect(panel.locator('summary')).toHaveText(['2001-12-16', '2001-12-15']);
    await panel.locator('.zone-event').first().click();
    await page.screenshot({ path: '.local/screenshots/geozone-history-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/geozone-history-mobile.png', fullPage: true });
    await panel.getByLabel('По', { exact: true }).fill('2002-02-01'); await show.click(); await expect(panel.getByRole('alert')).toContainText('31 дня');
    await panel.getByRole('tab', { name: 'День', exact: true }).click(); await panel.getByLabel('Дата', { exact: true }).fill('2001-12-14');
    await show.click(); await expect(panel.getByText('За цей період позицій немає.', { exact: true })).toBeVisible();
    let release; const gate = new Promise(resolve => { release = resolve; }); let started; const incoming = new Promise(resolve => { started = resolve; });
    await page.route('**/api/monitoring/vehicles/*/geozone-history?*', async route => { started(); await gate; try { await route.fulfill({ json: day }); } catch {} });
    await panel.getByLabel('Дата', { exact: true }).fill('2001-12-15'); await show.click(); await incoming;
    await panel.getByLabel('Дата', { exact: true }).fill('2001-12-16'); release();
    await expect(panel.locator('.summary')).toHaveCount(0); await expect(page.locator('.geozone-history-event')).toHaveCount(0);
    await page.unroute('**/api/monitoring/vehicles/*/geozone-history?*'); await show.click();
    await expect(panel.locator('.summary')).toContainText('В’їзди: 1 · Виїзди: 0'); await panel.locator('.zone-event').click();
    await page.route('**/api/monitoring', route => route.fulfill({ status: 403 }));
    await page.getByRole('button', { name: 'Оновити', exact: true }).click();
    await expect(panel).toHaveCount(0); await expect(page.locator('.geozone-history-event')).toHaveCount(0);
  } finally {
    if (zone) {
      const card = await (await context.request.get(`/api/geozones/${zone}`)).json();
      expect((await context.request.delete(`/api/geozones/${zone}`, { headers: { ...await headers(), 'If-Match': card.version } })).status()).toBe(204);
    }
  }
});
