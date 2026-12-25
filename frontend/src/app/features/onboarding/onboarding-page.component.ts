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
    <div class="page">
      <header class="page-header">
        <div>
          <p class="eyebrow">BR-01 &middot; BR-08 &middot; Tenancy &amp; Billing</p>
          <h1>Tenant Onboarding &amp; Software Invoices</h1>
          <p class="subtitle">
            Onboard a legal entity onto the Standard Plan and inspect its isolated software subscription invoices.
          </p>
        </div>

        <aside class="plan-card" aria-label="Standard Plan summary">
          <span class="plan-badge">STANDARD PLAN</span>
          <div class="plan-price">
            {{ standardPlanMinorUnits | money : 'USD' }}<span>/month</span>
          </div>
          <ul>
            <li>Flat monthly software subscription</li>
            <li>Separate from renewal pass-through fees</li>
            <li>Immutable audit log on activation</li>
          </ul>
        </aside>
      </header>

      <div class="grid">
        <section class="card" aria-labelledby="onboarding-heading">
          <div class="card-header">
            <h2 id="onboarding-heading">Onboard New Tenant</h2>
            <span class="role-chip" [class.ok]="isSystemRole()">
              Requires: SYSTEM
            </span>
          </div>

          @if (!isSystemRole()) {
            <div class="notice warn">
              Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>SYSTEM</strong> in the dev bar above to submit <code>POST /api/v1/tenants</code>.
            </div>
          }

          <form (submit)="onSubmit($event)" novalidate class="form-grid">
            <label class="form-field span-2">
              <span>Legal Entity Name</span>
              <input type="text" [formField]="onboardingForm.legalName" placeholder="Acme Robotics Inc." />
              @if (onboardingForm.legalName().touched() && onboardingForm.legalName().invalid()) {
                <small class="error">Legal entity name is required.</small>
              }
            </label>

            <label class="form-field">
              <span>Company Admin Name</span>
              <input type="text" [formField]="onboardingForm.adminFullName" placeholder="Ada Lovelace" />
              @if (onboardingForm.adminFullName().touched() && onboardingForm.adminFullName().invalid()) {
                <small class="error">Admin name is required.</small>
              }
            </label>

            <label class="form-field">
              <span>Billing Email</span>
              <input type="email" [formField]="onboardingForm.billingEmail" placeholder="billing@acmerobotics.com" />
              @if (onboardingForm.billingEmail().touched() && onboardingForm.billingEmail().invalid()) {
                <small class="error">Enter a valid billing email.</small>
              }
            </label>

            <label class="form-field">
              <span>Country Code (ISO-2)</span>
              <input type="text" [formField]="onboardingForm.countryCode" placeholder="US" />
              @if (onboardingForm.countryCode().touched() && onboardingForm.countryCode().invalid()) {
                <small class="error">Enter a 2-letter ISO code (e.g., US, DE).</small>
              }
            </label>

            <label class="form-field">
              <span>Payment Method Brand (Mock)</span>
              <select [formField]="onboardingForm.paymentMethodBrand">
                <option value="VISA">VISA</option>
                <option value="MASTERCARD">MASTERCARD</option>
                <option value="ACH_MOCK">ACH_MOCK</option>
              </select>
            </label>

            <label class="form-field">
              <span>Card / Account Last 4</span>
              <input type="text" [formField]="onboardingForm.paymentMethodLast4" placeholder="4242" />
              @if (onboardingForm.paymentMethodLast4().touched() && onboardingForm.paymentMethodLast4().invalid()) {
                <small class="error">Must be exactly 4 digits.</small>
              }
            </label>

            <label class="form-field">
              <span>Mock Payment Token</span>
              <input type="text" [formField]="onboardingForm.paymentMethodToken" placeholder="tok_mock_sandbox_001" />
              @if (onboardingForm.paymentMethodToken().touched() && onboardingForm.paymentMethodToken().invalid()) {
                <small class="error">Token is required.</small>
              }
            </label>

            <div class="actions span-2">
              <button
                type="submit"
                class="btn-primary"
                [disabled]="onboardingBusy() || !isSystemRole()"
              >
                {{ onboardingBusy() ? 'Onboarding...' : 'Activate Standard Plan & Issue Invoice' }}
              </button>
            </div>
          </form>

          @if (onboardingError()) {
            <div class="notice error-box" role="alert">
              {{ onboardingError() }}
            </div>
          }

          @if (lastResult(); as result) {
            <div class="notice success-box" role="status">
              <h3>Tenant Onboarded</h3>
              <dl class="meta-grid">
                <div>
                  <dt>Tenant ID</dt>
                  <dd class="mono">{{ result.tenantId }}</dd>
                </div>
                <div>
                  <dt>Subscription</dt>
                  <dd>{{ result.planTier }} ({{ result.subscriptionStatus }})</dd>
                </div>
                <div>
                  <dt>Monthly Fee</dt>
                  <dd>{{ result.monthlyAmountMinorUnits | money : result.currency }}</dd>
                </div>
                <div>
                  <dt>Billing Cycle</dt>
                  <dd>{{ result.periodStart }} &rarr; {{ result.periodEnd }}</dd>
                </div>
              </dl>
              <button
                type="button"
                class="btn-secondary"
                (click)="viewTenantInvoices(result.tenantId)"
              >
                Switch to FINANCE_APPROVER &amp; Load Invoices
              </button>
            </div>
          }
        </section>

        <section class="card" aria-labelledby="invoices-heading">
          <div class="card-header">
            <h2 id="invoices-heading">Software Invoices</h2>
            <span class="role-chip" [class.ok]="canViewInvoices()">
              Requires: COMPANY_ADMIN / FINANCE_APPROVER
            </span>
          </div>

          <div class="invoice-toolbar">
            <div class="tenant-indicator">
              Active Tenant:
              <code class="mono">{{ session.tenantId() || 'none' }}</code>
            </div>
            <button
              type="button"
              class="btn-secondary"
              (click)="loadInvoices()"
              [disabled]="invoicesBusy() || !session.tenantId()"
            >
              {{ invoicesBusy() ? 'Loading...' : 'Refresh Invoices' }}
            </button>
          </div>

          @if (invoicesError()) {
            <div class="notice error-box" role="alert">
              {{ invoicesError() }}
            </div>
          }

          @if (!invoicesBusy() && !invoicesError() && invoices().length === 0) {
            <p class="empty-state">
              No invoices loaded yet. Onboard a tenant and switch to <strong>FINANCE_APPROVER</strong> or <strong>COMPANY_ADMIN</strong> to view isolated software invoices.
            </p>
          }

          @for (invoice of invoices(); track invoice.invoiceId) {
            <article class="invoice-item">
              <div class="invoice-top">
                <div>
                  <span class="inv-number mono">{{ invoice.invoiceNumber }}</span>
                  <span class="inv-badge">{{ invoice.invoiceType }}</span>
                  <span class="status-badge">{{ invoice.status }}</span>
                </div>
                <strong class="inv-total">
                  {{ invoice.totalAmountMinorUnits | money : invoice.currency }}
                </strong>
              </div>

              <div class="invoice-dates">
                Issued: {{ formatDate(invoice.issuedAtUtc) }} &middot; Due: {{ formatDate(invoice.dueAtUtc) }}
              </div>

              <table class="line-items">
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
                      <td><span class="cat-badge">{{ line.category }}</span></td>
                      <td>{{ line.description }}</td>
                      <td class="num">{{ line.quantity }}</td>
                      <td class="num">{{ line.lineTotalMinorUnits | money : line.currency }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </article>
          }
        </section>
      </div>
    </div>
  `,
  styles: `
    .page {
      max-width: 1200px;
      margin: 0 auto;
      padding: 2rem 1.25rem 3rem;
    }

    .page-header {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: stretch;
      gap: 1.5rem;
      margin-bottom: 1.75rem;
    }

    .eyebrow {
      text-transform: uppercase;
      letter-spacing: 0.08em;
      font-size: 0.72rem;
      font-weight: 700;
      color: #0284c7;
      margin: 0 0 0.4rem;
    }

    h1 {
      margin: 0;
      font-size: 1.9rem;
      color: #0f172a;
    }

    .subtitle {
      margin: 0.5rem 0 0;
      color: #475569;
      max-width: 60ch;
    }

    .plan-card {
      min-width: 260px;
      background: linear-gradient(135deg, #0f172a 0%, #1e293b 100%);
      color: #f8fafc;
      padding: 1.15rem 1.35rem;
      border-radius: 12px;
      box-shadow: 0 10px 24px rgba(15, 23, 42, 0.14);
    }

    .plan-badge {
      font-size: 0.7rem;
      font-weight: 700;
      letter-spacing: 0.08em;
      color: #38bdf8;
    }

    .plan-price {
      font-size: 1.85rem;
      font-weight: 800;
      margin: 0.35rem 0 0.65rem;
    }

    .plan-price span {
      font-size: 0.88rem;
      font-weight: 400;
      color: #cbd5e1;
      margin-left: 0.2rem;
    }

    .plan-card ul {
      margin: 0;
      padding-left: 1.1rem;
      font-size: 0.82rem;
      color: #e2e8f0;
      line-height: 1.5;
    }

    .grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(460px, 1fr));
      gap: 1.5rem;
    }

    .card {
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 12px;
      padding: 1.35rem;
      box-shadow: 0 2px 8px rgba(15, 23, 42, 0.04);
    }

    .card-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 0.75rem;
      margin-bottom: 1rem;
    }

    h2 {
      margin: 0;
      font-size: 1.2rem;
      color: #0f172a;
    }

    .role-chip {
      font-size: 0.7rem;
      font-weight: 700;
      padding: 0.2rem 0.5rem;
      border-radius: 999px;
      background: #fef3c7;
      color: #92400e;
      white-space: nowrap;
    }

    .role-chip.ok {
      background: #dcfce7;
      color: #166534;
    }

    .form-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 0.9rem;
    }

    .span-2 {
      grid-column: span 2;
    }

    .form-field {
      display: flex;
      flex-direction: column;
      gap: 0.3rem;
      font-size: 0.84rem;
      font-weight: 600;
      color: #334155;
    }

    input,
    select {
      padding: 0.5rem 0.65rem;
      border: 1px solid #cbd5e1;
      border-radius: 6px;
      font-size: 0.9rem;
      font-family: inherit;
    }

    input:focus,
    select:focus {
      outline: 2px solid #0284c7;
      outline-offset: 1px;
      border-color: #0284c7;
    }

    .error {
      color: #b91c1c;
      font-size: 0.75rem;
      font-weight: 500;
    }

    .actions {
      margin-top: 0.35rem;
    }

    .btn-primary,
    .btn-secondary {
      border: none;
      border-radius: 6px;
      padding: 0.6rem 1rem;
      font-weight: 600;
      cursor: pointer;
      font-size: 0.88rem;
    }

    .btn-primary {
      width: 100%;
      background: #0284c7;
      color: #ffffff;
    }

    .btn-primary:hover:not(:disabled) {
      background: #0369a1;
    }

    .btn-secondary {
      background: #0f172a;
      color: #f8fafc;
    }

    .btn-primary:disabled,
    .btn-secondary:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }

    .notice {
      margin-top: 1rem;
      padding: 0.85rem 1rem;
      border-radius: 8px;
      font-size: 0.85rem;
    }

    .warn {
      margin-top: 0;
      margin-bottom: 1rem;
      background: #fffbeb;
      border: 1px solid #fcd34d;
      color: #92400e;
    }

    .error-box {
      background: #fef2f2;
      border: 1px solid #fecaca;
      color: #991b1b;
    }

    .success-box {
      background: #f0fdf4;
      border: 1px solid #bbf7d0;
      color: #14532d;
    }

    .success-box h3 {
      margin: 0 0 0.6rem;
      font-size: 0.98rem;
    }

    .meta-grid {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 0.5rem 1rem;
      margin: 0 0 0.85rem;
    }

    .meta-grid dt {
      font-size: 0.72rem;
      text-transform: uppercase;
      color: #166534;
    }

    .meta-grid dd {
      margin: 0.1rem 0 0;
      font-weight: 600;
      font-size: 0.82rem;
      word-break: break-all;
    }

    .invoice-toolbar {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 0.75rem;
      margin-bottom: 1rem;
      font-size: 0.82rem;
      color: #475569;
    }

    .tenant-indicator {
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .empty-state {
      color: #64748b;
      font-size: 0.88rem;
      padding: 1.5rem 0;
      text-align: center;
    }

    .invoice-item {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.9rem;
      margin-bottom: 0.85rem;
    }

    .invoice-top {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 0.5rem;
    }

    .inv-number {
      font-weight: 700;
      font-size: 0.9rem;
      margin-right: 0.5rem;
    }

    .inv-badge,
    .status-badge,
    .cat-badge {
      font-size: 0.68rem;
      font-weight: 700;
      padding: 0.15rem 0.45rem;
      border-radius: 4px;
      margin-right: 0.35rem;
    }

    .inv-badge {
      background: #e0f2fe;
      color: #0369a1;
    }

    .status-badge {
      background: #f1f5f9;
      color: #334155;
    }

    .cat-badge {
      background: #ede9fe;
      color: #5b21b6;
    }

    .inv-total {
      font-size: 1.1rem;
      color: #0f172a;
    }

    .invoice-dates {
      font-size: 0.76rem;
      color: #64748b;
      margin: 0.35rem 0 0.75rem;
    }

    .line-items {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.8rem;
    }

    .line-items th,
    .line-items td {
      text-align: left;
      padding: 0.45rem 0.35rem;
      border-top: 1px solid #f1f5f9;
    }

    .line-items th {
      color: #64748b;
      font-weight: 600;
    }

    .num {
      text-align: right !important;
    }

    .mono {
      font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
    }

    @media (max-width: 720px) {
      .grid {
        grid-template-columns: 1fr;
      }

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
