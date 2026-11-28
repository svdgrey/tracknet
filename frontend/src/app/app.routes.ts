import { Routes } from '@angular/router';
import { authGuard } from './auth/auth.guard';

export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./auth/login').then(m => m.LoginPage) },
  { path: 'vehicles', canActivate: [authGuard], loadComponent: () => import('./vehicles/vehicles').then(m => m.VehiclesPage) },
  { path: 'users', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage) },
  { path: 'user/:id', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage), data: { editor: 'user' } },
  { path: 'usergroup/:id', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage), data: { editor: 'group' } },
  { path: '', canActivate: [authGuard], loadComponent: () => import('./system/system').then(m => m.SystemPage) },
  { path: '**', redirectTo: '' },
];
