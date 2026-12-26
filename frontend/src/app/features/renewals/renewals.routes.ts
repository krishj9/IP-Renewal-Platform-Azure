import { Routes } from '@angular/router';

export const RENEWALS_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./renewals-page.component').then((m) => m.RenewalsPageComponent),
  },
];
