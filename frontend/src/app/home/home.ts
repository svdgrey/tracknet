import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, HostListener, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TagSearch } from './tag-search';
import { TagSearchService } from './tag-search.service';
import { AuthService } from '../auth/auth.service';

interface ShellPage {
  logout?: () => Promise<void>;
}

/** Persistent authenticated layout; page guards and editors own their access/leave rules. */
@Component({
  selector: 'app-home', imports: [ButtonDirective, RouterOutlet, RouterLink, RouterLinkActive, TagSearch], providers: [TagSearchService],
  templateUrl: './home.html', styleUrl: './home.scss',
})
export class Home {
  readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly page = signal<ShellPage | null>(null);
  readonly catalogActive=signal(false);
  readonly profileOpen = signal(false);
  readonly error = signal('');
  readonly title = signal('Головна панель');
  readonly section = signal('');
  readonly initials = computed(() => [this.auth.user()?.firstname, this.auth.user()?.lastname]
    .filter(Boolean).map(name => name!.trim()[0] ?? '').join('').toUpperCase() || '?');
  readonly isGuest = computed(() => this.auth.user()?.username === 'guest');
  readonly canManage = computed(() => !this.isGuest() && ['users', 'vehicles', 'map', 'modules', 'reports', 'geozones', 'routes'].some(section => this.canView(section)));

  constructor() {
    this.router.events.pipe(takeUntilDestroyed()).subscribe(event => {
      if (event instanceof NavigationEnd) { this.closeMenus(); this.updateTitle(); }
    });
  }
  activate(page: ShellPage): void { this.page.set(page); this.error.set(''); this.updateTitle(); }
  canView(section: string): boolean {
    return (this.auth.user()?.rights[section] as { view?: boolean } | undefined)?.view === true;
  }
  closeMenus(): void { this.profileOpen.set(false); }
  closeLink(event: Event): void { if ((event.target as HTMLElement).closest('a')) this.closeMenus(); }
  @HostListener('document:keydown.escape') onEscape(): void { this.closeMenus(); }
  @HostListener('document:click', ['$event']) onOutsideClick(event: Event): void {
    if (!(event.target as HTMLElement).closest('.legacy-rail, .legacy-flyout, .legacy-topbar-items')) this.closeMenus();
  }
  async logout(): Promise<void> {
    this.error.set('');
    try {
      // Existing editor logout handlers include the unsaved-changes confirmation.
      const page = this.page();
      if (page?.logout) await page.logout(); else await this.auth.logout();
    } catch { this.error.set('Не вдалося завершити сеанс. Повторіть спробу.'); }
  }
  private updateTitle(): void {
    let route = this.router.routerState.snapshot.root;
    while (route.firstChild) route = route.firstChild;
    const path = route.routeConfig?.path ?? '';
    this.catalogActive.set(path.startsWith('catalog'));
    this.section.set(path.startsWith('reports/') ? 'reports' : path && path !== 'monitoring' ? 'management' : path);
    const titles: Record<string, string> = {
      '': 'Головна панель', monitoring: 'Моніторинг', vehicles: 'Керування транспортом',
      'vehicle/:id': 'Транспорт', 'vehiclegroup/:id': 'Група транспорту', users: 'Користувачі',
      'user/:id': 'Користувач', 'usergroup/:id': 'Група користувачів', modules: 'GPS-модулі',
      'module/:id': 'GPS-модуль', geozones: 'Геозони', 'saved-routes': 'Маршрути',
      catalogs: 'Довідники', 'catalog/:name': 'Довідники',
      reports: 'Звіти', 'reports/new': 'Створити звіт', 'reports/module-state': 'За станом трекерів', 'reports/geozone-stops': 'По зупинкам в контрольній зоні',
      'reports/geozones': 'По контрольним зонам', 'reports/trips': 'Поїздки і стоянки',
      'reports/vehicles-trip-report': 'За робочим часом', 'reports/vehicles-period-trip-report': 'Пройденого рейсу',
      'reports/vehicles-period-trip-stops': 'По зупинкам', 'reports/vehicles-period-trip-sadm': 'По зупинкам і руху',
    };
    this.title.set(titles[path] ?? 'Головна панель');
  }
}
