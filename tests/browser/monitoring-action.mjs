export async function monitoringAction(page,name){
 const button=page.getByRole('button',{name,exact:true});
 if(!await button.isVisible() && await page.locator('.map-actions').count())await page.locator('.map-actions>summary').click();
 await button.click();
}
