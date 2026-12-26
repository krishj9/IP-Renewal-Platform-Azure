import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { FormField, form, required, submit } from '@angular/forms/signals';
import { firstValueFrom } from 'rxjs';
import {
  PaymentInstructionDto,
  PaymentInstrumentDto,
  PaymentInstrumentType,
  PaymentRail,
  RenewalInstructionDecision,
  RenewalOrderDto,
} from '../../core/models/payments.models';
import { InvoiceDto, ProblemDetailsError } from '../../core/models/tenancy.models';
import { MoneyPipe } from '../../core/pipes/money.pipe';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { PaymentsApiService } from '../../core/services/payments-api.service';
import { SessionContextService } from '../../core/services/session-context.service';
import { TenancyApiService } from '../../core/services/tenancy-api.service';

interface RegisterInstrumentFormModel {
  instrumentType: PaymentInstrumentType;
  externalToken: string;
  brandOrBank: string;
  last4: string;
  routingNumber9Digits: string;
  expMonth: string;
  expYear: string;
  instantVerified: boolean;
}

@Component({
  selector: 'app-renewals-page',
  standalone: true,
  imports: [MoneyPipe, FormField],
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
                      @if (order.cashReconciliationStatus && order.cashReconciliationStatus !== 'UNRECONCILED') {
                        <div class="sub">3-Way: <strong>{{ order.cashReconciliationStatus }}</strong></div>
                      }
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

      <section class="card" aria-labelledby="instruments-heading">
        <div class="card-header">
          <div>
            <h2 id="instruments-heading">Payment Methods</h2>
            <p class="section-subtitle">
              Add a company bank account (ACH) or credit card to pay invoices below.
              This demo uses safe mock tokens instead of real card or account numbers.
            </p>
          </div>
          <span class="pill" [class.ok]="canManageInstruments()">
            @if (canManageInstruments()) {
              Editable as {{ session.role() }}
            } @else {
              Requires COMPANY_ADMIN or FINANCE_APPROVER
            }
          </span>
        </div>

        <ol class="steps-bar" aria-label="How payment methods work">
          <li class="step" [class.done]="instruments().length > 0">
            <span class="step-num">1</span>
            <div>
              <strong>Add a payment method</strong>
              <small>Choose Bank Account or Credit Card on the right</small>
            </div>
          </li>
          <li class="step" [class.done]="hasVerifiedInstrument()">
            <span class="step-num">2</span>
            <div>
              <strong>Verify (if needed)</strong>
              <small>Cards are instant; ACH can use test deposits (32&cent; &amp; 45&cent;)</small>
            </div>
          </li>
          <li class="step" [class.done]="instructions().length > 0">
            <span class="step-num">3</span>
            <div>
              <strong>Pay an invoice</strong>
              <small>Use the Pay buttons in the Invoices section below</small>
            </div>
          </li>
        </ol>

        @if (!canManageInstruments()) {
          <div class="notice warn" style="margin-bottom: 1rem;">
            You are currently viewing as <strong>{{ session.role() }}</strong>. Switch to
            <strong>COMPANY_ADMIN</strong> or <strong>FINANCE_APPROVER</strong> in the top bar to add, verify, or use payment methods.
          </div>
        }

        <div class="rail-grid">
          <div class="rail-col">
            <h3 class="sub-heading">Saved Payment Methods</h3>
            @if (instruments().length === 0) {
              <div class="empty-state">
                <p><strong>No payment methods added yet.</strong></p>
                <small>Use the pre-filled form on the right to add a demo Bank Account or Credit Card in one click.</small>
              </div>
            } @else {
              <div class="instrument-list">
                @for (inst of instruments(); track inst.id) {
                  <article class="instrument-card">
                    <div class="instrument-top">
                      <div>
                        <span class="inv-type" [class.renewal]="inst.instrumentType === 'BANK_ACH'">
                          {{ inst.instrumentType === 'BANK_ACH' ? 'Bank ACH' : 'Credit Card' }}
                        </span>
                        <strong>{{ inst.brandOrBank }} &bull;&bull;&bull;&bull; {{ inst.last4 }}</strong>
                        @if (inst.routingLast4) {
                          <small class="muted"> &middot; Routing &bull;&bull;&bull;&bull;&bull;{{ inst.routingLast4 }}</small>
                        }
                        @if (inst.instrumentType === 'CARD' && inst.expMonth && inst.expYear) {
                          <small class="muted"> &middot; Exp {{ inst.expMonth }}/{{ inst.expYear }}</small>
                        }
                      </div>
                      <span class="status-badge" [attr.data-status]="inst.verificationStatus">
                        {{ inst.verificationStatus }}
                      </span>
                    </div>
                    <div class="sub">
                      @if (inst.verificationStatus === 'VERIFIED') {
                        Ready to use on invoices below.
                      } @else if (inst.verificationStatus === 'MICRO_DEPOSITS_SENT') {
                        Needs verification before you can pay with this account.
                      } @else if (inst.statusReason) {
                        {{ inst.statusReason }}
                      }
                    </div>
                    <div class="sub">Demo token: <code>{{ inst.externalToken }}</code></div>
                    @if (inst.verificationStatus === 'MICRO_DEPOSITS_SENT' && canManageInstruments()) {
                      <div class="micro-bar">
                        <span class="sub">Confirm the two test deposits (32&cent; &amp; 45&cent;, attempts {{ inst.failedVerifyAttempts }}/3):</span>
                        <button
                          type="button"
                          class="btn-approve"
                          (click)="verifyMicroDeposits(inst.id, 32, 45)"
                          [disabled]="busyInstrumentId() === inst.id"
                        >
                          Verify 32&cent; &amp; 45&cent;
                        </button>
                      </div>
                    }
                  </article>
                }
              </div>
            }

            <h3 class="sub-heading" style="margin-top: 1.15rem;">Payment Activity</h3>
            @if (instructions().length === 0) {
              <div class="empty-state compact">
                <small>No payments initiated yet. Once you have a verified method, click <strong>Pay</strong> on any issued invoice below.</small>
              </div>
            } @else {
              <div class="table-wrap">
                <table class="data-table">
                  <thead>
                    <tr>
                      <th>Method</th>
                      <th>Amount</th>
                      <th>Status</th>
                      <th>Reference</th>
                      <th>Next Action</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (pi of instructions(); track pi.id) {
                      <tr>
                        <td>
                          <code>{{ pi.rail === 'ACH_API' ? 'ACH Bank' : 'Credit Card' }}</code>
                          @if (pi.secCode) {
                            <div class="sub">Corporate {{ pi.secCode }}</div>
                          }
                        </td>
                        <td><strong>{{ pi.amountMinorUnits | money : pi.currency }}</strong></td>
                        <td>
                          <span class="status-badge" [attr.data-status]="pi.status">{{ pi.status }}</span>
                          @if (pi.returnOrDeclineCode) {
                            <div class="exc-note">{{ pi.returnOrDeclineCode }}</div>
                          }
                        </td>
                        <td>
                          <div class="sub"><code>{{ pi.externalTransactionId ?? 'pending' }}</code></div>
                          <div class="sub">Attempts: {{ pi.attemptCount }}</div>
                        </td>
                        <td>
                          @if (pi.status === 'AUTHORIZED' && isFinanceApprover()) {
                            <button
                              type="button"
                              class="btn-pay"
                              (click)="captureInstruction(pi.id)"
                              [disabled]="busyInstructionId() === pi.id"
                            >
                              Capture Charge
                            </button>
                          } @else if (pi.status === 'AUTHORIZED') {
                            <small class="muted">Switch to FINANCE_APPROVER to capture</small>
                          } @else {
                            <small class="muted">{{ pi.lastDetail ?? '—' }}</small>
                          }
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          </div>

          <form (submit)="onRegisterInstrument($event)" novalidate class="instrument-form">
            <div class="form-head">
              <h3 class="sub-heading" style="margin: 0;">Add a Payment Method</h3>
              <small class="sub">Pre-filled with sample values for quick testing</small>
            </div>

            <div class="type-toggle" role="group" aria-label="Payment method type">
              <button
                type="button"
                class="toggle-btn"
                [class.active]="instrumentTypeValue() === 'BANK_ACH'"
                (click)="selectInstrumentType('BANK_ACH')"
              >
                Bank Account (ACH)
              </button>
              <button
                type="button"
                class="toggle-btn"
                [class.active]="instrumentTypeValue() === 'CARD'"
                (click)="selectInstrumentType('CARD')"
              >
                Credit Card
              </button>
            </div>

            <label class="field">
              <span>{{ instrumentTypeValue() === 'BANK_ACH' ? 'Bank Name' : 'Card Brand' }}</span>
              <input
                type="text"
                [formField]="instrumentForm.brandOrBank"
                [placeholder]="instrumentTypeValue() === 'BANK_ACH' ? 'e.g., Silicon Valley Commercial Bank' : 'e.g., Visa Corporate'"
              />
            </label>

            <div class="row-2">
              <label class="field">
                <span>Last 4 Digits</span>
                <input
                  type="text"
                  [formField]="instrumentForm.last4"
                  [placeholder]="instrumentTypeValue() === 'BANK_ACH' ? '6789' : '4242'"
                />
              </label>

              @if (instrumentTypeValue() === 'BANK_ACH') {
                <label class="field">
                  <span>Routing Number (9 digits)</span>
                  <input type="text" [formField]="instrumentForm.routingNumber9Digits" placeholder="021000021" />
                </label>
              } @else {
                <label class="field">
                  <span>Expiry (MM / YYYY)</span>
                  <div class="row-2">
                    <input type="text" [formField]="instrumentForm.expMonth" placeholder="12" />
                    <input type="text" [formField]="instrumentForm.expYear" placeholder="2029" />
                  </div>
                </label>
              }
            </div>

            @if (instrumentTypeValue() === 'BANK_ACH') {
              <label class="checkbox-field">
                <input type="checkbox" [formField]="instrumentForm.instantVerified" />
                <span>Skip test deposits (mark bank account as verified immediately)</span>
              </label>
            }

            <details class="advanced-box">
              <summary>Advanced: Mock vault token</summary>
              <label class="field" style="margin-top: 0.5rem;">
                <span>Token ID <small class="muted">(never enter a real card or bank number)</small></span>
                <input
                  type="text"
                  [formField]="instrumentForm.externalToken"
                  [placeholder]="instrumentTypeValue() === 'BANK_ACH' ? 'ba_tok_acme_treasury_01' : 'pm_cc_acme_corp_01'"
                />
              </label>
              <small class="sub">
                {{ instrumentTypeValue() === 'BANK_ACH'
                  ? 'Corporate ACH tokens start with ba_tok_ (PCI-DSS SAQ-A safe mock).'
                  : 'Card tokens start with pm_cc_ (PCI-DSS SAQ-A safe mock).' }}
              </small>
            </details>

            <button
              type="submit"
              class="btn-approve btn-block"
              [disabled]="savingInstrument() || !canManageInstruments() || !hasTenant()"
            >
              @if (savingInstrument()) {
                Adding...
              } @else if (instrumentTypeValue() === 'BANK_ACH') {
                Add Bank Account
              } @else {
                Add Credit Card
              }
            </button>

            <small class="sub center-hint">
              Simulated environment &mdash; no real money is charged.
            </small>
          </form>
        </div>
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
                    <span class="status-badge" [attr.data-status]="inv.status" style="margin-left: 0.45rem;">
                      {{ inv.status }}
                    </span>
                  </div>
                  <div class="actions-cell">
                    @if (inv.status === 'ISSUED' && canManageInstruments() && verifiedCardInstrument()) {
                      <button
                        type="button"
                        class="btn-pay"
                        (click)="fundInvoice(inv, 'CREDIT_CARD_API')"
                        [disabled]="busyInstructionId() === inv.invoiceId"
                      >
                        Pay with Card
                      </button>
                    }
                    @if (inv.status === 'ISSUED' && canManageInstruments() && verifiedAchInstrument()) {
                      <button
                        type="button"
                        class="btn-approve"
                        (click)="fundInvoice(inv, 'ACH_API')"
                        [disabled]="busyInstructionId() === inv.invoiceId"
                      >
                        Pay with ACH
                      </button>
                    }
                    <strong class="inv-total">
                      {{ inv.totalAmountMinorUnits | money : inv.currency }}
                    </strong>
                  </div>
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

    .rail-grid {
      display: grid;
      grid-template-columns: 1.5fr 1fr;
      gap: 1.15rem;
      align-items: start;
    }

    @media (max-width: 960px) {
      .rail-grid {
        grid-template-columns: 1fr;
      }
    }

    .sub-heading {
      margin: 0 0 0.65rem;
      font-size: 0.88rem;
      color: #1e293b;
    }

    .instrument-list {
      display: flex;
      flex-direction: column;
      gap: 0.65rem;
    }

    .instrument-card {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.75rem;
      background: #f8fafc;
      display: flex;
      flex-direction: column;
      gap: 0.35rem;
    }

    .instrument-top,
    .micro-bar {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 0.5rem;
      flex-wrap: wrap;
    }

    .instrument-form {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.9rem;
      background: #f8fafc;
      display: flex;
      flex-direction: column;
      gap: 0.65rem;
    }

    .field {
      display: flex;
      flex-direction: column;
      gap: 0.25rem;
      font-size: 0.78rem;
    }

    .field span {
      font-weight: 600;
      color: #334155;
    }

    .field input,
    .field select {
      border: 1px solid #cbd5e1;
      border-radius: 6px;
      padding: 0.42rem 0.55rem;
      font-size: 0.82rem;
      font-family: inherit;
    }

    .row-2 {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 0.5rem;
    }

    .checkbox-field {
      display: flex;
      align-items: center;
      gap: 0.45rem;
      font-size: 0.78rem;
      color: #334155;
    }

    .section-subtitle {
      margin: 0.25rem 0 0;
      font-size: 0.82rem;
      color: #64748b;
      max-width: 680px;
    }

    .steps-bar {
      list-style: none;
      margin: 0 0 1rem;
      padding: 0;
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 0.65rem;
    }

    @media (max-width: 760px) {
      .steps-bar {
        grid-template-columns: 1fr;
      }
    }

    .step {
      display: flex;
      align-items: flex-start;
      gap: 0.6rem;
      padding: 0.65rem 0.75rem;
      border-radius: 8px;
      border: 1px solid #e2e8f0;
      background: #f8fafc;
    }

    .step.done {
      border-color: #86efac;
      background: #f0fdf4;
    }

    .step-num {
      flex-shrink: 0;
      width: 22px;
      height: 22px;
      border-radius: 999px;
      background: #e2e8f0;
      color: #334155;
      font-size: 0.74rem;
      font-weight: 700;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .step.done .step-num {
      background: #16a34a;
      color: #ffffff;
    }

    .step strong {
      display: block;
      font-size: 0.8rem;
      color: #0f172a;
    }

    .step small {
      display: block;
      font-size: 0.73rem;
      color: #64748b;
    }

    .empty-state.compact {
      padding: 1rem;
    }

    .form-head {
      display: flex;
      flex-direction: column;
      gap: 0.15rem;
    }

    .type-toggle {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 0.35rem;
      background: #e2e8f0;
      padding: 0.25rem;
      border-radius: 8px;
    }

    .toggle-btn {
      background: transparent;
      color: #334155;
      padding: 0.42rem 0.6rem;
      border-radius: 6px;
      font-size: 0.78rem;
      font-weight: 600;
    }

    .toggle-btn.active {
      background: #ffffff;
      color: #0f172a;
      box-shadow: 0 1px 2px rgba(15, 23, 42, 0.1);
    }

    .advanced-box {
      border: 1px solid #e2e8f0;
      border-radius: 6px;
      padding: 0.45rem 0.6rem;
      background: #ffffff;
      font-size: 0.76rem;
    }

    .advanced-box summary {
      cursor: pointer;
      color: #475569;
      font-weight: 600;
    }

    .btn-block {
      width: 100%;
      padding: 0.55rem 0.8rem;
      font-size: 0.82rem;
    }

    .center-hint {
      text-align: center;
    }

    .status-badge[data-status='VERIFIED'],
    .status-badge[data-status='CAPTURED'],
    .status-badge[data-status='SETTLED_PROVISIONAL'],
    .status-badge[data-status='PAID'] {
      background: #dcfce7;
      color: #166534;
    }

    .status-badge[data-status='MICRO_DEPOSITS_SENT'],
    .status-badge[data-status='ACCEPTED_BY_ODFI'],
    .status-badge[data-status='AUTHORIZED'],
    .status-badge[data-status='AWAITING_GATEWAY_CONFIRMATION'] {
      background: #fef3c7;
      color: #92400e;
    }

    .status-badge[data-status='VERIFICATION_LOCKED'],
    .status-badge[data-status='DEBIT_FILTER_BLOCKED'],
    .status-badge[data-status='INVALIDATED'],
    .status-badge[data-status='RETURNED'],
    .status-badge[data-status='DISPUTED'],
    .status-badge[data-status='DECLINED'] {
      background: #fee2e2;
      color: #991b1b;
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
  readonly instruments = signal<PaymentInstrumentDto[]>([]);
  readonly instructions = signal<PaymentInstructionDto[]>([]);
  readonly invoiceFilter = signal<'ALL' | 'SOFTWARE' | 'RENEWAL'>('ALL');
  readonly loading = signal(false);
  readonly savingInstrument = signal(false);
  readonly busyOrderId = signal<string | null>(null);
  readonly busyInstrumentId = signal<string | null>(null);
  readonly busyInstructionId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  private readonly instrumentFormModel = signal<RegisterInstrumentFormModel>({
    instrumentType: 'BANK_ACH',
    externalToken: 'ba_tok_acme_treasury_01',
    brandOrBank: 'Silicon Valley Commercial Bank',
    last4: '6789',
    routingNumber9Digits: '021000021',
    expMonth: '12',
    expYear: '2029',
    instantVerified: false,
  });

  readonly instrumentForm = form(this.instrumentFormModel, (path) => {
    required(path.instrumentType);
    required(path.externalToken);
    required(path.brandOrBank);
    required(path.last4);
  });

  readonly instrumentTypeValue = computed(() => this.instrumentFormModel().instrumentType);
  readonly hasTenant = computed(() => this.session.tenantId().length > 0);
  readonly isIpManager = computed(() => this.session.role() === 'IP_MANAGER');
  readonly isFinanceApprover = computed(() => this.session.role() === 'FINANCE_APPROVER');
  readonly canViewInvoices = computed(
    () =>
      this.session.role() === 'FINANCE_APPROVER' || this.session.role() === 'COMPANY_ADMIN',
  );
  readonly canManageInstruments = computed(
    () =>
      this.session.role() === 'FINANCE_APPROVER' || this.session.role() === 'COMPANY_ADMIN',
  );
  readonly verifiedCardInstrument = computed(
    () =>
      this.instruments().find(
        (i) => i.instrumentType === 'CARD' && i.verificationStatus === 'VERIFIED',
      ) ?? null,
  );
  readonly verifiedAchInstrument = computed(
    () =>
      this.instruments().find(
        (i) => i.instrumentType === 'BANK_ACH' && i.verificationStatus === 'VERIFIED',
      ) ?? null,
  );
  readonly hasVerifiedInstrument = computed(
    () => this.verifiedCardInstrument() !== null || this.verifiedAchInstrument() !== null,
  );

  selectInstrumentType(type: PaymentInstrumentType): void {
    if (type === this.instrumentFormModel().instrumentType) {
      return;
    }

    if (type === 'CARD') {
      this.instrumentFormModel.set({
        instrumentType: 'CARD',
        externalToken: 'pm_cc_acme_corp_01',
        brandOrBank: 'Visa Corporate',
        last4: '4242',
        routingNumber9Digits: '',
        expMonth: '12',
        expYear: '2029',
        instantVerified: true,
      });
    } else {
      this.instrumentFormModel.set({
        instrumentType: 'BANK_ACH',
        externalToken: 'ba_tok_acme_treasury_01',
        brandOrBank: 'Silicon Valley Commercial Bank',
        last4: '6789',
        routingNumber9Digits: '021000021',
        expMonth: '12',
        expYear: '2029',
        instantVerified: false,
      });
    }
  }

  constructor() {
    if (this.hasTenant()) {
      void this.refreshAll();
    }
  }

  async refreshAll(): Promise<void> {
    if (!this.hasTenant()) {
      this.renewals.set([]);
      this.invoices.set([]);
      this.instruments.set([]);
      this.instructions.set([]);
      return;
    }

    this.loading.set(true);
    this.errorMessage.set(null);
    try {
      const [orders, inst, instr] = await Promise.all([
        firstValueFrom(this.paymentsApi.listRenewals()),
        typeof this.paymentsApi.listPaymentInstruments === 'function'
          ? firstValueFrom(this.paymentsApi.listPaymentInstruments())
          : Promise.resolve<PaymentInstrumentDto[]>([]),
        typeof this.paymentsApi.listPaymentInstructions === 'function'
          ? firstValueFrom(this.paymentsApi.listPaymentInstructions())
          : Promise.resolve<PaymentInstructionDto[]>([]),
      ]);
      this.renewals.set(orders);
      this.instruments.set(inst);
      this.instructions.set(instr);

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

  async onRegisterInstrument(event: Event): Promise<void> {
    event.preventDefault();
    this.errorMessage.set(null);
    this.successMessage.set(null);

    await submit(this.instrumentForm, async () => {
      const v = this.instrumentFormModel();
      this.savingInstrument.set(true);
      try {
        const created = await firstValueFrom(
          this.paymentsApi.registerPaymentInstrument({
            instrumentType: v.instrumentType,
            externalToken: v.externalToken.trim(),
            brandOrBank: v.brandOrBank.trim(),
            last4: v.last4.trim(),
            routingNumber9Digits: v.instrumentType === 'BANK_ACH' ? v.routingNumber9Digits.trim() : null,
            expMonth: v.instrumentType === 'CARD' ? Number(v.expMonth) : null,
            expYear: v.instrumentType === 'CARD' ? Number(v.expYear) : null,
            instantVerified: v.instrumentType === 'CARD' ? true : v.instantVerified,
            isDefault: true,
          }),
        );
        const label = created.instrumentType === 'BANK_ACH' ? 'bank account' : 'credit card';
        const nextHint =
          created.verificationStatus === 'MICRO_DEPOSITS_SENT'
            ? ' Next: click "Verify 32¢ & 45¢" on the left to activate it.'
            : ' Next: click Pay on any issued invoice below.';
        this.successMessage.set(
          `Added ${label} •••• ${created.last4} (${created.verificationStatus}).${nextHint}`,
        );
        await this.refreshAll();
      } catch (err) {
        this.errorMessage.set(this.extractError(err, 'Failed to register payment instrument.'));
      } finally {
        this.savingInstrument.set(false);
      }
    });
  }

  async verifyMicroDeposits(instrumentId: string, a: number, b: number): Promise<void> {
    this.busyInstrumentId.set(instrumentId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(this.paymentsApi.verifyMicroDeposits(instrumentId, a, b));
      this.successMessage.set(
        res.verified
          ? 'Bank account micro-deposits verified (VERIFIED).'
          : `Micro-deposit mismatch (${res.verificationStatus}).`,
      );
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to verify micro-deposits.'));
    } finally {
      this.busyInstrumentId.set(null);
    }
  }

  async fundInvoice(invoice: InvoiceDto, rail: PaymentRail): Promise<void> {
    const inst =
      rail === 'CREDIT_CARD_API' ? this.verifiedCardInstrument() : this.verifiedAchInstrument();
    if (!inst) {
      return;
    }

    this.busyInstructionId.set(invoice.invoiceId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const created = await firstValueFrom(
        this.paymentsApi.createPaymentInstruction({
          rail,
          instrumentId: inst.id,
          renewalOrderId: null,
          invoiceId: invoice.invoiceId,
          invoiceKind: invoice.invoiceType,
          secCode: rail === 'ACH_API' ? 'CCD' : null,
          amountMinorUnits: invoice.totalAmountMinorUnits,
          currency: invoice.currency,
          direction: 'INBOUND_COLLECTION',
          autoCapture: false,
        }),
      );
      this.successMessage.set(`Submitted ${rail} payment instruction (${created.status}).`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to initiate payment instruction.'));
    } finally {
      this.busyInstructionId.set(null);
    }
  }

  async captureInstruction(instructionId: string): Promise<void> {
    this.busyInstructionId.set(instructionId);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const updated = await firstValueFrom(
        this.paymentsApi.capturePaymentInstruction(instructionId),
      );
      this.successMessage.set(`Captured card instruction (${updated.status}).`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to capture card authorization.'));
    } finally {
      this.busyInstructionId.set(null);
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
