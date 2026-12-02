import { test, expect } from '@playwright/test';

test('sensors keep legacy card layout, clear on selection and revoke access', async ({ page }) => {
  await page.route('**/api/auth/me', r => r.fulfill({ json: { id: 1, firstname: 'Тест', lastname: '', rights: { map: { view: true } } } }));
  await page.route('**/api/monitoring/vehicles/*/address',r=>r.fulfill({json:{latitude:null,longitude:null,address:null}}));
  await page.route('**/api/monitoring/config', r => r.fulfill({ json: { tileUrl: '' } }));
  const vehicles = [1, 2].map(id => ({ id, name: `Автомобіль ${id}`, latitude: 50, longitude: 30, speed: 0, direction: 0, latestPosTime: '2024-06-24T12:00:00', moduleState: false }));
  await page.route('**/api/monitoring', r => r.fulfill({ json: { vehicles, groups: [], memberships: [], geozones: [] } }));
  let denied = false;
  await page.route('**/api/monitoring/vehicles/*/sensors', r => {
    if (denied) return r.fulfill({ status: 403, json: {} });
    const empty = r.request().url().includes('/2/');
    return r.fulfill({ json: { time: empty ? null : '2024-06-24T11:59:00', profile: 'Teltonika FMB · базові параметри', sensors: empty ? [] : [
      { id: 66, name: 'Зовнішнє живлення', display: '12', unit: 'В', status: 'ok', raw: '2EE0' },
      { id: 239, name: 'Запалювання', display: 'Вимкнено', unit: '', status: 'ok', raw: '00' },
      { id: 500, name: 'IO 500', display: 'Немає профілю', unit: '', status: 'unknown', raw: '<img src=x onerror=alert(1)>' }
    ] } });
  });
  await page.goto('/monitoring');
  await page.locator('app-transport-tree .vehicle').first().click(); await page.locator('.position-details>summary').click();
  await expect(page.getByRole('button', { name: 'Калібрування пального', exact: true })).toHaveCount(0);
  const sensors = page.locator('app-sensors');
  await expect(sensors).toContainText('12 В');
  await expect(sensors).toContainText('Вимкнено');
  await expect(sensors).toContainText('2024-06-24 11:59:00');
  await sensors.locator('summary').click();
  await expect(sensors.locator('code')).toHaveText('<img src=x onerror=alert(1)>');
  await expect(sensors.locator('img')).toHaveCount(0);
  await sensors.scrollIntoViewIfNeeded();
  await page.screenshot({ path: '.local/screenshots/sensors-desktop.png', fullPage: true });
  await page.setViewportSize({ width: 375, height: 812 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
  await page.screenshot({ path: '.local/screenshots/sensors-mobile.png', fullPage: true });
  await page.locator('app-transport-tree .vehicle').nth(1).click();
  await expect(sensors).toContainText('Дані датчиків ще не надходили.');
  await expect(sensors).not.toContainText('12 В');
  denied = true;
  await page.locator('app-transport-tree .vehicle').first().click();
  await expect(sensors).toContainText('Транспорт або датчики більше недоступні.');
  await expect(sensors.locator('table')).toHaveCount(0);
});
