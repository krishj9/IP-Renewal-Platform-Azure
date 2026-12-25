export type UserRole =
  | 'SYSTEM'
  | 'COMPANY_ADMIN'
  | 'IP_MANAGER'
  | 'FINANCE_APPROVER'
  | 'PLATFORM_OPS';

export const USER_ROLES: readonly UserRole[] = [
  'SYSTEM',
  'COMPANY_ADMIN',
  'IP_MANAGER',
  'FINANCE_APPROVER',
  'PLATFORM_OPS',
] as const;

export interface DevSessionState {
  tenantId: string;
  actorId: string;
  role: UserRole;
}
