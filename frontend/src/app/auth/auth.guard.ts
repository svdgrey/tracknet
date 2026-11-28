import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of } from 'rxjs';
import { AuthService } from './auth.service';

export const authGuard: CanActivateFn = () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  return auth.load().pipe(map(() => true), catchError(error => {
    auth.user.set(null);
    return of(router.createUrlTree(['/login'], { queryParams: error.status === 401 ? {} : { error: 'unavailable' } }));
  }));
};
