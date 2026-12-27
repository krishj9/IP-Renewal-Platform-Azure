import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import {
  FormField,
  email,
  form,
  maxLength,
  pattern,
  required,
  submit,
} from '@angular/forms/signals';
import { MoneyPipe } from '../../core/pipes/money.pipe';
import {
  InvoiceDto,
  OnboardTenantRequest,
  OnboardTenantResultDto,
  ProblemDetailsError,
} from '../../core/models/tenancy.models';
import { SessionContextService } from '../../core/services/session-context.service';
import { TenancyApiService } from '../../core/services/tenancy-api.service';

@Component({
  selector: 'app-onboarding-page',
  standalone: true,
  imports: [FormField, MoneyPipe],
  template: `
    <section class="hero">
      <div class="hero-inner">
        <div>
          <p class="hero-eyebrow">BR-01 &middot; BR-08 &middot; Tenancy &amp; Billing</p>
          <h1 class="hero-title">Tenant Onboarding &amp; Software Invoices</h1>
          <p class="hero-subtitle">
            Provision an isolated multi-tenant legal entity onto the Standard Plan and inspect its separated software subscription invoices.
          </p>
        </div>

        <div class="hero-actions">
          <div class="hero-plan-chip" aria-label="Standard Plan summary">
            <span class="hero-plan-tag">STANDARD PLAN</span>
            <strong>{{ standardPlanMinorUnits | money : 'USD' }}<span>/mo</span></strong>
          </div>
          <button
            type="button"
            class="btn btn-hero-ghost"
            (click)="loadInvoices()"
            [disabled]="invoicesBusy() || !session.tenantId()"
          >
            {{ invoicesBusy() ? 'Refreshing...' : 'Refresh Invoices' }}
          </button>
        </div>
      </div>
    </section>

    <div class="page-container">
      <div class="kpi-grid">
        <div class="kpi-card gold">
          <span class="kpi-label">Standard Plan</span>
          <strong class="kpi-value">{{ standardPlanMinorUnits | money : 'USD' }}</strong>
          <span class="kpi-note">Flat monthly software fee</span>
        </div>
        <div class="kpi-card navy">
          <span class="kpi-label">Active Role</span>
          <strong class="kpi-value kpi-sm">{{ session.role() }}</strong>
          <span class="kpi-note">{{ isSystemRole() ? 'Ready to onboard tenants' : 'Switch to SYSTEM to onboard' }}</span>
        </div>
        <div class="kpi-card">
          <span class="kpi-label">Active Tenant</span>
          <strong class="kpi-value kpi-sm mono">{{ shortTenantId() }}</strong>
          <span class="kpi-note">Scoped via X-Tenant-Id</span>
        </div>
        <div class="kpi-card green">
          <span class="kpi-label">Software Invoices</span>
          <strong class="kpi-value">{{ invoices().length }}</strong>
          <span class="kpi-note">Separated from renewal pass-throughs</span>
        </div>
      </div>

      <div class="two-col">
        <section class="card" aria-labelledby="onboarding-heading">
          <div class="card-header">
            <div>
              <h2 id="onboarding-heading" class="card-title">Onboard New Tenant</h2>
              <p class="card-subtitle">Creates a dedicated Tenant UUID, activates billing, and logs an immutable audit entry.</p>
            </div>
            <span class="pill" [class.ok]="isSystemRole()">
              Requires: SYSTEM
            </span>
          </div>

          <div class="card-body">
            @if (!isSystemRole()) {
              <div class="alert alert-warn" style="margin-bottom: 16px;">
                <span>
                  Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>SYSTEM</strong> in the header above to submit <code>POST /api/v1/tenants</code>.
                </span>
              </div>
            }

            <form (submit)="onSubmit($event)" novalidate class="form-grid">
              <label class="field span-2">
                <span>Legal Entity Name</span>
                <input type="text" [formField]="onboardingForm.legalName" placeholder="Acme Robotics Inc." />
                @if (onboardingForm.legalName().touched() && onboardingForm.legalName().invalid()) {
                  <small class="field-error">Legal entity name is required.</small>
                }
              </label>

              <label class="field">
                <span>Company Admin Name</span>
                <input type="text" [formField]="onboardingForm.adminFullName" placeholder="Ada Lovelace" />
                @if (onboardingForm.adminFullName().touched() && onboardingForm.adminFullName().invalid()) {
                  <small class="field-error">Admin name is required.</small>
                }
              </label>

              <label class="field">
                <span>Billing Email</span>
                <input type="email" [formField]="onboardingForm.billingEmail" placeholder="billing@acmerobotics.com" />
                @if (onboardingForm.billingEmail().touched() && onboardingForm.billingEmail().invalid()) {
                  <small class="field-error">Enter a valid billing email.</small>
                }
              </label>

              <label class="field">
                <span>Country Code (ISO-2)</span>
                <input type="text" [formField]="onboardingForm.countryCode" placeholder="US" />
                @if (onboardingForm.countryCode().touched() && onboardingForm.countryCode().invalid()) {
                  <small class="field-error">Enter a 2-letter ISO code (e.g., US, DE).</small>
                }
              </label>

              <label class="field">
                <span>Payment Method Brand (Mock)</span>
                <select [formField]="onboardingForm.paymentMethodBrand">
                  <option value="VISA">VISA</option>
                  <option value="MASTERCARD">MASTERCARD</option>
                  <option value="ACH_MOCK">ACH_MOCK</option>
                </select>
              </label>

              <label class="field">
                <span>Card / Account Last 4</span>
                <input type="text" [formField]="onboardingForm.paymentMethodLast4" placeholder="4242" />
                @if (onboardingForm.paymentMethodLast4().touched() && onboardingForm.paymentMethodLast4().invalid()) {
                  <small class="field-error">Must be exactly 4 digits.</small>
                }
              </label>

              <label class="field">
                <span>Mock Payment Token</span>
                <input type="text" [formField]="onboardingForm.paymentMethodToken" placeholder="tok_mock_sandbox_001" />
                @if (onboardingForm.paymentMethodToken().touched() && onboardingForm.paymentMethodToken().invalid()) {
                  <small class="field-error">Token is required.</small>
                }
              </label>

              <div class="span-2" style="margin-top: 6px;">
                <button
                  type="submit"
                  class="btn btn-gold btn-block"
                  [disabled]="onboardingBusy() || !isSystemRole()"
                >
                  {{ onboardingBusy() ? 'Onboarding...' : 'Activate Standard Plan & Issue Invoice' }}
                </button>
              </div>
            </form>

            @if (onboardingError()) {
              <div class="alert alert-error" role="alert" style="margin-top: 16px;">
                {{ onboardingError() }}
              </div>
            }

            @if (lastResult(); as result) {
              <div class="onboard-result" role="status">
                <div class="result-head">
                  <h3>Tenant Onboarded Successfully</h3>
                  <span class="badge badge-ok">{{ result.subscriptionStatus }}</span>
                </div>
                <dl class="meta-grid">
                  <div class="meta-stat">
                    <dt>Tenant ID</dt>
                    <dd class="mono">{{ result.tenantId }}</dd>
                  </div>
                  <div class="meta-stat">
                    <dt>Subscription</dt>
                    <dd>{{ result.planTier }}</dd>
                  </div>
                  <div class="meta-stat">
                    <dt>Monthly Fee</dt>
                    <dd>{{ result.monthlyAmountMinorUnits | money : result.currency }}</dd>
                  </div>
                  <div class="meta-stat">
                    <dt>Billing Cycle</dt>
                    <dd>{{ result.periodStart }} &rarr; {{ result.periodEnd }}</dd>
                  </div>
                </dl>
                <button
                  type="button"
                  class="btn btn-navy btn-sm"
                  (click)="viewTenantInvoices(result.tenantId)"
                >
                  Switch to FINANCE_APPROVER &amp; Load Invoices
                </button>
              </div>
            }
          </div>
        </section>

        <section class="card" aria-labelledby="invoices-heading">
          <div class="card-header">
            <div>
              <h2 id="invoices-heading" class="card-title">Software Invoices</h2>
              <p class="card-subtitle">Isolated SaaS subscription ledger (strictly separate from PTO fees).</p>
            </div>
            <span class="pill" [class.ok]="canViewInvoices()">
              COMPANY_ADMIN / FINANCE_APPROVER
            </span>
          </div>

          <div class="card-body">
            <div class="invoice-toolbar">
              <span class="sub-text">
                Active Tenant: <code class="mono">{{ session.tenantId() || 'none' }}</code>
              </span>
              <button
                type="button"
                class="btn btn-outline btn-sm"
                (click)="loadInvoices()"
                [disabled]="invoicesBusy() || !session.tenantId()"
              >
                {{ invoicesBusy() ? 'Loading...' : 'Refresh Invoices' }}
              </button>
            </div>

            @if (invoicesError()) {
              <div class="alert alert-error" role="alert" style="margin-bottom: 14px;">
                {{ invoicesError() }}
              </div>
            }

            @if (!invoicesBusy() && !invoicesError() && invoices().length === 0) {
              <div class="empty-state">
                <p>No invoices loaded yet.</p>
                <small>Onboard a tenant and switch to <strong>FINANCE_APPROVER</strong> or <strong>COMPANY_ADMIN</strong> to view isolated software invoices.</small>
              </div>
            }

            <div class="invoice-stack">
              @for (invoice of invoices(); track invoice.invoiceId) {
                <article class="invoice-item">
                  <div class="invoice-top">
                    <div class="btn-row">
                      <span class="inv-number mono">{{ invoice.invoiceNumber }}</span>
                      <span class="badge badge-teal">{{ invoice.invoiceType }}</span>
                      <span class="status-badge" [attr.data-status]="invoice.status">{{ invoice.status }}</span>
                    </div>
                    <strong class="inv-total">
                      {{ invoice.totalAmountMinorUnits | money : invoice.currency }}
                    </strong>
                  </div>

                  <div class="sub-text" style="margin: 6px 0 12px;">
                    Issued: {{ formatDate(invoice.issuedAtUtc) }} &middot; Due: {{ formatDate(invoice.dueAtUtc) }}
                  </div>

                  <div class="table-wrap">
                    <table class="data-table">
                      <thead>
                        <tr>
                          <th>Category</th>
                          <th>Description</th>
                          <th class="num">Qty</th>
                          <th class="num">Amount</th>
                        </tr>
                      </thead>
                      <tbody>
                        @for (line of invoice.lineItems; track line.lineItemId) {
                          <tr>
                            <td><span class="badge badge-navy">{{ line.category }}</span></td>
                            <td>{{ line.description }}</td>
                            <td class="num">{{ line.quantity }}</td>
                            <td class="num"><strong>{{ line.lineTotalMinorUnits | money : line.currency }}</strong></td>
                          </tr>
                        }
                      </tbody>
                    </table>
                  </div>
                </article>
              }
            </div>
          </div>
        </section>
      </div>
    </div>
  `,
  styles: `
    .hero-plan-chip {
      display: flex;
      flex-direction: column;
      align-items: flex-end;
      background: rgba(255, 255, 255, 0.12);
      border: 1px solid rgba(255, 255, 255, 0.28);
      border-radius: var(--radius-md);
      padding: 8px 14px;
    }

    .hero-plan-tag {
      font-size: 10px;
      font-weight: 800;
      letter-spacing: 0.08em;
      color: var(--bg-gold);
    }

    .hero-plan-chip strong {
      font-size: 20px;
      font-weight: 900;
      color: #ffffff;
      line-height: 1.15;
    }

    .hero-plan-chip strong span {
      font-size: 12px;
      font-weight: 600;
      opacity: 0.85;
      margin-left: 2px;
    }

    .kpi-sm {
      font-size: 17px;
      word-break: break-all;
    }

    .two-col {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(440px, 1fr));
      gap: 22px;
      align-items: start;
    }

    .form-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 14px;
    }

    .span-2 {
      grid-column: span 2;
    }

    .onboard-result {
      margin-top: 18px;
      padding: 16px;
      border-radius: var(--radius-md);
      background: linear-gradient(135deg, #f0fdf4, #ebf5f8);
      border: 1px solid #86efac;
    }

    .result-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 12px;
    }

    .result-head h3 {
      margin: 0;
      font-size: 15px;
      font-weight: 800;
      color: var(--bg-navy);
    }

    .meta-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 10px;
      margin: 0 0 14px;
    }

    .meta-stat {
      background: #ffffff;
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-sm);
      padding: 8px 10px;
    }

    .meta-stat dt {
      font-size: 10.5px;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.05em;
      color: var(--bg-teal);
    }

    .meta-stat dd {
      margin: 2px 0 0;
      font-size: 12.5px;
      font-weight: 800;
      color: var(--bg-navy);
      word-break: break-all;
    }

    .invoice-toolbar {
      display: flex;
      justify-content: space-between;
      align-items: center;
      flex-wrap: wrap;
      gap: 10px;
      margin-bottom: 14px;
    }

    .invoice-stack {
      display: flex;
      flex-direction: column;
      gap: 14px;
    }

    .invoice-item {
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-md);
      padding: 14px;
      background: var(--bg-surface-warm);
    }

    .invoice-top {
      display: flex;
      justify-content: space-between;
      align-items: center;
      flex-wrap: wrap;
      gap: 8px;
    }

    .inv-number {
      font-weight: 800;
      font-size: 13.5px;
      color: var(--bg-navy);
    }

    .inv-total {
      font-size: 17px;
      font-weight: 900;
      color: var(--bg-navy);
    }

    .num {
      text-align: right;
    }

    @media (max-width: 720px) {
      .two-col,
      .form-grid {
        grid-template-columns: 1fr;
      }

      .span-2 {
        grid-column: span 1;
      }
    }
  `,
})
export class OnboardingPageComponent {
  readonly session = inject(SessionContextService);
  private readonly api = inject(TenancyApiService);

  readonly standardPlanMinorUnits = 50_000;

  readonly isSystemRole = computed(() => this.session.role() === 'SYSTEM');
  readonly canViewInvoices = computed(
    () => this.session.role() === 'COMPANY_ADMIN' || this.session.role() === 'FINANCE_APPROVER',
  );
  readonly shortTenantId = computed(() => {
    const id = this.session.tenantId();
    return id ? `${id.slice(0, 8)}...` : 'Not set';
  });

  readonly model = signal<OnboardTenantRequest>({
    legalName: '',
    adminFullName: '',
    billingEmail: '',
    countryCode: 'US',
    paymentMethodBrand: 'VISA',
    paymentMethodLast4: '4242',
    paymentMethodToken: 'tok_mock_sandbox_001',
  });

  readonly onboardingForm = form(this.model, (schema) => {
    required(schema.legalName);
    maxLength(schema.legalName, 200);
    required(schema.adminFullName);
    maxLength(schema.adminFullName, 150);
    required(schema.billingEmail);
    email(schema.billingEmail);
    required(schema.countryCode);
    maxLength(schema.countryCode, 2);
    pattern(schema.countryCode, /^[A-Za-z]{2}$/);
    required(schema.paymentMethodBrand);
    required(schema.paymentMethodLast4);
    maxLength(schema.paymentMethodLast4, 4);
    pattern(schema.paymentMethodLast4, /^[0-9]{4}$/);
    required(schema.paymentMethodToken);
  });

  readonly onboardingBusy = signal(false);
  readonly onboardingError = signal<string | null>(null);
  readonly lastResult = signal<OnboardTenantResultDto | null>(null);

  readonly invoicesBusy = signal(false);
  readonly invoicesError = signal<string | null>(null);
  readonly invoices = signal<InvoiceDto[]>([]);

  onSubmit(event: Event): void {
    event.preventDefault();
    this.onboardingError.set(null);

    void submit(this.onboardingForm, async () => {
      this.onboardingBusy.set(true);
      const payload: OnboardTenantRequest = {
        ...this.model(),
        countryCode: this.model().countryCode.trim().toUpperCase(),
      };

      this.api.onboardTenant(payload).subscribe({
        next: (result) => {
          this.lastResult.set(result);
          this.session.setTenantId(result.tenantId);
          this.onboardingBusy.set(false);
        },
        error: (err: HttpErrorResponse) => {
          this.onboardingError.set(this.extractErrorMessage(err));
          this.onboardingBusy.set(false);
        },
      });
    });
  }

  viewTenantInvoices(tenantId: string): void {
    this.session.switchToTenantRole(tenantId, 'FINANCE_APPROVER');
    this.loadInvoices();
  }

  loadInvoices(): void {
    this.invoicesError.set(null);
    this.invoicesBusy.set(true);

    this.api.getInvoices('SOFTWARE').subscribe({
      next: (list) => {
        this.invoices.set(list);
        this.invoicesBusy.set(false);
      },
      error: (err: HttpErrorResponse) => {
        this.invoices.set([]);
        this.invoicesError.set(this.extractErrorMessage(err));
        this.invoicesBusy.set(false);
      },
    });
  }

  formatDate(iso: string): string {
    return new Intl.DateTimeFormat('en-US', {
      year: 'numeric',
      month: 'short',
      day: '2-digit',
    }).format(new Date(iso));
  }

  private extractErrorMessage(err: HttpErrorResponse): string {
    const problem = err.error as ProblemDetailsError | null;
    if (problem?.detail) {
      return `${problem.code ?? problem.title ?? err.status}: ${problem.detail}`;
    }

    return err.message || 'Request failed.';
  }
}
