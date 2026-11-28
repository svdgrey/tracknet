import { Routes } from '@angular/router';
import { authGuard } from './auth/auth.guard';

export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./auth/login').then(m => m.LoginPage) },
  { path: '', canActivate: [authGuard], loadComponent: () => import('./system/system').then(m => m.SystemPage) },
  { path: '**', redirectTo: '' },
];
