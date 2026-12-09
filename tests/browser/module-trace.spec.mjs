import { test, expect } from '@playwright/test';
import { readFile } from 'node:fs/promises';

async function setup(context, edit = true) {
  await context.route('**/api/**', route => route.fulfill({ json: {} }));
  await context.route('**/api/auth/me', route => route.fulfill({ json: { id: 1, rights: { vehicles: { view: true, edit } } } }));
  await context.route('**/api/modules', route => route.fulfill({ json: { canManage: true, items: [2, 3].map(id => ({ id, serialNo: `GPS-${id}`, deviceName: 'ВРД Legacy 2.00', vehicles: [] })) } }));
  await context.route(/\/api\/modules\/\d+\/trace$/, route => {
    const id = Number(route.request().url().split('/').at(-2));
    return route.fulfill({ status: edit ? 200 : 403, json: { id, serialNo: `GPS-${id}`, deviceName: 'ВРД Legacy 2.00' } });
  });
  await context.route(/\/api\/modules\/\d+\/trace\/events$/, route => {
    const id = Number(route.request().url().split('/').at(-3));
    const packet = direction => ({ time: '2026-12-09T06:45:09.748Z', moduleId: id, protocol: 'vitex-legacy', connection: 'connection-test', direction, summary: direction === 'rx' ? 'GPS · № 191' : 'ACK · № 191', packet: { rawHex: direction === 'rx' ? 'D7002900' : 'D7000900', fields: { speed: 45, latitude: 50.5, longitude: 30.5 } } });
    return route.fulfill({ contentType: 'text/event-stream', body: `event: ready\ndata: {}\n\nevent: packet\ndata: ${JSON.stringify(packet('rx'))}\n\nevent: packet\ndata: ${JSON.stringify(packet('tx'))}\n\n` });
  });
}

test('separate module windows receive packets, inspect JSON and export it', async ({ page, context }) => {
  await setup(context);
  await page.goto('/modules');
  const firstPopup = page.waitForEvent('popup');
  await page.getByRole('button', { name: 'Трейс', exact: true }).first().click();
  const first = await firstPopup;
  await expect(first).toHaveURL(/\/modules\/2\/trace$/);
  await expect(first.getByRole('cell', { name: 'GPS · № 191', exact: true })).toBeVisible();
  await expect(first.getByRole('cell', { name: '↑ До пристрою', exact: true })).toBeVisible();
  await first.getByRole('button', { name: 'Переглянути пакет 1', exact: true }).click();
  await expect(first.getByRole('dialog').locator('pre')).toContainText('"rawHex": "D7002900"');
  await expect(first.getByRole('dialog').locator('pre')).toContainText('"speed": 45');
  await first.keyboard.press('Escape');
  const downloadEvent = first.waitForEvent('download');
  await first.getByRole('button', { name: 'Зберегти JSON' }).click();
  const download = await downloadEvent;
  const json = JSON.parse(await readFile(await download.path(), 'utf8'));
  expect(json.format).toBe('tracknet-device-trace');
  expect(json.module.id).toBe(2);
  expect(json.entries.filter(entry => entry.direction === 'rx')[0].packet.fields.speed).toBe(45);
  expect(json.entries.filter(entry => entry.direction === 'tx')[0].packet.rawHex).toBe('D7000900');
  const secondPopup = page.waitForEvent('popup');
  await page.getByRole('button', { name: 'Трейс', exact: true }).last().click();
  const second = await secondPopup;
  await expect(second).toHaveURL(/\/modules\/3\/trace$/);
  await expect(second.getByRole('cell', { name: 'GPS · № 191', exact: true })).toBeVisible();
  await first.getByRole('button', { name: 'Пауза', exact: true }).click();
  await expect(first.getByRole('button', { name: 'Продовжити' })).toBeVisible();
  await first.getByRole('button', { name: 'Очистити', exact: true }).click();
  await expect(first.getByRole('button', { name: 'Зберегти JSON' })).toBeDisabled();
  await expect(second.getByRole('cell', { name: 'GPS · № 191', exact: true })).toBeVisible();
  await second.screenshot({ path: '.local/screenshots/module-trace.png' });
});

test('read-only user has no trace button and direct URL is denied', async ({ page, context }) => {
  await setup(context, false);
  let streams = 0;
  page.on('request', request => { if (request.url().endsWith('/trace/events')) streams++; });
  await page.goto('/modules');
  await expect(page.getByRole('heading', { name: 'Керування GPS-модулями' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Трейс', exact: true })).toHaveCount(0);
  await page.goto('/modules/2/trace');
  await expect(page.getByRole('alert')).toHaveText('Недостатньо прав для трасування.');
  expect(streams).toBe(0);
});

test('client memory cap and missing packets are explicit in export', async ({ page, context }) => {
  await setup(context);
  await context.route('**/api/modules/2/trace/events', route => route.fulfill({ contentType: 'text/event-stream', body:
    'event: ready\ndata: {}\n\n' + Array.from({ length: 510 }, (_, i) => 'event: packet\ndata: ' + JSON.stringify({ time: '2026-12-09T06:00:00Z', moduleId: 2, direction: 'rx', protocol: 'test', connection: 'one', summary: `Packet ${i}`, packet: { i } }) + '\n\n').join('')
  }));
  await page.goto('/modules/2/trace');
  await expect(page.getByText(/найстаріших записів через ліміт/)).toBeVisible();
  await expect(page.locator('tbody tr')).toHaveCount(500);
  const downloading = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Зберегти JSON' }).click();
  const result = JSON.parse(await readFile(await (await downloading).path(), 'utf8'));
  expect(result.entries.length).toBe(500); expect(result.removedByLimit).toBeGreaterThanOrEqual(10);
  expect(result.entries.some(entry => entry.packet?.i === 509)).toBe(true);
});
