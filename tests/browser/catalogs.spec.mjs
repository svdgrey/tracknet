import { test, expect } from '@playwright/test';

test('catalogs preserve the legacy table and dialogs and reject duplicate and stale changes', async ({ page, context }) => {
  page.setDefaultTimeout(5000);
  test.skip(!process.env.TRACKNET_LOGIN_USERNAME, 'Run Test-Login.ps1.');
  await page.goto('/'); await page.locator('#username').fill(process.env.TRACKNET_LOGIN_USERNAME); await page.locator('#password').fill(process.env.TRACKNET_LOGIN_PASSWORD); await page.locator('input[type=submit]').click(); await expect(page).toHaveURL('http://localhost:4200/monitoring');
  const names = await (await context.request.get('/api/catalogs')).json(); const catalog = names.items[0].id;
  const name = `browser-catalog-${Date.now()}`;
  const headers = async () => { await context.request.get('/api/auth/csrf'); const cookies = await context.cookies(); return { 'X-XSRF-TOKEN': decodeURIComponent(cookies.find(c => c.name === 'XSRF-TOKEN').value) }; };
  try {
    await page.goto('/catalogs'); await page.getByLabel('Довідник', { exact: true }).selectOption(String(catalog));
    await page.getByRole('button', { name: 'Додати', exact: true }).click(); await page.getByLabel('Значення', { exact: true }).fill(name); await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    const row = page.getByRole('button', { name, exact: true }); await expect(row).toBeVisible(); await row.click();
    const original = (await (await context.request.get(`/api/catalogs/${catalog}`)).json()).find(r => r.value === name);
    const noCsrf = await context.request.put(`/api/catalogs/${catalog}/${original.id}`, { data: { value: name, version: original.version } }); expect(noCsrf.status()).toBe(400);
    await page.getByRole('button', { name: 'Змінити', exact: true }).click(); await page.getByLabel('Значення', { exact: true }).fill(name + '-updated'); await page.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(page.getByRole('button', { name: name + '-updated', exact: true })).toBeVisible();
    expect((await context.request.put(`/api/catalogs/${catalog}/${original.id}`, { headers: await headers(), data: { value: name, version: original.version } })).status()).toBe(409);
    await page.getByRole('button', { name: 'Додати', exact: true }).click(); await page.getByLabel('Значення', { exact: true }).fill(name + '-updated'); await page.getByRole('button', { name: 'Зберегти', exact: true }).click(); await expect(page.getByRole('alert')).toContainText('вже є'); await page.getByRole('button', { name: 'Скасувати', exact: true }).click();
    await page.getByRole('button', { name: name + '-updated', exact: true }).click(); await page.getByRole('button', { name: 'Видалити', exact: true }).click(); await page.getByRole('button', { name: 'Скасувати', exact: true }).click(); await expect(page.getByRole('button', { name: name + '-updated', exact: true })).toBeVisible();
    await page.screenshot({ path: '.local/screenshots/catalogs-desktop.png', fullPage: true }); await page.setViewportSize({ width: 375, height: 812 }); expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);
    await page.getByRole('button', { name: 'Видалити', exact: true }).click(); await page.getByRole('button', { name: 'Підтвердити видалення', exact: true }).click(); await expect(page.getByRole('button', { name: name + '-updated', exact: true })).toHaveCount(0);
  } finally {
    const rows = await (await context.request.get(`/api/catalogs/${catalog}`)).json();
    for (const row of rows.filter(r => r.value.startsWith(name))) expect((await context.request.delete(`/api/catalogs/${catalog}/${row.id}`, { headers: { ...await headers(), 'If-Match': row.version } })).status()).toBe(204);
  }
});
