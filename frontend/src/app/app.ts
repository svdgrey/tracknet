import { Component, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { finalize, timeout } from 'rxjs';

interface SystemStatus {
  name: string;
  runtime: string;
  database: 'ready' | 'not-configured' | 'schema-missing' | 'unavailable';
  stage: string;
}

@Component({
  selector: 'app-root',
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  private readonly http = inject(HttpClient);
  readonly status = signal<SystemStatus | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly databaseLabels = {
    ready: 'База подключена, таблица транспорта доступна',
    'not-configured': 'Подключение не настроено',
    'schema-missing': 'База доступна, схема транспорта не найдена',
    unavailable: 'База недоступна или нет прав на чтение',
  };

  constructor() { this.refresh(); }

  refresh(): void {
    if (this.loading()) return;
    this.loading.set(true);
    this.error.set('');
    this.http.get<SystemStatus>('/api/system').pipe(
      timeout(10000),
      finalize(() => this.loading.set(false)),
    ).subscribe({
      next: status => this.status.set(status),
      error: () => {
        this.status.set(null);
        this.error.set('Нет соединения с API. Проверьте запуск backend в Aspire.');
      },
    });
  }
}
