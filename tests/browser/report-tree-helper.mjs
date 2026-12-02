export async function selectReportItem(page,name){
  const item=page.getByRole('treeitem',{name,exact:true}).first();
  while(!await item.isVisible()){
    const collapsed=page.locator('app-report-tree [role=treeitem][aria-expanded=false] > [data-pc-section=nodecontent] > button').first();
    if(!await collapsed.count())break;
    await collapsed.click();
  }
  if(await item.getAttribute('aria-checked')!=='true')await item.locator(':scope > [data-pc-section=nodecontent]').getByRole('checkbox').click();
}
