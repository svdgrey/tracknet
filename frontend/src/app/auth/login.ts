import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { HttpErrorResponse } from '@angular/common/http';
import { AuthService } from './auth.service';

@Component({ imports: [ButtonDirective, FormsModule], selector: 'app-login',
  template: `<main><section><h1>VITEX TRACK NET</h1>
    <form (ngSubmit)="submit()">
      <label for="username">Ім’я користувача</label>
      <input id="username" name="username" [(ngModel)]="username" autocomplete="username" maxlength="256" required [disabled]="busy()" />
      <label for="password">Пароль</label>
      <input id="password" name="password" type="password" [(ngModel)]="password" autocomplete="current-password" maxlength="1024" required [disabled]="busy()" />
      @if (error()) { <p role="alert">{{ error() }}</p> }
      <button pButton type="submit" [disabled]="busy() || !username || !password">{{ busy() ? 'Вхід…' : 'Увійти' }}</button>
    </form>
  </section></main>`,
  styles: `main{padding:clamp(32px,15vh,175px) 16px 16px}section{width:390px;max-width:100%;box-sizing:border-box;margin:auto;padding:40px 28px;background:white;box-shadow:0 1px 3px #0003}h1{text-align:center;font-size:20px;margin:0 0 28px}form{display:flex;flex-direction:column;gap:10px}input{box-sizing:border-box;width:100%;padding:12px;border:1px solid #cbd5e1;border-radius:6px;margin-bottom:10px;font:inherit}button{align-self:center;margin-top:12px}p{color:#b91c1c;margin:4px 0}`,
})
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
