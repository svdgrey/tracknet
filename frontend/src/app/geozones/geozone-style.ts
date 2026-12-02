export function geozoneColor(properties:Record<string,unknown>|null|undefined):string {
 const value=properties?.['color'];
 return typeof value==='string'&&/^#[0-9a-f]{6}$/i.test(value)?value:'#3388ff';
}

export interface GeozoneVisibility { minZoom?:number|null; maxZoom?:number|null }
export function geozoneVisibleAtZoom(visibility:GeozoneVisibility|undefined,zoom:number):boolean {
 const min=visibility?.minZoom,max=visibility?.maxZoom;
 return !(typeof min==='number' && zoom<min) && !(typeof max==='number' && zoom>max);
}
