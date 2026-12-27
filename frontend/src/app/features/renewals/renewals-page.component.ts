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
    <section class="hero">
      <div class="hero-inner">
        <div>
          <p class="hero-eyebrow">BR-03 &middot; BR-04 &middot; BR-06 &middot; BR-08 &middot; Renewals &amp; Finance</p>
          <h1 class="hero-title">Renewal Quotes, Approvals &amp; Payments</h1>
          <p class="hero-subtitle">
            Review itemized quotes, instruct Pay or Let Lapse (IP Manager), approve spending (Finance Approver), manage payment methods, and inspect separated Software vs. Renewal invoices.
          </p>
        </div>

        <div class="hero-actions">
          <button
            type="button"
            class="btn btn-hero-ghost"
            (click)="refreshAll()"
            [disabled]="loading() || !hasTenant()"
          >
            {{ loading() ? 'Refreshing...' : 'Refresh Workspace' }}
          </button>
        </div>
      </div>
    </section>

    <div class="page-container">
      <div class="kpi-grid">
        <div class="kpi-card navy">
          <span class="kpi-label">Renewal Quotes</span>
          <strong class="kpi-value">{{ renewals().length }}</strong>
          <span class="kpi-note">Itemized PTO + service fees</span>
        </div>
        <div class="kpi-card gold">
          <span class="kpi-label">Awaiting Approval</span>
          <strong class="kpi-value">{{ awaitingApprovalCount() }}</strong>
          <span class="kpi-note">Instructed Pay by IP Manager</span>
        </div>
        <div class="kpi-card green">
          <span class="kpi-label">Confirmed Paid</span>
          <strong class="kpi-value">{{ confirmedPaidCount() }}</strong>
          <span class="kpi-note">Verified with Receipt PDF</span>
        </div>
        <div class="kpi-card">
          <span class="kpi-label">Payment Methods</span>
          <strong class="kpi-value">{{ instruments().length }}</strong>
          <span class="kpi-note">{{ hasVerifiedInstrument() ? 'Ready to pay invoices' : 'Add or verify a method' }}</span>
        </div>
      </div>

      @if (!hasTenant()) {
        <div class="alert alert-warn">
          <span>No <strong>X-Tenant-Id</strong> is set. Onboard a tenant on <strong>Onboarding</strong> or paste a Tenant UUID into the header above.</span>
        </div>
      }

      @if (errorMessage()) {
        <div class="alert alert-error" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="alert alert-success" role="status">{{ successMessage() }}</div>
      }

      <section class="card" aria-labelledby="renewals-heading">
        <div class="card-header">
          <div>
            <h2 id="renewals-heading" class="card-title">Renewal Orders</h2>
            <p class="card-subtitle">Dual-control workflow: IP Manager instructs Pay, then Finance Approver releases spend.</p>
          </div>
          <div class="btn-row">
            <span class="pill" [class.ok]="isIpManager()">Pay/Lapse: IP_MANAGER</span>
            <span class="pill" [class.ok]="isFinanceApprover()">Approve: FINANCE_APPROVER</span>
          </div>
        </div>

        <div class="card-body">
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
                        <div class="sub-text">{{ order.assetType }}</div>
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
                          <div class="sub-text">3-Way: <strong>{{ order.cashReconciliationStatus }}</strong></div>
                        }
                        @if (order.lastExceptionReason) {
                          <div class="exc-note">{{ order.lastExceptionReason }}</div>
                        }
                      </td>
                      <td>
                        <div class="btn-row">
                          @if (order.status === 'ESTIMATED' && isIpManager()) {
                            <button
                              type="button"
                              class="btn btn-primary btn-sm"
                              (click)="instruct(order.id, 'PAY')"
                              [disabled]="busyOrderId() === order.id"
                            >
                              Pay
                            </button>
                            <button
                              type="button"
                              class="btn btn-outline btn-sm"
                              (click)="instruct(order.id, 'LAPSE')"
                              [disabled]="busyOrderId() === order.id"
                            >
                              Let Lapse
                            </button>
                          } @else if (order.status === 'INSTRUCTED_PAY' && isFinanceApprover()) {
                            <button
                              type="button"
                              class="btn btn-gold btn-sm"
                              (click)="approve(order.id)"
                              [disabled]="busyOrderId() === order.id"
                            >
                              Approve Payment
                            </button>
                          } @else if (order.status === 'CONFIRMED_PAID' && order.confirmedReceiptDocumentId) {
                            <button
                              type="button"
                              class="btn btn-outline btn-sm"
                              (click)="downloadReceipt(order)"
                            >
                              Download Receipt PDF
                            </button>
                          } @else if (order.status === 'ESTIMATED') {
                            <small class="sub-text">Switch to IP_MANAGER</small>
                          } @else if (order.status === 'INSTRUCTED_PAY') {
                            <small class="sub-text">Awaiting FINANCE_APPROVER</small>
                          } @else {
                            <small class="sub-text">Attempts: {{ order.attemptCount }}</small>
                          }
                        </div>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </div>
      </section>

      <section class="card" aria-labelledby="instruments-heading">
        <div class="card-header">
          <div>
            <h2 id="instruments-heading" class="card-title">Payment Methods</h2>
            <p class="card-subtitle">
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

        <div class="card-body">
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
            <div class="alert alert-warn" style="margin-bottom: 18px;">
              <span>
                You are currently viewing as <strong>{{ session.role() }}</strong>. Switch to
                <strong>COMPANY_ADMIN</strong> or <strong>FINANCE_APPROVER</strong> in the header above to add, verify, or use payment methods.
              </span>
            </div>
          }

          <div class="rail-grid">
            <div class="rail-col">
              <h3 class="sub-heading">Saved Payment Methods</h3>
              @if (instruments().length === 0) {
                <div class="empty-state">
                  <p>No payment methods added yet.</p>
                  <small>Use the pre-filled form on the right to add a demo Bank Account or Credit Card in one click.</small>
                </div>
              } @else {
                <div class="instrument-list">
                  @for (inst of instruments(); track inst.id) {
                    <article class="instrument-card">
                      <div class="instrument-top">
                        <div class="btn-row">
                          <span class="badge" [class.badge-navy]="inst.instrumentType === 'BANK_ACH'" [class.badge-teal]="inst.instrumentType === 'CARD'">
                            {{ inst.instrumentType === 'BANK_ACH' ? 'Bank ACH' : 'Credit Card' }}
                          </span>
                          <strong>{{ inst.brandOrBank }} &bull;&bull;&bull;&bull; {{ inst.last4 }}</strong>
                          @if (inst.routingLast4) {
                            <small class="sub-text">&middot; Routing &bull;&bull;&bull;&bull;&bull;{{ inst.routingLast4 }}</small>
                          }
                          @if (inst.instrumentType === 'CARD' && inst.expMonth && inst.expYear) {
                            <small class="sub-text">&middot; Exp {{ inst.expMonth }}/{{ inst.expYear }}</small>
                          }
                        </div>
                        <span class="status-badge" [attr.data-status]="inst.verificationStatus">
                          {{ inst.verificationStatus }}
                        </span>
                      </div>
                      <div class="sub-text">
                        @if (inst.verificationStatus === 'VERIFIED') {
                          Ready to use on invoices below.
                        } @else if (inst.verificationStatus === 'MICRO_DEPOSITS_SENT') {
                          Needs verification before you can pay with this account.
                        } @else if (inst.statusReason) {
                          {{ inst.statusReason }}
                        }
                      </div>
                      <div class="sub-text">Demo token: <code>{{ inst.externalToken }}</code></div>
                      @if (inst.verificationStatus === 'MICRO_DEPOSITS_SENT' && canManageInstruments()) {
                        <div class="micro-bar">
                          <span class="sub-text">Confirm the two test deposits (32&cent; &amp; 45&cent;, attempts {{ inst.failedVerifyAttempts }}/3):</span>
                          <button
                            type="button"
                            class="btn btn-gold btn-sm"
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

              <h3 class="sub-heading" style="margin-top: 20px;">Payment Activity</h3>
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
                            <strong>{{ pi.rail === 'ACH_API' ? 'ACH Bank' : 'Credit Card' }}</strong>
                            @if (pi.secCode) {
                              <div class="sub-text">Corporate {{ pi.secCode }}</div>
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
                            <div class="sub-text"><code>{{ pi.externalTransactionId ?? 'pending' }}</code></div>
                            <div class="sub-text">Attempts: {{ pi.attemptCount }}</div>
                          </td>
                          <td>
                            @if (pi.status === 'AUTHORIZED' && isFinanceApprover()) {
                              <button
                                type="button"
                                class="btn btn-primary btn-sm"
                                (click)="captureInstruction(pi.id)"
                                [disabled]="busyInstructionId() === pi.id"
                              >
                                Capture Charge
                              </button>
                            } @else if (pi.status === 'AUTHORIZED') {
                              <small class="sub-text">Switch to FINANCE_APPROVER to capture</small>
                            } @else {
                              <small class="sub-text">{{ pi.lastDetail ?? '&mdash;' }}</small>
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
                <small class="sub-text">Pre-filled with sample values for quick testing</small>
              </div>

              <div class="subnav-tabs type-toggle" role="group" aria-label="Payment method type">
                <button
                  type="button"
                  class="subnav-tab"
                  [class.active]="instrumentTypeValue() === 'BANK_ACH'"
                  (click)="selectInstrumentType('BANK_ACH')"
                >
                  Bank Account (ACH)
                </button>
                <button
                  type="button"
                  class="subnav-tab"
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
                <label class="field" style="margin-top: 8px;">
                  <span>Token ID <small class="sub-text">(never enter a real card or bank number)</small></span>
                  <input
                    type="text"
                    [formField]="instrumentForm.externalToken"
                    [placeholder]="instrumentTypeValue() === 'BANK_ACH' ? 'ba_tok_acme_treasury_01' : 'pm_cc_acme_corp_01'"
                  />
                </label>
                <small class="sub-text">
                  {{ instrumentTypeValue() === 'BANK_ACH'
                    ? 'Corporate ACH tokens start with ba_tok_ (PCI-DSS SAQ-A safe mock).'
                    : 'Card tokens start with pm_cc_ (PCI-DSS SAQ-A safe mock).' }}
                </small>
              </details>

              <button
                type="submit"
                class="btn btn-gold btn-block"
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

              <small class="sub-text center-hint">
                Simulated environment &mdash; no real money is charged.
              </small>
            </form>
          </div>
        </div>
      </section>

      <section class="card" aria-labelledby="invoices-heading">
        <div class="card-header">
          <div>
            <h2 id="invoices-heading" class="card-title">Separated Client Invoices (BR-08)</h2>
            <p class="card-subtitle">Honest accounting: flat software subscriptions separated from pass-through government &amp; agent fees.</p>
          </div>
          <div class="subnav-tabs" role="tablist" aria-label="Invoice type filter">
            <button
              type="button"
              class="subnav-tab"
              [class.active]="invoiceFilter() === 'ALL'"
              (click)="setInvoiceFilter('ALL')"
            >
              All
            </button>
            <button
              type="button"
              class="subnav-tab"
              [class.active]="invoiceFilter() === 'SOFTWARE'"
              (click)="setInvoiceFilter('SOFTWARE')"
            >
              Software
            </button>
            <button
              type="button"
              class="subnav-tab"
              [class.active]="invoiceFilter() === 'RENEWAL'"
              (click)="setInvoiceFilter('RENEWAL')"
            >
              Renewal
            </button>
          </div>
        </div>

        <div class="card-body">
          @if (!canViewInvoices()) {
            <div class="alert alert-warn">
              <span>Switch to <strong>FINANCE_APPROVER</strong> or <strong>COMPANY_ADMIN</strong> to view separated Software &amp; Renewal invoices.</span>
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
                    <div class="btn-row">
                      <span class="badge" [class.badge-teal]="inv.invoiceType === 'SOFTWARE'" [class.badge-navy]="inv.invoiceType === 'RENEWAL'">
                        {{ inv.invoiceType }}
                      </span>
                      <strong class="mono">{{ inv.invoiceNumber }}</strong>
                      <span class="status-badge" [attr.data-status]="inv.status">
                        {{ inv.status }}
                      </span>
                    </div>
                    <div class="btn-row">
                      @if (inv.status === 'ISSUED' && canManageInstruments() && verifiedCardInstrument()) {
                        <button
                          type="button"
                          class="btn btn-primary btn-sm"
                          (click)="fundInvoice(inv, 'CREDIT_CARD_API')"
                          [disabled]="busyInstructionId() === inv.invoiceId"
                        >
                          Pay with Card
                        </button>
                      }
                      @if (inv.status === 'ISSUED' && canManageInstruments() && verifiedAchInstrument()) {
                        <button
                          type="button"
                          class="btn btn-gold btn-sm"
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
                          <code class="cat-tag">{{ li.category }}</code> {{ li.description }}
                        </span>
                        <strong>{{ li.lineTotalMinorUnits | money : li.currency }}</strong>
                      </li>
                    }
                  </ul>
                </article>
              }
            </div>
          }
        </div>
      </section>
    </div>
  `,
  styles: `
    .steps-bar {
      list-style: none;
      margin: 0 0 18px;
      padding: 0;
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 12px;
    }

    @media (max-width: 760px) {
      .steps-bar {
        grid-template-columns: 1fr;
      }
    }

    .step {
      display: flex;
      align-items: flex-start;
      gap: 10px;
      padding: 12px 14px;
      border-radius: var(--radius-md);
      border: 1px solid var(--bg-border);
      background: var(--bg-surface-warm);
    }

    .step.done {
      border-color: #86efac;
      background: var(--success-soft);
    }

    .step-num {
      flex-shrink: 0;
      width: 24px;
      height: 24px;
      border-radius: 50%;
      background: var(--bg-navy);
      color: var(--bg-gold);
      font-size: 12px;
      font-weight: 900;
      display: grid;
      place-items: center;
    }

    .step.done .step-num {
      background: var(--success);
      color: #ffffff;
    }

    .step strong {
      display: block;
      font-size: 13px;
      font-weight: 800;
      color: var(--bg-navy);
    }

    .step small {
      display: block;
      font-size: 12px;
      color: var(--bg-text-muted);
    }

    .rail-grid {
      display: grid;
      grid-template-columns: 1.45fr 1fr;
      gap: 20px;
      align-items: start;
    }

    @media (max-width: 960px) {
      .rail-grid {
        grid-template-columns: 1fr;
      }
    }

    .sub-heading {
      margin: 0 0 10px;
      font-size: 12.5px;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--bg-teal);
    }

    .instrument-list,
    .invoice-list {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .instrument-card,
    .invoice-card {
      border: 1px solid var(--bg-border);
      border-left: 4px solid var(--bg-gold);
      border-radius: var(--radius-md);
      padding: 14px 16px;
      background: var(--bg-surface-warm);
      display: flex;
      flex-direction: column;
      gap: 6px;
    }

    .instrument-top,
    .micro-bar,
    .invoice-head {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 10px;
      flex-wrap: wrap;
    }

    .instrument-form {
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-lg);
      padding: 18px;
      background: var(--bg-surface-warm);
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .form-head {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .type-toggle {
      display: grid;
      grid-template-columns: 1fr 1fr;
      width: 100%;
    }

    .row-2 {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 10px;
    }

    .checkbox-field {
      display: flex;
      align-items: center;
      gap: 8px;
      font-size: 12.5px;
      font-weight: 700;
      color: var(--bg-navy);
      cursor: pointer;
    }

    .advanced-box {
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-sm);
      padding: 8px 12px;
      background: #ffffff;
      font-size: 12.5px;
    }

    .advanced-box summary {
      cursor: pointer;
      color: var(--bg-navy);
      font-weight: 800;
    }

    .center-hint {
      text-align: center;
    }

    .empty-state.compact {
      padding: 16px;
    }

    .inv-total {
      font-size: 17px;
      font-weight: 900;
      color: var(--bg-navy);
    }

    .line-items {
      list-style: none;
      margin: 6px 0 0;
      padding: 0;
      display: flex;
      flex-direction: column;
      gap: 6px;
      font-size: 13px;
    }

    .line-items li {
      display: flex;
      justify-content: space-between;
      gap: 10px;
      padding-top: 6px;
      border-top: 1px solid var(--bg-border);
    }

    .cat-tag {
      font-size: 11px;
      font-weight: 700;
      background: #ffffff;
      border: 1px solid var(--bg-border);
      padding: 2px 6px;
      border-radius: 5px;
      margin-right: 6px;
      color: var(--bg-navy);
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
  readonly awaitingApprovalCount = computed(
    () => this.renewals().filter((r) => r.status === 'INSTRUCTED_PAY').length,
  );
  readonly confirmedPaidCount = computed(
    () => this.renewals().filter((r) => r.status === 'CONFIRMED_PAID').length,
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
