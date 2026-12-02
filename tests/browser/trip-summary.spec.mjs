import {selectReportItem} from './report-tree-helper.mjs';
import { test, expect } from '@playwright/test';

test('remaining legacy reports show summaries and stops, export and print', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME || !process.env.TRACKNET_EDIT_VEHICLE_ID, 'Run Test-Login.ps1.');
  await page.goto('/'); await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME); await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD); await page.locator('input[type=submit]').click(); await expect(page).toHaveURL('http://localhost:4200/monitoring');
  const vehicle = (await (await context.request.get('/api/monitoring')).json()).vehicles.find(v => v.id === Number(process.env.TRACKNET_EDIT_VEHICLE_ID));
  for (const [path, view] of [['vehicles-trip-report','daily'],['vehicles-period-trip-report','summary'],['vehicles-period-trip-stops','stops']]) {
    await page.goto(`/reports/${path}`); await expect(page.getByLabel('Вид звіту')).toHaveValue(view);
    await selectReportItem(page,vehicle.name); await page.getByLabel('Дата', { exact: true }).fill('2001-12-15');
    if (view === 'daily') await expect(page.getByRole('tab', { name: 'Період', exact: true })).toBeDisabled();
    const show = page.getByRole('button', { name: 'Сформувати звіт', exact: true });
    const response = page.waitForResponse(r => r.url().includes('/api/reports/trips?')); await show.click(); const data = await (await response).json();
    expect(data.view).toBe(view); expect(data.summary).toHaveLength(1); expect(data.summary[0].distanceMeters).toBe(600);
    expect(data.totals[0]).toMatchObject({ averageSpeed: 12.5, maxSpeed: 20 });
    expect(data.summary[0].begin).toBe('2001-12-15T00:00:00'); expect(data.summary[0].end).toBe('2001-12-15T00:12:00');
    if (view === 'stops') { expect(data.rows.map(r => r.kind)).toEqual(['stop']); await expect(page.getByRole('table', { name: 'Поїздки і стоянки', exact: true }).locator('tbody tr')).toHaveCount(1); }
    else await expect(page.getByRole('table', { name: 'Зведення транспорту' }).locator('tbody tr')).toHaveCount(1);
    const download = page.waitForEvent('download'); await page.getByRole('button', { name: 'Сформувати Excel файл', exact: true }).click(); expect((await download).suggestedFilename()).toMatch(/\.xlsx$/);
    await page.evaluate(() => { window.printCalled = false; window.print = () => { window.printCalled = true; }; });
    await page.getByRole('button', { name: 'Друк', exact: true }).click(); await expect.poll(() => page.evaluate(() => window.printCalled)).toBe(true);
    await page.emulateMedia({ media: 'print' }); await expect(page.locator('.report-controls')).toBeHidden(); await page.screenshot({ path: `.local/screenshots/${view}-report-print.png`, fullPage: true }); await page.emulateMedia({ media: 'screen' });
    await page.setViewportSize({ width: 375, height: 812 }); expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375); await page.setViewportSize({ width: 1280, height: 900 });
    if (view === 'summary') {
      await page.getByRole('tab', { name: 'Період', exact: true }).click(); await page.getByLabel('Час закінчення', { exact: true }).fill('2001-12-16');
      const period = page.waitForResponse(r => r.url().includes('/api/reports/trips?')); await show.click(); expect((await (await period).json()).summary[0].distanceMeters).toBe(800);
    }
  }
  const base = `/api/reports/trips?from=2001-12-15&vehicles=${vehicle.id}`;
  expect((await context.request.get(`${base}&to=2001-12-16&view=daily`)).status()).toBe(400);
  expect((await context.request.get(`${base}&to=2001-12-15&view=unknown`)).status()).toBe(400);
});
