import { Routes } from '@angular/router';
import { Home } from './home/home';
import { authGuard } from './auth/auth.guard';

export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./auth/login').then(m => m.LoginPage) },
  { path: '', component: Home, canActivate: [authGuard], children: [
    { path: 'map/monitoring', redirectTo: 'monitoring', pathMatch: 'full' },
    { path: 'map/routes', redirectTo: 'saved-routes', pathMatch: 'full' },
    { path: 'map/geozones', redirectTo: 'geozones', pathMatch: 'full' },
    { path: 'catalog/:name', canActivate: [authGuard], loadComponent: () => import('./catalogs/catalogs').then(m => m.CatalogsPage) },
    { path: 'catalogs', canActivate: [authGuard], loadComponent: () => import('./catalogs/catalogs').then(m => m.CatalogsPage) },
    { path: 'reports/vehicles-trip-report', data: { view: 'daily' }, canActivate: [authGuard], loadComponent: () => import('./reports/trip-report').then(m => m.TripReportPage) },
    { path: 'reports/vehicles-period-trip-report', data: { view: 'summary' }, canActivate: [authGuard], loadComponent: () => import('./reports/trip-report').then(m => m.TripReportPage) },
    { path: 'reports/vehicles-period-trip-stops', data: { view: 'stops' }, canActivate: [authGuard], loadComponent: () => import('./reports/trip-report').then(m => m.TripReportPage) },
    { path: 'reports/vehicles-period-trip-sadm', data: { view: 'combined' }, canActivate: [authGuard], loadComponent: () => import('./reports/trip-report').then(m => m.TripReportPage) },
    { path: 'reports/trackers-state-report', redirectTo: 'reports/module-state', pathMatch: 'full' },
    { path: 'reports/geozone-vehicle-departure-arrival', redirectTo: 'reports/geozones', pathMatch: 'full' },
    { path: 'reports/geozone-vehicle-stops', redirectTo: 'reports/geozone-stops', pathMatch: 'full' },
    { path: 'reports/module-state', canActivate: [authGuard], loadComponent: () => import('./reports/module-state-report').then(m => m.ModuleStateReportPage) },
    { path: 'reports/geozone-stops', canActivate: [authGuard], loadComponent: () => import('./reports/geozone-stop-report').then(m => m.GeozoneStopReportPage) },
    { path: 'reports/trips', canActivate: [authGuard], loadComponent: () => import('./reports/trip-report').then(m => m.TripReportPage) },
    { path: 'reports/geozones', canActivate: [authGuard], loadComponent: () => import('./reports/geozone-report').then(m => m.GeozoneReportPage) },
    { path: 'saved-routes', canActivate: [authGuard], canDeactivate: [(component: { confirmLeave(): boolean }) => component.confirmLeave()], loadComponent: () => import('./saved-routes/saved-routes').then(m => m.SavedRoutesPage) },
    { path: 'vehicles', canActivate: [authGuard], loadComponent: () => import('./vehicles/vehicles').then(m => m.VehiclesPage) },
    { path: 'modules', canActivate: [authGuard], loadComponent: () => import('./modules/modules').then(m => m.ModulesPage) },
    { path: 'monitoring', canActivate: [authGuard], loadComponent: () => import('./monitoring/monitoring').then(m => m.MonitoringPage) },
    { path: 'geozones', canActivate: [authGuard], canDeactivate: [(component: { confirmLeave(): boolean }) => component.confirmLeave()], loadComponent: () => import('./geozones/geozones').then(m => m.GeozonesPage) },
    { path: 'module/:id', canActivate: [authGuard], loadComponent: () => import('./modules/modules').then(m => m.ModulesPage) },
    { path: 'vehicle/:id', canActivate: [authGuard], loadComponent: () => import('./vehicles/vehicle-editor').then(m => m.VehicleEditorPage) },
    { path: 'vehiclegroup/:id', canActivate: [authGuard], loadComponent: () => import('./vehicles/vehicle-editor').then(m => m.VehicleEditorPage), data: { group: true } },
    { path: 'users', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage) },
    { path: 'user/:id', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage), data: { editor: 'user' } },
    { path: 'usergroup/:id', canActivate: [authGuard], loadComponent: () => import('./users/users').then(m => m.UsersPage), data: { editor: 'group' } },
    { path: '', canActivate: [authGuard], loadComponent: () => import('./system/system').then(m => m.SystemPage) },
    { path: '**', redirectTo: '' },
  ] },
];
