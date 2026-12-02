import { monitoringAction } from './monitoring-action.mjs';
import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test('monitoring geozones toggle, refresh edits and deletion, isolate invalid geometry and clear on denial', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run Test-Login.ps1.');
  const name = 'zone-map-' + randomUUID().slice(0, 8) + '<img src=x onerror="window.badZone=true">'; let id;
  const shapes = JSON.stringify({ type: 'FeatureCollection', features: [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[[30.50, 50.44], [30.54, 50.44], [30.54, 50.47], [30.50, 50.47], [30.50, 50.44]]] } }] });
  async function headers() {
    await context.request.get('/api/auth/csrf');
    return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) };
  }
  async function refresh() {
    const response = page.waitForResponse(r => r.url().endsWith('/api/monitoring'));
    await monitoringAction(page, 'Оновити'); await response;
    await expect(page.getByRole('button',{name:'Оновити',exact:true,includeHidden:true})).toBeEnabled();
  }
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#ecebe7"/></svg>' }));
  await page.goto('/'); await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME); await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD); await page.locator('input[type=submit]').click(); await expect(page).toHaveURL('http://localhost:4200/monitoring');
  try {
    const draft = await (await context.request.get('/api/geozones/0')).json();
    const created = await context.request.put('/api/geozones/0', { headers: await headers(), data: { ...draft, name, shapes } });
    expect(created.status()).toBe(200); id = (await created.json()).id;
    await page.getByRole('link', { name: 'Моніторинг', exact: true }).click();
    await expect(page.locator(`.geozone-${id}`)).toHaveCount(1);
    await page.locator('.geozone-controls summary').click();
    await page.getByRole('button', { name: 'Показати геозону ' + name, exact: true }).click();
    await page.locator(`.geozone-${id}`).hover({ position: { x: 10, y: 10 } });
    await expect(page.locator('.leaflet-tooltip')).toContainText(name);
    await expect(page.locator('.leaflet-tooltip img')).toHaveCount(0);
    expect(await page.evaluate(() => window.badZone)).toBeUndefined();
    await page.getByRole('checkbox', { name: 'Показувати геозони', exact: true }).uncheck();
    await expect(page.locator('.monitoring-geozone')).toHaveCount(0);
    await page.getByRole('checkbox', { name: 'Показувати геозони', exact: true }).check();
    await page.getByRole('checkbox', { name: 'Геозона: ' + name, exact: true }).uncheck();
    await refresh(); await expect(page.locator(`.geozone-${id}`)).toHaveCount(0);
    await page.getByRole('checkbox', { name: 'Геозона: ' + name, exact: true }).check();
    await page.getByRole('searchbox').fill('no-transport-matches');
    await expect(page.locator('.leaflet-marker-icon')).toHaveCount(0);
    await expect(page.locator(`.geozone-${id}`)).toHaveCount(1);
    await page.screenshot({ path: '.local/screenshots/monitoring-geozones-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.getByRole('button', { name: 'Показати геозону ' + name, exact: true }).click();
    await page.screenshot({ path: '.local/screenshots/monitoring-geozones-mobile.png', fullPage: true });
    const before = await (await context.request.get(`/api/geozones/${id}`)).json();
    const pathBefore = await page.locator(`.geozone-${id}`).getAttribute('d');
    expect((await context.request.put(`/api/geozones/${id}`, { headers: await headers(), data: { ...before, name: name + '-updated', shapes: shapes.replaceAll('30.54', '30.56') } })).status()).toBe(200);
    await refresh();
    await expect(page.getByRole('checkbox', { name: 'Геозона: ' + name + '-updated', exact: true })).toBeChecked();
    await expect(page.locator(`.geozone-${id}`)).not.toHaveAttribute('d', pathBefore);
    const card = await (await context.request.get(`/api/geozones/${id}`)).json();
    expect((await context.request.delete(`/api/geozones/${id}`, { headers: { ...await headers(), 'If-Match': card.version } })).status()).toBe(204);
    await refresh(); await expect(page.locator(`.geozone-${id}`)).toHaveCount(0);
    const snapshot = await (await context.request.get('/api/monitoring')).json();
    await page.route('**/api/monitoring', route => route.fulfill({ json: { ...snapshot, geozones: [{ id: 999999, name: 'Valid', shapes }, { id: 999998, name: 'Broken', shapes: null }, { id: 999997, name: 'Empty', shapes: '{"type":"FeatureCollection","features":[]}' }] } }));
    await refresh(); await expect(page.locator('.geozone-999999')).toHaveCount(1);
    await expect(page.getByText('Некоректні межі геозони.')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Показати геозону Empty', exact: true })).toBeDisabled();
    await page.unroute('**/api/monitoring');
    await page.route('**/api/monitoring', route => route.fulfill({ status: 403 }));
    await refresh(); await expect(page.getByRole('alert')).toHaveText('Недостатньо прав для перегляду карти.');
    await expect(page.locator('.monitoring-geozone')).toHaveCount(0);
    await expect(page.locator('.geozone-row')).toHaveCount(0);
    await expect(page.locator('.leaflet-tooltip')).toHaveCount(0);
  } finally {
    const list = await context.request.get('/api/geozones');
    if (list.ok()) for (const row of (await list.json()).filter(g => g.id === id || g.name.startsWith(name))) {
      const card = await (await context.request.get(`/api/geozones/${row.id}`)).json();
      await context.request.delete(`/api/geozones/${row.id}`, { headers: { ...await headers(), 'If-Match': card.version } });
    }
  }
});
