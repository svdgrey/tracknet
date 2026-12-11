import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom, tap, timeout } from 'rxjs';

export interface CurrentUser {
  id: number; username: string; firstname: string; lastname: string;
  role: string; groupId: number | null; rights: Record<string, unknown>;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  readonly user = signal<CurrentUser | null>(null);

  load() {
    return this.http.get<CurrentUser>('/api/auth/me').pipe(timeout(10000), tap(user => this.user.set(user)));
  }

  async login(username: string, password: string): Promise<void> {
    await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));
    await firstValueFrom(this.http.post('/api/auth/login', { username, password }).pipe(timeout(30000)));
    await firstValueFrom(this.load());
  }

  async logout(): Promise<void> {
    await firstValueFrom(this.http.get('/api/auth/csrf').pipe(timeout(10000)));
    const token = document.cookie.split('; ').find(cookie => cookie.startsWith('XSRF-TOKEN='));
    if (!token) throw new Error('Не вдалося завершити сеанс. Повторіть спробу.');
    const form = document.createElement('form');
    form.method = 'POST';
    form.action = '/api/auth/logout';
    const field = document.createElement('input');
    field.type = 'hidden';
    field.name = '__RequestVerificationToken';
    field.value = decodeURIComponent(token.substring('XSRF-TOKEN='.length));
    form.append(field);
    document.body.append(form);
    form.submit();
  }
}
