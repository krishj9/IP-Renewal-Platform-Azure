import { Injectable, computed, signal } from '@angular/core';
import { DevSessionState, UserRole } from '../models/auth.models';

const STORAGE_KEY = 'ip_platform_dev_session';

@Injectable({ providedIn: 'root' })
export class SessionContextService {
  private readonly state = signal<DevSessionState>(this.loadInitialState());

  readonly tenantId = computed(() => this.state().tenantId);
  readonly actorId = computed(() => this.state().actorId);
  readonly role = computed(() => this.state().role);

  setRole(role: UserRole): void {
    const defaultActors: Record<UserRole, string> = {
      SYSTEM: 'system-onboarding',
      COMPANY_ADMIN: 'company-admin',
      IP_MANAGER: 'ip-manager',
      FINANCE_APPROVER: 'finance-approver',
      PLATFORM_OPS: 'platform-ops',
    };

    this.update({
      role,
      actorId: defaultActors[role],
    });
  }

  setTenantId(tenantId: string): void {
    this.update({ tenantId: tenantId.trim() });
  }

  setActorId(actorId: string): void {
    this.update({ actorId: actorId.trim() });
  }

  switchToTenantRole(tenantId: string, role: UserRole): void {
    const actor = role === 'FINANCE_APPROVER' ? 'finance-approver' : 'company-admin';
    this.update({
      tenantId: tenantId.trim(),
      role,
      actorId: actor,
    });
  }

  private update(patch: Partial<DevSessionState>): void {
    const next: DevSessionState = { ...this.state(), ...patch };
    this.state.set(next);
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
    } catch {
      // Ignore storage quota or private-mode failures.
    }
  }

  private loadInitialState(): DevSessionState {
    const fallback: DevSessionState = {
      tenantId: '',
      actorId: 'system-onboarding',
      role: 'SYSTEM',
    };

    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      if (!raw) {
        return fallback;
      }

      const parsed = JSON.parse(raw) as Partial<DevSessionState>;
      return {
        tenantId: typeof parsed.tenantId === 'string' ? parsed.tenantId : fallback.tenantId,
        actorId: typeof parsed.actorId === 'string' && parsed.actorId ? parsed.actorId : fallback.actorId,
        role: this.isValidRole(parsed.role) ? parsed.role : fallback.role,
      };
    } catch {
      return fallback;
    }
  }

  private isValidRole(value: unknown): value is UserRole {
    return (
      value === 'SYSTEM' ||
      value === 'COMPANY_ADMIN' ||
      value === 'IP_MANAGER' ||
      value === 'FINANCE_APPROVER' ||
      value === 'PLATFORM_OPS'
    );
  }
}
