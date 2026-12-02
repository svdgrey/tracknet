import { FormsModule } from '@angular/forms';
import { Slider } from '@openng/optimus-ui/slider';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { AppDialog } from '../ui/app-dialog';
import { Component, DestroyRef, ElementRef, computed, inject, input, output, signal, viewChild } from '@angular/core';

export interface PhotoChange { dataUrl: string | null; remove?: boolean }

@Component({ imports:[ButtonDirective, Slider, AppDialog, FormsModule], selector: 'app-photo-editor', templateUrl: './photo-editor.html', styleUrl: './photo-editor.scss' })
export class PhotoEditor {
  readonly source = input<string | null>(null);
  readonly disabled = input(false);
  readonly changed = output<PhotoChange>();
  readonly pending = signal<string | null | undefined>(undefined);
  readonly preview = computed(() => this.pending() === undefined ? this.source() : this.pending());
  readonly error = signal('');
  readonly loading = signal(false);
  readonly ready = signal(false);
  readonly zoom = signal(1);
  readonly x = signal(50);
  readonly y = signal(50);
  private readonly canvas = viewChild.required<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly dialog = viewChild.required<AppDialog>('dialog');
  private bitmap: ImageBitmap | null = null;
  private generation = 0;
  constructor() { inject(DestroyRef).onDestroy(() => { ++this.generation; this.bitmap?.close(); }); }
  async open(): Promise<void> {
    const generation = ++this.generation;
    this.error.set(''); this.dialog().showModal();
    const source = this.preview();
    if (source) {
      try { const blob = await (await fetch(source)).blob(); if (generation === this.generation) await this.load(blob); }
      catch { if (generation === this.generation) this.error.set('Не вдалося відкрити фотографію. Оберіть файл.'); }
    }
  }
  async choose(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0]; input.value = '';
    if (file) await this.load(file);
  }
  private async load(file: Blob): Promise<void> {
    const generation = ++this.generation;
    this.error.set(''); this.ready.set(false); this.loading.set(true);
    try {
      if (!['image/jpeg', 'image/png', 'image/webp'].includes(file.type) || file.size > 10_000_000) throw new Error('Оберіть JPEG, PNG або WebP до 10 МБ.');
      const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' });
      if (generation !== this.generation) { bitmap.close(); return; }
      if (bitmap.width * bitmap.height > 24_000_000 || bitmap.width < 1 || bitmap.height < 1) { bitmap.close(); throw new Error('Максимальний розмір — 24 мегапікселі.'); }
      this.bitmap?.close(); this.bitmap = bitmap; this.zoom.set(1); this.x.set(50); this.y.set(50); this.ready.set(true); this.draw();
    } catch (error) { if (generation === this.generation) this.error.set(error instanceof Error ? error.message : 'Не вдалося прочитати фотографію.'); }
    finally { if (generation === this.generation) this.loading.set(false); }
  }
  draw(): void {
    const image = this.bitmap; if (!image) return;
    const canvas = this.canvas().nativeElement, context = canvas.getContext('2d')!;
    const scale = Math.max(356 / image.width, 200 / image.height) * this.zoom();
    const width = 356 / scale, height = 200 / scale;
    context.clearRect(0, 0, 356, 200);
    context.drawImage(image, (image.width - width) * this.x() / 100, (image.height - height) * this.y() / 100, width, height, 0, 0, 356, 200);
  }
  apply(): void {
    if (!this.ready() || this.loading()) return;
    const dataUrl = this.canvas().nativeElement.toDataURL('image/png');
    this.pending.set(dataUrl); this.changed.emit({ dataUrl }); this.close();
  }
  close(): void { ++this.generation; this.loading.set(false); this.ready.set(false); this.bitmap?.close(); this.bitmap = null; this.dialog().close(); }
  remove(): void { this.pending.set(null); this.changed.emit({ dataUrl: null, remove: true }); }
}
