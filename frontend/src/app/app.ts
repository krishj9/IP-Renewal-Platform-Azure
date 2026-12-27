import { Component } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { DevRoleSwitcherComponent } from './core/components/dev-role-switcher.component';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, DevRoleSwitcherComponent],
  template: `
    <header class="site-header">
      <div class="header-brand-row">
        <div class="header-brand-inner">
          <a routerLink="/onboarding" class="brand" aria-label="IP Renewal Platform Home">
            <span class="brand-mark" aria-hidden="true">
              <svg width="24" height="24" viewBox="0 0 24 24" fill="none">
                <path
                  d="M12 2L4 5.5V11.5C4 16.8 7.4 21.4 12 23C16.6 21.4 20 16.8 20 11.5V5.5L12 2Z"
                  fill="#1a475f"
                />
                <path
                  d="M12 5.2L17 7.4V11.4C17 15.1 14.8 18.4 12 19.8C9.2 18.4 7 15.1 7 11.4V7.4L12 5.2Z"
                  fill="#245a76"
                />
                <path
                  d="M9.5 12.2L11.2 13.9L14.8 10.1"
                  stroke="#f0bd1b"
                  stroke-width="2.3"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                />
              </svg>
            </span>
            <div>
              <p class="brand-title">IP Renewal Platform</p>
              <span class="brand-sub">Enterprise IP &amp; Treasury Workspace</span>
            </div>
          </a>

          <app-dev-role-switcher />
        </div>
      </div>

      <div class="header-nav-row">
        <nav class="header-nav-inner" aria-label="Primary Navigation">
          <div class="nav-tabs">
            <a routerLink="/onboarding" routerLinkActive="active" class="nav-tab">
              Onboarding &amp; Billing
            </a>
            <a routerLink="/portfolio" routerLinkActive="active" class="nav-tab">
              Portfolio &amp; Docketing
            </a>
            <a routerLink="/renewals" routerLinkActive="active" class="nav-tab">
              Renewals &amp; Finance
            </a>
            <a routerLink="/ops" routerLinkActive="active" class="nav-tab">
              Ops Queue &amp; Treasury
            </a>
          </div>
          <span class="env-badge">Sandbox Parity</span>
        </nav>
      </div>
    </header>

    <main class="shell">
      <router-outlet />
    </main>
  `,
  styles: `
    .site-header {
      position: sticky;
      top: 0;
      z-index: 40;
      background: var(--bg-surface);
      border-top: 4px solid var(--bg-gold);
      box-shadow: 0 2px 12px rgba(26, 71, 95, 0.07);
    }

    .header-brand-row {
      border-bottom: 1px solid var(--bg-border);
    }

    .header-brand-inner {
      max-width: 1280px;
      margin: 0 auto;
      padding: 11px 24px;
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 14px;
    }

    .brand {
      display: flex;
      align-items: center;
      gap: 11px;
      text-decoration: none;
    }

    .brand-mark {
      width: 38px;
      height: 38px;
      border-radius: 10px;
      background: var(--bg-teal-soft);
      border: 1px solid rgba(60, 136, 158, 0.25);
      display: grid;
      place-items: center;
      flex-shrink: 0;
    }

    .brand-title {
      margin: 0;
      font-size: 20px;
      font-weight: 900;
      color: var(--bg-navy);
      letter-spacing: -0.025em;
      line-height: 1.1;
    }

    .brand-sub {
      display: block;
      font-size: 10.5px;
      font-weight: 800;
      color: var(--bg-teal);
      text-transform: uppercase;
      letter-spacing: 0.08em;
    }

    .header-nav-row {
      background: var(--bg-surface-warm);
      border-bottom: 1px solid var(--bg-border);
    }

    .header-nav-inner {
      max-width: 1280px;
      margin: 0 auto;
      padding: 0 24px;
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
    }

    .nav-tabs {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 2px 6px;
    }

    .nav-tab {
      position: relative;
      text-decoration: none;
      color: var(--bg-text-body);
      padding: 12px 14px;
      font-size: 13px;
      font-weight: 800;
      white-space: nowrap;
      border-bottom: 3px solid transparent;
      transition: color 0.15s ease, border-color 0.15s ease, background 0.15s ease;
    }

    .nav-tab:hover {
      color: var(--bg-navy);
      background: rgba(26, 71, 95, 0.04);
    }

    .nav-tab.active {
      color: var(--bg-navy);
      border-bottom-color: var(--bg-gold);
    }

    .env-badge {
      font-size: 11px;
      font-weight: 800;
      color: var(--bg-navy);
      background: var(--bg-teal-soft);
      border: 1px solid rgba(60, 136, 158, 0.25);
      padding: 4px 11px;
      border-radius: var(--radius-pill);
    }

    .shell {
      min-height: calc(100vh - 112px);
      background: var(--bg-canvas);
    }
  `,
})
export class App {}
