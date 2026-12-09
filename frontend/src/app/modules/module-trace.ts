import { Component, DestroyRef, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom, timeout } from 'rxjs';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ButtonDirective } from '@openng/optimus-ui/button';
import { Dialog } from '@openng/optimus-ui/dialog';

interface ModuleInfo { id: number; serialNo: string | null; imei: string | null; deviceName: string | null }
interface TraceEntry {
  time: string; moduleId: number; protocol: string; connection: string;
  direction: 'rx' | 'tx' | 'event'; summary: string; packet: unknown;
}
interface DisplayEntry { sequence: number; value: TraceEntry; bytes: number }

@Component({
  selector: 'app-module-trace', imports: [ButtonDirective, Dialog],
  templateUrl: './module-trace.html', styleUrl: './module-trace.scss',
})
export class ModuleTracePage {
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  readonly id = Number(inject(ActivatedRoute).snapshot.paramMap.get('id'));
  readonly module = signal<ModuleInfo | null>(null);
  readonly entries = signal<DisplayEntry[]>([]);
  readonly status = signal('Підключення…');
  readonly error = signal('');
  readonly paused = signal(false);
  readonly removed = signal(0);
  readonly selected = signal('');
  readonly collectors = signal<Record<number, boolean>>({});
  readonly openedAt = new Date().toISOString();
  private source?: EventSource;
  private sequence = 0;
  private bytes = 0;
  private generation = 0;
  private disposed = false;
  private gaps = 0;
  private cleared = 0;
  private retryTimer?: ReturnType<typeof setTimeout>;
  readonly connectedCollectors = () => Object.values(this.collectors()).filter(Boolean).length;
  readonly collectorCount = () => Object.keys(this.collectors()).length;

  constructor() {
    this.destroy.onDestroy(() => {
      this.disposed = true; ++this.generation; this.source?.close(); clearTimeout(this.retryTimer);
    });
    void this.connect();
  }

  private async information(): Promise<ModuleInfo> {
    return firstValueFrom(this.http.get<ModuleInfo>(`/api/modules/${this.id}/trace`)
      .pipe(timeout(10000), takeUntilDestroyed(this.destroy)));
  }

  async connect(): Promise<void> {
    const generation = ++this.generation;
    this.source?.close(); clearTimeout(this.retryTimer); this.collectors.set({});
    this.error.set(''); this.status.set('Підключення…'); this.paused.set(false);
    try {
      const info = await this.information();
      if (generation !== this.generation || this.disposed) return;
      this.module.set(info);
      const source = this.source = new EventSource(`/api/modules/${this.id}/trace/events`);
      source.addEventListener('ready', () => { this.status.set('Трейс підключено'); this.error.set(''); });
      source.addEventListener('packet', event => {
        try {
          const item = JSON.parse((event as MessageEvent).data) as TraceEntry;
          if (item.moduleId !== this.id) throw new Error('Wrong module');
          this.append(item);
        } catch { this.notice('Не вдалося прочитати запис трейсу.'); }
      });
      source.addEventListener('collector', event => {
        const item = JSON.parse((event as MessageEvent).data) as { collector: number; connected: boolean; time: string };
        this.collectors.update(items => ({ ...items, [item.collector]: item.connected }));
        this.notice(item.connected ? `Колектор ${item.collector}: підключено до трейсу`
          : `Колектор ${item.collector}: трейс недоступний; можливі пропуски`, item);
        if (!item.connected) ++this.gaps;
      });
      source.addEventListener('denied', () => {
        source.close(); this.error.set('Доступ до трейсу або сесію завершено. Увійдіть знову та перевірте права.'); this.status.set('Зупинено');
      });
      source.onerror = () => {
        if (this.source !== source || this.disposed || this.paused()) return;
        source.close(); ++this.gaps; this.collectors.set({});
        this.notice('Зв’язок із трейсом втрачено. Пакети за час перерви не відновлюються.');
        this.status.set('Перепідключення…');
        // Recheck access on each retry, avoiding an endless 401/login loop.
        this.retryTimer = setTimeout(() => { void this.connect(); }, 5000);
      };
    } catch (error) {
      if (generation !== this.generation || this.disposed) return;
      const status = error instanceof HttpErrorResponse ? error.status : 0;
      this.error.set(status === 403 ? 'Недостатньо прав для трасування.' : status === 401 ? 'Сесію завершено. Увійдіть знову.'
        : status === 404 ? 'Модуль не знайдено.' : 'Не вдалося підключитися до трейсу.');
      this.status.set('Зупинено');
    }
  }

  pause(): void {
    ++this.generation; this.source?.close(); clearTimeout(this.retryTimer);
    this.paused.set(true); this.status.set('Пауза'); this.collectors.set({}); ++this.gaps;
    this.notice('Трейс призупинено. Пакети під час паузи не збираються.');
  }

  private notice(summary: string, packet: unknown = {}): void {
    this.append({ time: new Date().toISOString(), moduleId: this.id, protocol: '', connection: '', direction: 'event', summary, packet });
  }
  private append(value: TraceEntry): void {
    const bytes = new TextEncoder().encode(JSON.stringify(value)).length;
    const items = [...this.entries(), { sequence: ++this.sequence, value, bytes }]; this.bytes += bytes;
    let removed = 0;
    while (items.length > 500 || this.bytes > 8 * 1024 * 1024) { this.bytes -= items.shift()!.bytes; ++removed; }
    this.removed.update(n => n + removed); this.entries.set(items);
  }
  clear(): void { this.cleared += this.entries().length; this.entries.set([]); this.bytes = 0; this.selected.set(''); }
  view(item: DisplayEntry): void { this.selected.set(JSON.stringify(item.value, null, 2)); }
  time(value: string): string { return new Date(value).toLocaleString('uk-UA', { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 3 }); }
  direction(value: string): string { return value === 'rx' ? '↓ Від пристрою' : value === 'tx' ? '↑ До пристрою' : 'Подія'; }

  save(): void {
    const payload = {
      format: 'tracknet-device-trace', version: 1, module: this.module(), openedAt: this.openedAt,
      exportedAt: new Date().toISOString(), timezone: Intl.DateTimeFormat().resolvedOptions().timeZone,
      removedByLimit: this.removed(), clearedByUser: this.cleared, interruptions: this.gaps,
      entries: this.entries().map(item => item.value),
    };
    const url = URL.createObjectURL(new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json' }));
    const link = document.createElement('a'); link.href = url;
    link.download = `tracknet-module-${this.id}-${new Date().toISOString().replace(/[:.]/g, '-')}.json`;
    link.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
