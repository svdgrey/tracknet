import {test,expect} from '@playwright/test';
test('local module search is independent of vehicle tags across navigation and reload',async({page})=>{
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,rights:{modules:{view:true},vehicles:{view:true}}}}));
 await page.route('**/api/modules',r=>r.fulfill({json:{canManage:false,items:[{id:1,serialNo:'GPS-123',manufacturer:'Teltonika',deviceName:'FMB920 v2',imei:'987654321',vehicles:[{id:1,name:'Вантажівка'}]},{id:2,serialNo:'GPS-456',imei:'111111111',vehicles:[]}]}}));
 await page.route('**/api/vehicles',r=>r.fulfill({json:[{id:10,name:'Volvo'},{id:20,name:'MAN'}]}));await page.route('**/api/vehicle-groups',r=>r.fulfill({json:[]}));
 await page.goto('/modules');const search=page.getByRole('searchbox',{name:'Пошук GPS-модулів'});await expect(search).toBeVisible();await expect(page.locator('app-modules input[type=search]')).toHaveCount(1);
 const top=page.locator('app-tag-search').getByRole('combobox');
 await top.fill('Volvo');await top.press('Enter');
 await expect(page.locator('app-tag-search')).toContainText('Volvo');
 for(const term of ['123','987654','вантаж','teltonika','fmb920']){await search.fill(term);await expect(page.locator('p-table tbody tr')).toHaveCount(1);await expect(page.locator('p-table tbody')).toContainText('GPS-123');}
 await search.fill('');await expect(page.locator('p-table tbody tr')).toHaveCount(2);
 await page.getByRole('link',{name:'Транспорт',exact:true}).click();await expect(search).toHaveCount(0);await expect(page.locator('app-tag-search')).toContainText('Volvo');
 await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(1);
 await page.reload();
 await expect(page.locator('app-tag-search')).toContainText('Volvo');
 await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(1);
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:2,rights:{vehicles:{view:true}}}}));
 await page.reload();
 await expect(page.locator('.vehicles-table tbody tr')).toHaveCount(2);
 await expect(page.locator('app-tag-search')).not.toContainText('Volvo');
});
