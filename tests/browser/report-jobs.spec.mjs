import {test,expect} from '@playwright/test';
test('jobs survive reload, show progress/errors, cancel and download; navigation respects rights',async({page})=>{
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'admin',rights:{map:{view:true},vehicles:{view:true},users:{view:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 const base={request:{kind:'combined',vehicles:[1],from:'2026-11-01',to:'2026-11-02'},createdAt:'2026-12-01T10:00:00Z',completed:1,total:2,progress:45,stage:'calculating',fileSize:2048};
 let jobs=[{...base,id:'1',status:'running'},{...base,id:'2',status:'ready',fileName:'test.xlsx',progress:100},{...base,id:'3',status:'failed',error:'Транспорт більше недоступний.'}];
 await page.route('**/api/report-jobs?*',r=>r.fulfill({json:jobs}));
 await page.route('**/api/report-jobs/1/cancel',r=>{jobs=jobs.map(j=>j.id==='1'?{...j,status:'cancelled'}:j);return r.fulfill({status:204});});
 await page.route('**/api/report-jobs/2/file',r=>r.fulfill({contentType:'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',body:'test-file'}));
 await page.goto('/reports');await expect(page.locator('.job')).toHaveCount(3);await expect(page.locator('.job').first()).toContainText('2026-11-01 00:00 — 2026-11-02 23:59');await expect(page.locator('.pagination')).toHaveCount(0);await expect(page.getByRole('progressbar')).toHaveAttribute('value','45');
 await expect(page.getByText('Транспорт більше недоступний.')).toBeVisible();
 await page.getByRole('button',{name:'Скасувати',exact:true}).click();await expect(page.getByText('Скасований',{exact:true})).toBeVisible();
 await page.reload();await expect(page.getByText('Скасований',{exact:true})).toBeVisible();
 const download=page.waitForEvent('download');await page.getByRole('button',{name:'Скачати Excel'}).click();expect((await download).suggestedFilename()).toBe('test.xlsx');
 for(const name of ['Довідники','Геозони','Маршрути','Користувачі','Транспорт','GPS-модулі','Звіти'])await expect(page.getByRole('link',{name,exact:true})).toBeVisible();
 await expect(page.getByRole('button',{name:'Керування'})).toHaveCount(0);
 await page.screenshot({path:'.local/screenshots/report-jobs-desktop.png'});
 await page.setViewportSize({width:375,height:812});expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375);await page.screenshot({path:'.local/screenshots/report-jobs-mobile.png',fullPage:true});
});

test('report deletion requires confirmation, retains failures and disappears after reload',async({page})=>{
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'admin',rights:{map:{view:true}}}}));
 await page.route('**/api/auth/csrf',r=>r.fulfill({json:{}}));
 let jobs=[{id:'one',request:{kind:'combined',vehicles:[1],from:'2026-11-01',to:'2026-11-02'},status:'ready',createdAt:'2026-12-01T10:00:00Z',total:1,fileSize:1000}];let calls=0,denied=true;
 await page.route('**/api/report-jobs?*',r=>r.fulfill({json:jobs}));
 await page.route('**/api/report-jobs/one',r=>{expect(r.request().method()).toBe('DELETE');calls++;if(denied)return r.fulfill({status:403,json:{message:'Недостатньо прав'}});jobs=[];return r.fulfill({status:204});});
 await page.goto('/reports');await page.getByRole('button',{name:'Видалити',exact:true}).click();const dialog=page.getByRole('dialog',{name:'Видалити звіт?'});
 await expect(dialog).toContainText('без можливості відновлення');await dialog.getByRole('button',{name:'Скасувати'}).click();expect(calls).toBe(0);await expect(page.locator('.job')).toHaveCount(1);
 await page.getByRole('button',{name:'Видалити',exact:true}).click();await dialog.getByRole('button',{name:'Видалити звіт',exact:true}).click();await expect(dialog.getByRole('alert')).toContainText('Недостатньо прав');await expect(page.locator('.job')).toHaveCount(1);
 denied=false;await dialog.getByRole('button',{name:'Видалити звіт',exact:true}).click();await expect(dialog).toHaveCount(0);await expect(page.locator('.job')).toHaveCount(0);await page.reload();await expect(page.locator('.job')).toHaveCount(0);expect(calls).toBe(2);
});

test('pagination is hidden for exactly one full page and shown only with more reports',async({page})=>{
 await page.route('**/api/auth/me',r=>r.fulfill({json:{id:1,username:'admin',rights:{map:{view:true}}}}));
 let total=50;await page.route('**/api/report-jobs?*',r=>{const offset=Number(new URL(r.request().url()).searchParams.get('offset'));return r.fulfill({json:Array.from({length:Math.min(51,total-offset)},(_,i)=>({id:String(offset+i),request:{kind:'combined',from:'2026-11-01',to:'2026-11-01'},status:'cancelled',createdAt:'2026-12-01T10:00:00Z',total:1}))});});
 await page.goto('/reports');await expect(page.locator('.job')).toHaveCount(50);await expect(page.locator('.pagination')).toHaveCount(0);
 total=51;await page.reload();await expect(page.locator('.job')).toHaveCount(50);await expect(page.locator('.pagination')).toBeVisible();await page.locator('.pagination').getByRole('button',{name:'Далі'}).click();await expect(page.locator('.job')).toHaveCount(1);await expect(page.locator('.pagination').getByRole('button',{name:'Далі'})).toBeDisabled();await page.locator('.pagination').getByRole('button',{name:'Назад'}).click();await expect(page.locator('.job')).toHaveCount(50);
});
