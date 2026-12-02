import {expect} from '@playwright/test';
export async function setTransportTags(page, values) {
  const remove=page.locator('app-tag-search [data-pc-section=chipitem] span[data-pc-section=chipicon]');
  while(await remove.count()) { const count=await remove.count(); await remove.first().click(); await expect(remove).toHaveCount(count-1); }
  const input=page.getByRole('combobox',{name:'Пошук транспорту'});
  await input.fill('');
  for(const value of values){await input.fill(value);await input.press('Enter');await expect(input).toHaveValue('');}
  await expect(remove).toHaveCount(new Set(values.map(v=>v.toLocaleLowerCase())).size);
}
