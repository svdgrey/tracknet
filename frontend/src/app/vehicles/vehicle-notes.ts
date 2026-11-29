import {AfterViewInit,Directive,ElementRef,OnDestroy,inject} from '@angular/core';
@Directive({selector:'textarea[appVehicleNotes]',host:{'(input)':'resize()'}})
export class VehicleNotes implements AfterViewInit,OnDestroy {
  private readonly element=inject<ElementRef<HTMLTextAreaElement>>(ElementRef);
  private observer?:ResizeObserver;private minHeight=0;private width=0;
  ngAfterViewInit():void {
    this.minHeight=this.element.nativeElement.offsetHeight;this.resize();
    this.observer=new ResizeObserver(entries=>{const width=entries[0].contentRect.width;if(width!==this.width){this.width=width;this.resize();}});
    this.observer.observe(this.element.nativeElement);
  }
  resize():void {const area=this.element.nativeElement;area.style.height='auto';area.style.height=Math.max(this.minHeight,area.scrollHeight+area.offsetHeight-area.clientHeight)+'px';area.style.overflowY='hidden';}
  ngOnDestroy():void {this.observer?.disconnect();}
}
