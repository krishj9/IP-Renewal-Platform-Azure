import { Component, inject } from '@angular/core';
import { environment } from '../../../environments/environment';
import { USER_ROLES, UserRole } from '../models/auth.models';
import { SessionContextService } from '../services/session-context.service';

@Component({
  selector: 'app-dev-role-switcher',
  standalone: true,
  template: `
    @if (showBanner) {
      <div class="dev-banner" role="region" aria-label="Developer Role Switcher">
        <span class="badge">DEV MODE</span>

        <label class="field">
          <span>Role</span>
          <select
            [value]="session.role()"
            (change)="onRoleChange($event)"
            aria-label="Active X-Role header"
          >
            @for (role of roles; track role) {
              <option [value]="role">{{ role }}</option>
            }
          </select>
        </label>

        <label class="field">
          <span>Actor ID</span>
          <input
            type="text"
            [value]="session.actorId()"
            (input)="onActorInput($event)"
            placeholder="actor-id"
            aria-label="Active X-Actor-Id header"
          />
        </label>

        <label class="field field-wide">
          <span>Tenant ID</span>
          <input
            type="text"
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
    .dev-banner {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.75rem 1.25rem;
      padding: 0.6rem 1.25rem;
      background: #0f172a;
      color: #f8fafc;
      font-size: 0.82rem;
      border-bottom: 2px solid #38bdf8;
    }

    .badge {
      background: #0284c7;
      color: #ffffff;
      font-weight: 700;
      letter-spacing: 0.05em;
      padding: 0.2rem 0.5rem;
      border-radius: 4px;
      font-size: 0.7rem;
    }

    .field {
      display: flex;
      align-items: center;
      gap: 0.45rem;
    }

    .field span {
      color: #94a3b8;
      font-weight: 600;
    }

    select,
    input {
      background: #1e293b;
      color: #f8fafc;
      border: 1px solid #334155;
      border-radius: 4px;
      padding: 0.28rem 0.5rem;
      font-size: 0.8rem;
      font-family: inherit;
    }

    .field-wide input {
      width: 280px;
      max-width: 60vw;
      font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
    }
  `,
})
export class DevRoleSwitcherComponent {
  readonly session = inject(SessionContextService);
  readonly roles = USER_ROLES;
  readonly showBanner = environment.devMode;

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
