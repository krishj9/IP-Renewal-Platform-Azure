import { Component, computed, inject } from '@angular/core';
import { environment } from '../../../environments/environment';
import { USER_ROLES, UserRole } from '../models/auth.models';
import { SessionContextService } from '../services/session-context.service';

@Component({
  selector: 'app-dev-role-switcher',
  standalone: true,
  template: `
    @if (showBanner) {
      <div class="header-account" role="region" aria-label="Developer Role Switcher">
        <div class="persona-pill">
          <span class="persona-avatar" aria-hidden="true">{{ roleInitials() }}</span>
          <span class="dev-micro-tag">DEV MODE</span>
          <select
            class="persona-select"
            [value]="session.role()"
            (change)="onRoleChange($event)"
            aria-label="Active X-Role header"
          >
            @for (role of roles; track role) {
              <option [value]="role">{{ role }}</option>
            }
          </select>
        </div>

        <label class="ctx-pill" title="Active X-Actor-Id header">
          <span class="ctx-kicker">Actor</span>
          <input
            type="text"
            class="ctx-input actor"
            [value]="session.actorId()"
            (input)="onActorInput($event)"
            placeholder="actor-id"
            aria-label="Active X-Actor-Id header"
          />
        </label>

        <label class="ctx-pill" title="Active X-Tenant-Id header">
          <span class="ctx-kicker">Tenant</span>
          <input
            type="text"
            class="ctx-input tenant mono"
            [value]="session.tenantId()"
            (input)="onTenantInput($event)"
            placeholder="Minted on onboarding (UUID)"
            aria-label="Active X-Tenant-Id header"
          />
        </label>
      </div>
    }
  `,
  styles: `
    .header-account {
      display: flex;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
    }

    .persona-pill {
      display: inline-flex;
      align-items: center;
      gap: 7px;
      background: var(--bg-surface-warm);
      border: 1.5px solid var(--bg-border-strong);
      border-radius: var(--radius-pill);
      padding: 4px 10px 4px 5px;
    }

    .persona-avatar {
      width: 28px;
      height: 28px;
      border-radius: 50%;
      background: var(--bg-navy);
      color: var(--bg-gold);
      font-size: 11px;
      font-weight: 900;
      display: grid;
      place-items: center;
      flex-shrink: 0;
    }

    .dev-micro-tag {
      background: var(--bg-gold-soft);
      color: var(--warn);
      border: 1px solid rgba(240, 189, 27, 0.65);
      font-weight: 800;
      font-size: 10px;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      padding: 2px 7px;
      border-radius: var(--radius-pill);
    }

    .persona-select {
      appearance: none;
      -webkit-appearance: none;
      -moz-appearance: none;
      border: none;
      background-color: transparent;
      background-image: url("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='14' height='14' viewBox='0 0 24 24' fill='none' stroke='%231a475f' stroke-width='2.25' stroke-linecap='round' stroke-linejoin='round'%3E%3Cpolyline points='6 9 12 15 18 9'/%3E%3C/svg%3E");
      background-repeat: no-repeat;
      background-position: right 2px center;
      background-size: 14px 14px;
      color: var(--bg-navy);
      font-family: inherit;
      font-size: 12.5px;
      font-weight: 800;
      cursor: pointer;
      padding: 2px 22px 2px 2px;
    }

    .persona-select:focus {
      outline: none;
    }

    .ctx-pill {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      background: var(--bg-surface-warm);
      border: 1.5px solid var(--bg-border-strong);
      border-radius: var(--radius-pill);
      padding: 5px 12px;
      transition: border-color 0.15s ease;
    }

    .ctx-pill:focus-within {
      border-color: var(--bg-teal);
    }

    .ctx-kicker {
      font-size: 10px;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--bg-teal);
    }

    .ctx-input {
      border: none;
      background: transparent;
      color: var(--bg-navy);
      font-family: inherit;
      font-size: 12px;
      font-weight: 700;
      padding: 0;
    }

    .ctx-input:focus {
      outline: none;
    }

    .ctx-input.actor {
      width: 112px;
    }

    .ctx-input.tenant {
      width: 215px;
      max-width: 52vw;
      font-size: 11.5px;
    }
  `,
})
export class DevRoleSwitcherComponent {
  readonly session = inject(SessionContextService);
  readonly roles = USER_ROLES;
  readonly showBanner = environment.devMode;

  readonly roleInitials = computed(() => {
    const role = this.session.role();
    switch (role) {
      case 'SYSTEM':
        return 'SY';
      case 'COMPANY_ADMIN':
        return 'CA';
      case 'IP_MANAGER':
        return 'IP';
      case 'FINANCE_APPROVER':
        return 'FA';
      case 'PLATFORM_OPS':
        return 'OP';
    }
  });

  onRoleChange(event: Event): void {
    const target = event.target as HTMLSelectElement;
    this.session.setRole(target.value as UserRole);
  }

  onActorInput(event: Event): void {
    const target = event.target as HTMLInputElement;
    this.session.setActorId(target.value);
  }

  onTenantInput(event: Event): void {
    const target = event.target as HTMLInputElement;
    this.session.setTenantId(target.value);
  }
}
