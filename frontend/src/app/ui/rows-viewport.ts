import {afterNextRender,DestroyRef,Directive,ElementRef,inject} from '@angular/core';
/** Keep the legacy 400px row viewport while Optimus UI owns sticky headers and scrolling. */
@Directive({selector:'p-table[appRowsViewport]'})
export class RowsViewport {
  constructor(){
    const element=inject<ElementRef<HTMLElement>>(ElementRef),destroy=inject(DestroyRef);
    afterNextRender(()=>{
      const header=element.nativeElement.querySelector('thead');
      if(!header)return;
      const measure=()=>element.nativeElement.style.setProperty('--table-header-height',`${header.getBoundingClientRect().height}px`);
      const observer=new ResizeObserver(measure);observer.observe(header);measure();destroy.onDestroy(()=>observer.disconnect());
    });
  }
}
