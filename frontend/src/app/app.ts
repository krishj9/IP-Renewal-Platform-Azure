import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { DevRoleSwitcherComponent } from './core/components/dev-role-switcher.component';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, DevRoleSwitcherComponent],
  template: `
    <app-dev-role-switcher />
    <nav class="primary-nav" aria-label="Primary Navigation">
      <span class="brand">IP Renewal Platform</span>
      <a routerLink="/onboarding" routerLinkActive="active">Onboarding</a>
      <a routerLink="/portfolio" routerLinkActive="active">Portfolio &amp; Docketing</a>
      <a routerLink="/renewals" routerLinkActive="active">Renewals &amp; Finance</a>
      <a routerLink="/ops" routerLinkActive="active">Ops Queue &amp; Mock PTOs</a>
    </nav>
    <main class="shell">
      <router-outlet />
    </main>
  `,
  styles: `
    .primary-nav {
      display: flex;
      align-items: center;
      gap: 1rem;
      padding: 0.55rem 1.25rem;
      background: #ffffff;
      border-bottom: 1px solid #e2e8f0;
      font-size: 0.86rem;
    }

    .brand {
      font-weight: 800;
      color: #0f172a;
      margin-right: 0.5rem;
    }

    .primary-nav a {
      text-decoration: none;
      color: #475569;
      font-weight: 600;
      padding: 0.28rem 0.65rem;
      border-radius: 6px;
    }

    .primary-nav a.active {
      background: #e0f2fe;
      color: #0369a1;
    }

    .shell {
      min-height: calc(100vh - 96px);
      background: #f8fafc;
    }
  `,
})
export class App {}
