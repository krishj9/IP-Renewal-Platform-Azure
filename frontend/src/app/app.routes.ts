import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    redirectTo: 'onboarding',
    pathMatch: 'full',
  },
  {
    path: 'onboarding',
    loadChildren: () =>
      import('./features/onboarding/onboarding.routes').then((m) => m.ONBOARDING_ROUTES),
  },
  {
    path: 'portfolio',
    loadChildren: () =>
      import('./features/portfolio/portfolio.routes').then((m) => m.PORTFOLIO_ROUTES),
  },
  {
    path: 'renewals',
    loadChildren: () =>
      import('./features/renewals/renewals.routes').then((m) => m.RENEWALS_ROUTES),
  },
  {
    path: 'ops',
    loadChildren: () => import('./features/ops/ops.routes').then((m) => m.OPS_ROUTES),
  },
  {
    path: '**',
    redirectTo: 'onboarding',
  },
];
