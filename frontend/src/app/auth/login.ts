import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { AuthService } from './auth.service';

@Component({ imports: [FormsModule], selector: 'app-login',
  template: `<main class="login-main"><div class="login-content"><div class="login-bg">
    <section class="card login-panel ui-fluid" aria-label="Вхід у TrackNet">
      <div class="ui-g">
        <div class="ui-g-12"><img src="/assets/layout/images/logo.png" alt="VITEX TRACK NET" /></div>
        <form (ngSubmit)="submit()">
          <div class="form-group ui-g-12">
            <label for="username">Ім'я користувача</label>
            <input id="username" name="username" class="ui-inputtext" [(ngModel)]="username" autocomplete="username" maxlength="256" required [disabled]="busy()" />
          </div>
          <div class="form-group ui-g-12">
            <label for="password">Пароль</label>
            <input id="password" name="password" class="ui-inputtext" type="password" [(ngModel)]="password" autocomplete="current-password" maxlength="1024" required [disabled]="busy()" />
          </div>
          <button class="ui-button" type="submit" [disabled]="busy()">{{ busy() ? 'Вхід…' : 'Увійти' }}</button>
        </form>
      </div>
    </section>
  </div></div></main>
  @if (error()) { <div class="login-message" role="alert"><strong>Авторизація</strong><p>{{ error() }}</p></div> }`,
  styleUrl: './login.scss',})
export class LoginPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  username = '';
  password = '';
  readonly busy = signal(false);
  readonly error = signal('');
  async submit(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true); this.error.set('');
    try {
      await this.auth.login(this.username, this.password);
      this.password = '';
      await this.router.navigateByUrl('/monitoring');
    } catch (error) {
      this.error.set(error instanceof HttpErrorResponse && error.status === 401
        ? 'Некоректне ім’я користувача чи пароль, або вхід тимчасово заблоковано.'
        : 'Не вдалося виконати вхід. Спробуйте ще раз за кілька хвилин.');
    } finally { this.busy.set(false); }
  }
}
