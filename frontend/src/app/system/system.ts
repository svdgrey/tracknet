import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { finalize, timeout } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { Router } from '@angular/router';

interface SystemStatus {
  name: string;
  runtime: string;
  database: 'ready' | 'not-configured' | 'schema-missing' | 'unavailable';
  stage: string;
}

@Component({ imports:[ButtonDirective],
  selector: 'app-system',
  templateUrl: './system.html',
  styleUrl: './system.scss',
})
export class SystemPage {
  readonly auth = inject(AuthService);
  canView(section:string):boolean { return (this.auth.user()?.rights[section] as {view?:boolean}|undefined)?.view === true; }
  private readonly router = inject(Router);
  async logout(): Promise<void> {
    try { await this.auth.logout(); }
    catch { this.error.set('Не вдалося завершити сеанс. Повторіть спробу.'); }
  }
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
      error: error => {
        if (error.status === 401) { this.auth.user.set(null); void this.router.navigate(['/login']); }
        this.status.set(null);
        this.error.set('Нет соединения с API. Проверьте запуск backend в Aspire.');
      },
    });
  }
}
