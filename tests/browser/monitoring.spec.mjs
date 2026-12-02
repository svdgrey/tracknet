import {setTransportTags} from './tag-search-helper.mjs';
import { monitoringAction } from './monitoring-action.mjs';
import { test, expect } from '@playwright/test';

test('monitoring shows visible positions, filters groups, escapes names and clears revoked data', async ({ page, context }) => {
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run scripts/Test-Login.ps1.');
  // No automated tile traffic to public OSM servers. This fixture tests rendering and layout offline.
  await page.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"><rect width="256" height="256" fill="#eae8df"/><path d="M0 60H256M50 0V256M0 190H256M190 0V256" stroke="#fff" stroke-width="8"/><text x="70" y="120" fill="#999" font-size="14">Тестова карта</text></svg>' }));
  await page.goto('/');
  await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME);
  await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD);
  await page.locator('input[type=submit]').click();
  await expect(page).toHaveURL('http://localhost:4200/monitoring');
  const snapshot = await (await context.request.get('/api/monitoring')).json();
  const valid = v => v.latitude !== null && v.longitude !== null && Math.abs(v.latitude) <= 90 && Math.abs(v.longitude) <= 180;
  await page.getByRole('link', { name: 'Моніторинг', exact: true }).click();
  await expect(page.locator('.legacy-breadcrumb')).toBeVisible();
  await expect(page.locator('.leaflet-marker-icon')).toHaveCount(snapshot.vehicles.filter(valid).length);
  await expect(page.getByRole('listitem')).toHaveCount(snapshot.vehicles.length);
  await expect(page.locator('.leaflet-control-attribution')).toContainText('OpenStreetMap');
  const group = snapshot.groups.find(g => snapshot.memberships.some(m => m.groupId === g.id));
  await page.locator('.groups button').filter({ hasText: group.name }).first().click();
  const ids = snapshot.memberships.filter(m => m.groupId === group.id).map(m => m.vehicleId);
  await expect(page.getByRole('listitem')).toHaveCount(ids.length);
  await expect(page.locator('.leaflet-marker-icon')).toHaveCount(snapshot.vehicles.filter(v => ids.includes(v.id) && valid(v)).length);
  await page.getByRole('button', { name: /Увесь транспорт/ }).click();
  const vehicle = snapshot.vehicles.find(v => v.id === Number(process.env.TRACKNET_EDIT_VEHICLE_ID));
  await setTransportTags(page, [vehicle.name]);
  await expect(page.getByRole('listitem')).toHaveCount(1);
  await page.locator('app-transport-tree .vehicle').click(); await page.locator('.position-details>summary').click();
  await expect(page.getByRole('region', { name: 'Остання позиція' })).toContainText('50, 30');
  await expect(page.locator('.leaflet-popup-content')).toContainText(vehicle.name);
  await page.screenshot({ path: '.local/screenshots/monitoring-desktop.png', fullPage: true });
  await page.setViewportSize({ width: 375, height: 812 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({ path: '.local/screenshots/monitoring-mobile.png', fullPage: true });
  const malformed = { ...snapshot, groups: [], memberships: [], vehicles: [
    { ...vehicle, id: 2147483000, name: '<img src=x onerror="window.badName=true">', latitude: 0, longitude: 0 },
    { ...vehicle, id: 2147483001, name: 'Bad coordinate', latitude: 91 },
    { ...vehicle, id: 2147483002, name: 'No coordinate', latitude: null }
  ] };
  await page.route('**/api/monitoring', route => route.fulfill({ json: malformed }));
  await setTransportTags(page, []);
  await monitoringAction(page, 'Оновити');
  await expect(page.getByRole('listitem')).toHaveCount(3);
  await expect(page.locator('.leaflet-marker-icon')).toHaveCount(1);
  await page.locator('app-transport-tree .vehicle').filter({ hasText: '<img src=x' }).click();
    await expect(page.locator('.leaflet-popup-content')).toHaveCount(1);
  await expect(page.locator('.leaflet-popup-content')).toContainText('<img src=x');
  expect(await page.evaluate(() => window.badName)).toBeUndefined();
  await page.unroute('**/api/monitoring');
  await page.route('**/api/monitoring', route => route.fulfill({ status: 403, json: {} }));
  await monitoringAction(page, 'Оновити');
  await expect(page.getByRole('alert')).toHaveText('Недостатньо прав для перегляду карти.');
  await expect(page.locator('.leaflet-marker-icon')).toHaveCount(0);
  await expect(page.locator('.leaflet-popup-content')).toHaveCount(0);
  await expect(page.getByRole('listitem')).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'Остання позиція' })).toHaveCount(0);
});
