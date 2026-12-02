import {selectReportItem} from './report-tree-helper.mjs';
import { test, expect } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';

test('geozone stops preview day and period, export Excel, print and reject stale or denied requests', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_EDIT_VEHICLE_ID, 'Run Test-Login.ps1.');
  const name = 'stop-report-' + randomUUID().slice(0, 8); let zone;
  async function headers() { await context.request.get('/api/auth/csrf'); return { 'X-XSRF-TOKEN': decodeURIComponent((await context.cookies()).find(c => c.name === 'XSRF-TOKEN').value) }; }
  await page.goto('/'); await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME); await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD); await page.locator('input[type=submit]').click(); await expect(page).toHaveURL('http://localhost:4200/monitoring');
  try {
    const draft = await (await context.request.get('/api/geozones/0')).json();
    const shapes = JSON.stringify({ type: 'FeatureCollection', features: [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[[30,50],[31,50],[31,51],[30,51],[30,50]]] } }] });
    const created = await context.request.put('/api/geozones/0', { headers: await headers(), data: { ...draft, name, shapes } }); expect(created.status()).toBe(200); zone = (await created.json()).id;
    const vehicle = (await (await context.request.get('/api/monitoring')).json()).vehicles.find(v => v.id === Number(process.env.TRACKNET_EDIT_VEHICLE_ID));
    const response = await context.request.get(`/api/reports/geozone-stops?from=2001-12-15&to=2001-12-16&vehicles=${vehicle.id}&zones=${zone}`);
    expect(response.status()).toBe(200); expect(response.headers()['cache-control']).toBe('no-store');
    const data = await response.json(); expect(data.rows).toHaveLength(1);
    expect(data.rows[0]).toMatchObject({ begin: '2001-12-15T00:05:00', end: '2001-12-15T00:11:00', durationSeconds: 360, openStart: false, openEnd: false });
    expect(data.quality[0]).toMatchObject({ points: 11, invalidPoints: 0, gaps: 1 });
    expect((await context.request.get(`/api/reports/geozone-stops?from=2001-12-15&to=2001-12-16&vehicles=${vehicle.id}&zones=2147483647`)).status()).toBe(404);
    await page.goto('/reports/geozone-stops');
    await selectReportItem(page,name); await selectReportItem(page,vehicle.name);
    await page.getByLabel('Дата', { exact: true }).fill('2001-12-15'); await page.getByRole('button', { name: 'Сформувати звіт', exact: true }).click();
    const output = page.getByRole('region', { name: 'Готовий звіт' });
    await expect(output.locator('.totals')).toHaveText('Стоянки по зонах: 1 · Тривалість: 0:06:00'); await expect(page.getByRole('table', { name: 'Стоянки в геозонах' }).locator('tbody tr')).toHaveCount(1);
    await page.getByRole('tab', { name: 'Період', exact: true }).click(); await expect(output).toHaveCount(0);
    await page.getByLabel('Час закінчення', { exact: true }).fill('2001-12-16'); await page.getByRole('button', { name: 'Сформувати звіт', exact: true }).click();
    await expect(output.locator('.totals')).toHaveText('Стоянки по зонах: 1 · Тривалість: 0:06:00'); await expect(page.getByRole('table', { name: 'Стоянки в геозонах' }).locator('tbody tr')).toHaveCount(1);
    await page.screenshot({ path: '.local/screenshots/geozone-stop-report-desktop.png', fullPage: true });
    await page.setViewportSize({ width: 375, height: 812 }); expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.screenshot({ path: '.local/screenshots/geozone-stop-report-mobile.png', fullPage: true });
    const downloading = page.waitForEvent('download'); await page.getByRole('button', { name: 'Сформувати Excel файл', exact: true }).click();
    const download = await downloading; expect(download.suggestedFilename()).toBe('geozone-stops-2001-12-15-2001-12-16.xlsx');
    await download.saveAs('.local/geozone-stop-report-test.xlsx'); const bytes = await readFile('.local/geozone-stop-report-test.xlsx'); expect(bytes.subarray(0,2).toString()).toBe('PK'); expect(bytes.length).toBeGreaterThan(5000);
    await page.evaluate(() => { window.print = () => { window.printCalled = true; }; });
    await page.getByRole('button', { name: 'Друк', exact: true }).click(); await expect.poll(() => page.evaluate(() => window.printCalled)).toBe(true);
    await page.setViewportSize({ width: 1280, height: 900 }); await page.emulateMedia({ media: 'print' });
    await expect(page.locator('.report-controls')).toBeHidden(); await expect(output).toBeVisible();
    await page.screenshot({ path: '.local/screenshots/geozone-stop-report-print.png', fullPage: true }); await page.emulateMedia({ media: 'screen' });
    await page.getByLabel('Час закінчення', { exact: true }).fill('2002-02-01'); await page.getByRole('button', { name: 'Сформувати звіт', exact: true }).click(); await expect(page.getByRole('alert')).toContainText('31 дня');
    await page.getByRole('tab', { name: 'День', exact: true }).click(); await page.getByLabel('Дата', { exact: true }).fill('2001-12-14'); await page.getByRole('button', { name: 'Сформувати звіт', exact: true }).click();
    await expect(output.getByText('Стоянок у геозонах за цей період немає.', { exact: true })).toBeVisible();
    const empty = await (await context.request.get(`/api/reports/geozone-stops?from=2001-12-14&to=2001-12-14&vehicles=${vehicle.id}&zones=${zone}`)).json();
    let release; const gate = new Promise(resolve => { release = resolve; }); let started; const incoming = new Promise(resolve => { started = resolve; });
    await page.route('**/api/reports/geozone-stops?*', async route => { started(); await gate; try { await route.fulfill({ json: empty }); } catch {} });
    await page.getByRole('button', { name: 'Сформувати звіт', exact: true }).click(); await incoming;
    await page.getByLabel('Дата', { exact: true }).fill('2001-12-15'); release(); await expect(output).toHaveCount(0); await page.unroute('**/api/reports/geozone-stops?*');
    await page.route('**/api/reports/geozone-stops?*', route => route.fulfill({ status: 403 }));
    await page.getByRole('button', { name: 'Сформувати Excel файл', exact: true }).click(); await expect(page.getByRole('alert')).toContainText('Недостатньо прав'); await expect(output).toHaveCount(0);
    await expect(page.getByRole('treeitem', { name: vehicle.name, exact: true })).toHaveCount(0);
  } finally {
    if (zone) { const card = await (await context.request.get(`/api/geozones/${zone}`)).json(); expect((await context.request.delete(`/api/geozones/${zone}`, { headers: { ...await headers(), 'If-Match': card.version } })).status()).toBe(204); }
  }
});
