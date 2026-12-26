import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import {
  RenewalInstructionDecision,
  RenewalOrderDto,
} from '../../core/models/payments.models';
import { InvoiceDto, ProblemDetailsError } from '../../core/models/tenancy.models';
import { MoneyPipe } from '../../core/pipes/money.pipe';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { PaymentsApiService } from '../../core/services/payments-api.service';
import { SessionContextService } from '../../core/services/session-context.service';
import { TenancyApiService } from '../../core/services/tenancy-api.service';

@Component({
  selector: 'app-renewals-page',
  standalone: true,
  imports: [MoneyPipe],
  template: `
    <div class="page">
      <header class="page-header">
        <div>
          <p class="eyebrow">BR-03 &middot; BR-04 &middot; BR-06 &middot; BR-08 &middot; Renewals &amp; Finance</p>
          <h1>Renewal Quotes, Finance Approvals &amp; Invoices</h1>
          <p class="subtitle">
            Review itemized quotes, instruct Pay or Let Lapse (IP Manager), approve spending (Finance Approver), download verified PTO Receipt PDFs, and inspect separated Software vs. Renewal invoices.
          </p>
        </div>

        <button
          type="button"
          class="btn-secondary"
          (click)="refreshAll()"
          [disabled]="loading() || !hasTenant()"
        >
          {{ loading() ? 'Refreshing...' : 'Refresh' }}
        </button>
      </header>

      @if (!hasTenant()) {
        <div class="notice warn">
          No <strong>X-Tenant-Id</strong> is set. Onboard a tenant on <strong>Onboarding</strong> or paste a Tenant UUID into the dev bar above.
        </div>
      }

      @if (errorMessage()) {
        <div class="notice error-banner" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="notice ok-banner" role="status">{{ successMessage() }}</div>
      }

      <section class="card" aria-labelledby="renewals-heading">
        <div class="card-header">
          <h2 id="renewals-heading">Renewal Orders</h2>
          <div class="role-pills">
            <span class="pill" [class.ok]="isIpManager()">Pay/Lapse: IP_MANAGER</span>
            <span class="pill" [class.ok]="isFinanceApprover()">Approve: FINANCE_APPROVER</span>
          </div>
        </div>

        @if (renewals().length === 0 && !loading()) {
          <div class="empty-state">
            <p>No renewal orders yet.</p>
            <small>Verify a deadline on <strong>Portfolio &amp; Docketing</strong> to automatically generate an itemized quote.</small>
          </div>
        } @else {
          <div class="table-wrap">
            <table class="data-table">
              <thead>
                <tr>
                  <th>Window</th>
                  <th>Channel</th>
                  <th>Due Date</th>
                  <th>PTO Fee</th>
                  <th>Agent Fee</th>
                  <th>Service Fee</th>
                  <th>Total Quote</th>
                  <th>Status</th>
                  <th>Receipt / Actions</th>
                </tr>
              </thead>
              <tbody>
                @for (order of renewals(); track order.id) {
                  <tr>
                    <td>
                      <strong>{{ order.jurisdictionCode }} &middot; {{ order.windowLabel }}</strong>
                      <div class="sub">{{ order.assetType }}</div>
                    </td>
                    <td><code>{{ order.channel }}</code></td>
                    <td>{{ order.dueDate }}</td>
                    <td>{{ order.quotedPtoFeeMinorUnits | money : order.currency }}</td>
                    <td>{{ order.quotedAgentFeeMinorUnits | money : order.currency }}</td>
                    <td>{{ order.quotedServiceFeeMinorUnits | money : order.currency }}</td>
                    <td><strong>{{ order.quotedTotalMinorUnits | money : order.currency }}</strong></td>
                    <td>
                      <span class="status-badge" [attr.data-status]="order.status">
                        {{ order.status }}
                      </span>
                      @if (order.lastExceptionReason) {
                        <div class="exc-note">{{ order.lastExceptionReason }}</div>
                      }
                    </td>
                    <td class="actions-cell">
                      @if (order.status === 'ESTIMATED' && isIpManager()) {
                        <button
                          type="button"
                          class="btn-pay"
                          (click)="instruct(order.id, 'PAY')"
                          [disabled]="busyOrderId() === order.id"
                        >
                          Pay
                        </button>
                        <button
                          type="button"
                          class="btn-lapse"
                          (click)="instruct(order.id, 'LAPSE')"
                          [disabled]="busyOrderId() === order.id"
                        >
                          Let Lapse
                        </button>
                      } @else if (order.status === 'INSTRUCTED_PAY' && isFinanceApprover()) {
                        <button
                          type="button"
                          class="btn-approve"
                          (click)="approve(order.id)"
                          [disabled]="busyOrderId() === order.id"
                        >
                          Approve Payment
                        </button>
                      } @else if (order.status === 'CONFIRMED_PAID' && order.confirmedReceiptDocumentId) {
                        <button
                          type="button"
                          class="btn-doc"
                          (click)="downloadReceipt(order)"
                        >
                          Download Receipt PDF
                        </button>
                      } @else if (order.status === 'ESTIMATED') {
                        <small class="muted">Switch to IP_MANAGER</small>
                      } @else if (order.status === 'INSTRUCTED_PAY') {
                        <small class="muted">Awaiting FINANCE_APPROVER</small>
                      } @else {
                        <small class="muted">Attempts: {{ order.attemptCount }}</small>
                      }
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        }
      </section>

      <section class="card" aria-labelledby="invoices-heading">
        <div class="card-header">
          <h2 id="invoices-heading">Separated Client Invoices (BR-08)</h2>
          <div class="tab-bar">
            <button
              type="button"
              class="tab"
              [class.active]="invoiceFilter() === 'ALL'"
              (click)="setInvoiceFilter('ALL')"
            >
              All
            </button>
            <button
              type="button"
              class="tab"
              [class.active]="invoiceFilter() === 'SOFTWARE'"
              (click)="setInvoiceFilter('SOFTWARE')"
            >
              Software
            </button>
            <button
              type="button"
              class="tab"
              [class.active]="invoiceFilter() === 'RENEWAL'"
              (click)="setInvoiceFilter('RENEWAL')"
            >
              Renewal
            </button>
          </div>
        </div>

        @if (!canViewInvoices()) {
          <div class="notice warn">
            Switch to <strong>FINANCE_APPROVER</strong> or <strong>COMPANY_ADMIN</strong> to view separated Software &amp; Renewal invoices.
          </div>
        } @else if (invoices().length === 0) {
          <div class="empty-state">
            <p>No invoices found for filter <strong>{{ invoiceFilter() }}</strong>.</p>
          </div>
        } @else {
          <div class="invoice-list">
            @for (inv of invoices(); track inv.invoiceId) {
              <article class="invoice-card">
                <div class="invoice-head">
                  <div>
                    <span class="inv-type" [class.renewal]="inv.invoiceType === 'RENEWAL'">
                      {{ inv.invoiceType }}
                    </span>
                    <strong class="inv-num">{{ inv.invoiceNumber }}</strong>
                  </div>
                  <strong class="inv-total">
                    {{ inv.totalAmountMinorUnits | money : inv.currency }}
                  </strong>
                </div>
                <ul class="line-items">
                  @for (li of inv.lineItems; track li.lineItemId) {
                    <li>
                      <span>
                        <code class="cat">{{ li.category }}</code> {{ li.description }}
                      </span>
                      <strong>{{ li.lineTotalMinorUnits | money : li.currency }}</strong>
                    </li>
                  }
                </ul>
              </article>
            }
          </div>
        }
      </section>
    </div>
  `,
  styles: `
    .page {
      max-width: 1280px;
      margin: 0 auto;
      padding: 1.5rem 1.25rem 3rem;
      display: flex;
      flex-direction: column;
      gap: 1.25rem;
    }

    .page-header {
      display: flex;
      justify-content: space-between;
      align-items: flex-start;
      flex-wrap: wrap;
      gap: 1rem;
    }

    .eyebrow {
      margin: 0 0 0.25rem;
      font-size: 0.75rem;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: #0284c7;
    }

    h1 {
      margin: 0;
      font-size: 1.6rem;
      color: #0f172a;
    }

    .subtitle {
      margin: 0.35rem 0 0;
      color: #475569;
      font-size: 0.9rem;
      max-width: 760px;
    }

    .card {
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 10px;
      padding: 1.25rem;
    }

    .card-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      flex-wrap: wrap;
      gap: 0.75rem;
      margin-bottom: 1rem;
    }

    .card-header h2 {
      margin: 0;
      font-size: 1.05rem;
      color: #0f172a;
    }

    .role-pills,
    .tab-bar {
      display: flex;
      gap: 0.45rem;
      flex-wrap: wrap;
    }

    .pill {
      font-size: 0.7rem;
      font-weight: 700;
      padding: 0.2rem 0.55rem;
      border-radius: 999px;
      background: #f1f5f9;
      color: #475569;
    }

    .pill.ok {
      background: #dcfce7;
      color: #166534;
    }

    .notice {
      padding: 0.7rem 0.9rem;
      border-radius: 6px;
      font-size: 0.85rem;
    }

    .notice.warn {
      background: #fef3c7;
      color: #92400e;
      border: 1px solid #fcd34d;
    }

    .notice.error-banner {
      background: #fee2e2;
      color: #991b1b;
      border: 1px solid #fca5a5;
    }

    .notice.ok-banner {
      background: #dcfce7;
      color: #166534;
      border: 1px solid #86efac;
    }

    .table-wrap {
      overflow-x: auto;
    }

    .data-table {
      width: 100%;
      border-collapse: collapse;
      font-size: 0.82rem;
    }

    .data-table th,
    .data-table td {
      text-align: left;
      padding: 0.55rem 0.6rem;
      border-bottom: 1px solid #e2e8f0;
      vertical-align: top;
    }

    .data-table th {
      background: #f8fafc;
      color: #334155;
      font-size: 0.72rem;
      text-transform: uppercase;
    }

    .sub {
      font-size: 0.72rem;
      color: #64748b;
    }

    .status-badge {
      display: inline-block;
      padding: 0.16rem 0.5rem;
      border-radius: 999px;
      font-size: 0.68rem;
      font-weight: 700;
      background: #e2e8f0;
      color: #334155;
    }

    .status-badge[data-status='CONFIRMED_PAID'] {
      background: #dcfce7;
      color: #166534;
    }

    .status-badge[data-status='EXCEPTION'] {
      background: #fee2e2;
      color: #991b1b;
    }

    .status-badge[data-status='AWAITING_CONFIRMATION'] {
      background: #fef3c7;
      color: #92400e;
    }

    .status-badge[data-status='APPROVED'],
    .status-badge[data-status='INSTRUCTED_PAY'] {
      background: #dbeafe;
      color: #1d4ed8;
    }

    .exc-note {
      margin-top: 0.25rem;
      font-size: 0.72rem;
      color: #991b1b;
      max-width: 240px;
    }

    .actions-cell {
      display: flex;
      gap: 0.4rem;
      flex-wrap: wrap;
    }

    button {
      cursor: pointer;
      font-family: inherit;
      font-weight: 600;
      border-radius: 6px;
      border: none;
      font-size: 0.76rem;
      padding: 0.35rem 0.7rem;
    }

    button:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }

    .btn-secondary {
      background: #ffffff;
      border: 1px solid #cbd5e1;
      color: #0f172a;
      padding: 0.48rem 0.9rem;
    }

    .btn-pay {
      background: #0284c7;
      color: #ffffff;
    }

    .btn-lapse {
      background: #f1f5f9;
      color: #334155;
      border: 1px solid #cbd5e1;
    }

    .btn-approve {
      background: #0f766e;
      color: #ffffff;
    }

    .btn-doc {
      background: #eff6ff;
      color: #1d4ed8;
      border: 1px solid #bfdbfe;
    }

    .tab {
      background: #f1f5f9;
      color: #475569;
    }

    .tab.active {
      background: #0284c7;
      color: #ffffff;
    }

    .empty-state {
      text-align: center;
      padding: 1.75rem 1rem;
      color: #64748b;
      border: 1px dashed #cbd5e1;
      border-radius: 8px;
    }

    .invoice-list {
      display: flex;
      flex-direction: column;
      gap: 0.8rem;
    }

    .invoice-card {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.9rem;
      background: #f8fafc;
    }

    .invoice-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: 0.5rem;
    }

    .inv-type {
      font-size: 0.68rem;
      font-weight: 700;
      padding: 0.16rem 0.45rem;
      border-radius: 4px;
      background: #e0f2fe;
      color: #0369a1;
      margin-right: 0.45rem;
    }

    .inv-type.renewal {
      background: #ede9fe;
      color: #5b21b6;
    }

    .line-items {
      list-style: none;
      margin: 0;
      padding: 0;
      display: flex;
      flex-direction: column;
      gap: 0.35rem;
      font-size: 0.8rem;
    }

    .line-items li {
      display: flex;
      justify-content: space-between;
      gap: 0.5rem;
      padding-top: 0.3rem;
      border-top: 1px solid #e2e8f0;
    }

    .cat {
      font-size: 0.7rem;
      background: #e2e8f0;
      padding: 0.1rem 0.35rem;
      border-radius: 4px;
      margin-right: 0.35rem;
    }

    .muted {
      color: #64748b;
      font-size: 0.74rem;
    }
  `,
})
export class RenewalsPageComponent {
  readonly session = inject(SessionContextService);
  private readonly paymentsApi = inject(PaymentsApiService);
  private readonly docketingApi = inject(DocketingApiService);
  private readonly tenancyApi = inject(TenancyApiService);

  readonly renewals = signal<RenewalOrderDto[]>([]);
  readonly invoices = signal<InvoiceDto[]>([]);
  readonly invoiceFilter = signal<'ALL' | 'SOFTWARE' | 'RENEWAL'>('ALL');
  readonly loading = signal(false);
  readonly busyOrderId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  readonly hasTenant = computed(() => this.session.tenantId().length > 0);
  readonly isIpManager = computed(() => this.session.role() === 'IP_MANAGER');
  readonly isFinanceApprover = computed(() => this.session.role() === 'FINANCE_APPROVER');
  readonly canViewInvoices = computed(
    () =>
      this.session.role() === 'FINANCE_APPROVER' || this.session.role() === 'COMPANY_ADMIN',
  );

  constructor() {
    if (this.hasTenant()) {
      void this.refreshAll();
    }
  }

  async refreshAll(): Promise<void> {
    if (!this.hasTenant()) {
      this.renewals.set([]);
      this.invoices.set([]);
      return;
    }

    this.loading.set(true);
    this.errorMessage.set(null);
    try {
      const orders = await firstValueFrom(this.paymentsApi.listRenewals());
      this.renewals.set(orders);

      if (this.canViewInvoices()) {
        await this.loadInvoices();
      } else {
        this.invoices.set([]);
      }
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to load renewals.'));
    } finally {
      this.loading.set(false);
    }
  }

  async setInvoiceFilter(filter: 'ALL' | 'SOFTWARE' | 'RENEWAL'): Promise<void> {
    this.invoiceFilter.set(filter);
    if (this.hasTenant() && this.canViewInvoices()) {
      await this.loadInvoices();
    }
  }

  async instruct(orderId: string, decision: RenewalInstructionDecision): Promise<void> {
    this.busyOrderId.set(orderId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      await firstValueFrom(this.paymentsApi.instructRenewal(orderId, decision));
      this.successMessage.set(`Recorded ${decision} instruction.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to record instruction.'));
    } finally {
      this.busyOrderId.set(null);
    }
  }

  async approve(orderId: string): Promise<void> {
    this.busyOrderId.set(orderId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      await firstValueFrom(this.paymentsApi.approveRenewal(orderId));
      this.successMessage.set('Finance approval recorded and dispatch queued via Outbox.');
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to approve renewal.'));
    } finally {
      this.busyOrderId.set(null);
    }
  }

  async downloadReceipt(order: RenewalOrderDto): Promise<void> {
    if (!order.confirmedReceiptDocumentId) {
      return;
    }

    this.errorMessage.set(null);
    try {
      const blob = await firstValueFrom(
        this.docketingApi.downloadDocument(order.confirmedReceiptDocumentId),
      );
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = `receipt-${order.jurisdictionCode.toLowerCase()}-${order.windowLabel.toLowerCase()}.pdf`;
      anchor.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to download Receipt PDF.'));
    }
  }

  private async loadInvoices(): Promise<void> {
    const filter = this.invoiceFilter();
    const list = await firstValueFrom(
      this.tenancyApi.getInvoices(filter === 'ALL' ? undefined : filter),
    );
    this.invoices.set(list);
  }

  private extractError(err: unknown, fallback: string): string {
    if (err instanceof HttpErrorResponse) {
      const body = err.error as Partial<ProblemDetailsError> | null;
      if (body?.detail) {
        return body.detail;
      }
      if (typeof err.message === 'string' && err.message) {
        return err.message;
      }
    }
    return fallback;
  }
}
