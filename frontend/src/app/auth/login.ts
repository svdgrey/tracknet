import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, inject } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { AuthService } from './auth.service';

@Component({ imports:[ButtonDirective],
  selector: 'app-login',
  template: `<main><section><h1>VITEX TRACK NET</h1>
    @if (error) { <p role="alert">Не вдалося виконати вхід. Перевірте доступ до облікового запису або спробуйте пізніше.</p> }
    @else { <p>Перехід до сторінки входу…</p> }
    <button pButton (click)="auth.login()">Увійти</button>
  </section></main>`,
  styles: `main { padding: 175px 16px 16px; } section { width: 350px; max-width: 100%; margin: auto; padding: 50px 20px; text-align: center; background: white; box-shadow: 0 1px 3px #0003; } h1 {font-size: 20px;} button {background:#3e464c; color:white; border:0; padding:8px 24px; cursor:pointer;}`,
})
export class LoginPage {
  readonly auth = inject(AuthService);
  readonly error = inject(ActivatedRoute).snapshot.queryParamMap.get('error');
  constructor() { if (!this.error) this.auth.login(); }
}
