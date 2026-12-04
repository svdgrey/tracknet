import { Injectable, signal } from '@angular/core';

export interface SearchTag { value: string; display: string }
export interface SearchVehicle {
  name: string; searchValues?: (string | null)[];
  module?: string | null; vincode?: string | null; licenseNo?: string | null;
  driverFullname?: string | null; driverPhone?: string | null;
  brand?: string | null; type?: string | null; motorcade?: string | null; dept?: string | null; area?: string | null;
}

@Injectable()
export class TagSearchService {
  readonly moduleMode = signal(false);
  readonly moduleQuery = signal('');
  readonly routeMode=signal(false);
  readonly routeQuery=signal('');
  readonly geozoneMode = signal(false);
  readonly geozoneQuery = signal('');
  readonly tags = signal<SearchTag[]>([]);
  add(tag: SearchTag): void {
    const value = tag.value.trim();
    if (!value || value.length > 200 || this.tags().length >= 20 || this.tags().some(t => t.value.toLocaleLowerCase() === value.toLocaleLowerCase())) return;
    this.tags.update(tags => [...tags, { value, display: tag.display.trim() || value }]);
  }
  remove(index: number): void { this.tags.update(tags => tags.filter((_, i) => i !== index)); }
  matches(vehicle: SearchVehicle): boolean {
    const values = vehicle.searchValues ?? [vehicle.name, vehicle.module, vehicle.vincode, vehicle.licenseNo,
      vehicle.driverFullname, vehicle.driverPhone, vehicle.brand, vehicle.type, vehicle.motorcade, vehicle.dept, vehicle.area];
    // Literal matching keeps VINs/phone punctuation safe; malformed patterns cannot break the UI.
    return this.tags().every(tag => values.some(value => value?.toLocaleLowerCase().includes(tag.value.toLocaleLowerCase())));
  }
}
