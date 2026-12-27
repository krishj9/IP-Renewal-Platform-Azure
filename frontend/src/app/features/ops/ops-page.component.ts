import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { FormField, form, required, submit } from '@angular/forms/signals';
import { firstValueFrom } from 'rxjs';
import {
  CashReconciliationSummaryDto,
  DisbursementBatchDto,
  ExceptionResolutionAction,
  ExceptionTicketDto,
  MockPtoMode,
  MockPtoModeDto,
  MockRailMode,
  MockRailModeDto,
  PaymentInstructionDto,
  PaymentRail,
  PositivePayExceptionDto,
  PtoChannel,
  SuspenseLedgerEntryDto,
} from '../../core/models/payments.models';
import { MoneyPipe } from '../../core/pipes/money.pipe';
import { ProblemDetailsError } from '../../core/models/tenancy.models';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { PaymentsApiService } from '../../core/services/payments-api.service';
import { SessionContextService } from '../../core/services/session-context.service';

interface ResolutionFormModel {
  ticketId: string;
  action: ExceptionResolutionAction;
  externalReceiptReference: string;
  notes: string;
}

interface WebhookSimFormModel {
  externalTransactionId: string;
  eventType: string;
  returnOrDisputeCode: string;
}

@Component({
  selector: 'app-ops-page',
  standalone: true,
  imports: [FormField, MoneyPipe],
  template: `
    <section class="hero">
      <div class="hero-inner">
        <div>
          <p class="hero-eyebrow">BR-05 &middot; BR-07 &middot; Platform Operations &amp; Treasury</p>
          <h1 class="hero-title">Ops Exception Queue &amp; Treasury Controls</h1>
          <p class="hero-subtitle">
            Triage SLA-prioritized exceptions, control Mock PTO &amp; Payment Rail chaos modes, cut PGP-encrypted NACHA &amp; Virtual Card batches, enforce Positive Pay cutoffs, and reconcile BAI2 bank statements.
          </p>
        </div>

        <div class="hero-actions">
          <button
            type="button"
            class="btn btn-gold"
            (click)="flushBulkBatch()"
            [disabled]="flushingBulk() || !hasTenant() || !isPlatformOps()"
          >
            {{ flushingBulk() ? 'Dispatching CSV...' : 'Flush Bulk CSV Batch' }}
          </button>
          <button type="button" class="btn btn-hero-ghost" (click)="refreshAll()" [disabled]="loading()">
            {{ loading() ? 'Refreshing...' : 'Refresh Queue' }}
          </button>
        </div>
      </div>
    </section>

    <div class="page-container">
      <div class="kpi-grid">
        <div class="kpi-card crimson">
          <span class="kpi-label">Open Exceptions</span>
          <strong class="kpi-value">{{ openTickets().length }}</strong>
          <span class="kpi-note">SLA-ranked triage queue</span>
        </div>
        <div class="kpi-card navy">
          <span class="kpi-label">SFTP Batches</span>
          <strong class="kpi-value">{{ disbursementBatches().length }}</strong>
          <span class="kpi-note">PGP NACHA &amp; Virtual Card</span>
        </div>
        <div class="kpi-card gold">
          <span class="kpi-label">Positive Pay Alerts</span>
          <strong class="kpi-value">{{ pendingPositivePayCount() }}</strong>
          <span class="kpi-note">Fail-closed auto-RETURN at T-15m</span>
        </div>
        <div class="kpi-card green">
          <span class="kpi-label">Open Suspense</span>
          <strong class="kpi-value">
            @if (cashSummary(); as sum) {
              {{ sum.openSuspenseTotalMinorUnits | money : sum.currency }}
            } @else {
              $0.00
            }
          </strong>
          <span class="kpi-note">BAI2 3-way cash reconciliation</span>
        </div>
      </div>

      @if (!isPlatformOps()) {
        <div class="alert alert-warn">
          <span>Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>PLATFORM_OPS</strong> in the header above to toggle failure modes, cut SFTP batches, or resolve exception tickets.</span>
        </div>
      }

      @if (errorMessage()) {
        <div class="alert alert-error" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="alert alert-success" role="status">{{ successMessage() }}</div>
      }

      <div class="split-grid">
        <section class="card" aria-labelledby="queue-heading">
          <div class="card-header">
            <div>
              <h2 id="queue-heading" class="card-title">Exception Queue</h2>
              <p class="card-subtitle">Prioritized by statutory deadline proximity (CRITICAL &rarr; LOW).</p>
            </div>
            <span class="badge" [class.badge-danger]="openTickets().length > 0" [class.badge-ok]="openTickets().length === 0">
              {{ openTickets().length }} open
            </span>
          </div>

          <div class="card-body">
            @if (tickets().length === 0) {
              <div class="empty-state">
                <p>No exception tickets for this tenant.</p>
                <small>Toggle a failure mode below (TIMEOUT, PARTIAL_FAIL, or FEE_VARIANCE) and approve a renewal to exercise Ops triage.</small>
              </div>
            } @else {
              <div class="ticket-list">
                @for (ticket of tickets(); track ticket.id) {
                  <article class="ticket-card" [class.selected]="selectedTicketId() === ticket.id">
                    <div class="ticket-top">
                      <div class="btn-row">
                        <span class="badge prio" [attr.data-prio]="ticket.priority">{{ ticket.priority }}</span>
                        <span class="badge badge-navy">{{ ticket.category }}</span>
                        <code>{{ ticket.channel }}</code>
                      </div>
                      <span class="status-badge" [attr.data-status]="ticket.status">
                        {{ ticket.status }}
                      </span>
                    </div>
                    <h3>{{ ticket.summary }}</h3>
                    <p class="detail">{{ ticket.detail }}</p>
                    <div class="ticket-foot">
                      <span class="sub-text">Due: <strong>{{ ticket.dueDate }}</strong></span>
                      @if (ticket.status === 'OPEN' && isPlatformOps()) {
                        <button
                          type="button"
                          class="btn btn-primary btn-sm"
                          (click)="selectTicket(ticket)"
                        >
                          Resolve Ticket
                        </button>
                      } @else if (ticket.resolutionAction) {
                        <small class="resolved-note">
                          {{ ticket.resolutionAction }} by {{ ticket.resolvedByActorId }}
                        </small>
                      }
                    </div>
                  </article>
                }
              </div>
            }
          </div>
        </section>

        <section class="card" aria-labelledby="resolve-heading">
          <div class="card-header">
            <div>
              <h2 id="resolve-heading" class="card-title">Resolve Exception</h2>
              <p class="card-subtitle">Controlled retry mints a fresh IdempotencyKey; manual receipts attach a PDF.</p>
            </div>
            <span class="pill" [class.ok]="isPlatformOps()">PLATFORM_OPS</span>
          </div>

          <div class="card-body">
            <form (submit)="onSubmitResolution($event)" novalidate class="form-stack">
              <label class="field">
                <span>Selected Ticket ID</span>
                <input
                  type="text"
                  [formField]="resolutionForm.ticketId"
                  placeholder="Select an OPEN ticket from the queue"
                />
              </label>

              <label class="field">
                <span>Resolution Action</span>
                <select [formField]="resolutionForm.action">
                  <option value="CONTROLLED_RETRY">CONTROLLED_RETRY (new IdempotencyKey)</option>
                  <option value="APPROVE_FEE_VARIANCE">APPROVE_FEE_VARIANCE</option>
                  <option value="MANUAL_RECEIPT">MANUAL_RECEIPT (attach Receipt PDF)</option>
                </select>
              </label>

              <label class="field">
                <span>External Receipt Reference (Optional)</span>
                <input
                  type="text"
                  [formField]="resolutionForm.externalReceiptReference"
                  placeholder="AGENT-RCPT-2026-001"
                />
              </label>

              <label class="field">
                <span>Manual Receipt PDF (Required for MANUAL_RECEIPT)</span>
                <input
                  #receiptFileInput
                  type="file"
                  accept="application/pdf,.pdf"
                  (change)="onReceiptFileSelected($event)"
                />
                @if (receiptFile()) {
                  <small class="field-hint">Attached: {{ receiptFile()!.name }}</small>
                }
              </label>

              <label class="field">
                <span>Audit Notes</span>
                <input
                  type="text"
                  [formField]="resolutionForm.notes"
                  placeholder="Verified official receipt with local agent"
                />
              </label>

              <button
                type="submit"
                class="btn btn-gold btn-block"
                [disabled]="resolving() || !isPlatformOps() || !hasTenant()"
              >
                {{ resolving() ? 'Resolving...' : 'Submit Resolution' }}
              </button>
            </form>
          </div>
        </section>
      </div>

      <section class="card" aria-labelledby="mocks-heading">
        <div class="card-header">
          <div>
            <h2 id="mocks-heading" class="card-title">Mock PTO Failure-Mode Switcher</h2>
            <p class="card-subtitle">Inject deterministic failures across REST, SFTP Bulk CSV, and Foreign Agent channels.</p>
          </div>
          <button
            type="button"
            class="btn btn-primary btn-sm"
            (click)="flushBulkBatch()"
            [disabled]="flushingBulk() || !hasTenant() || !isPlatformOps()"
          >
            {{ flushingBulk() ? 'Dispatching CSV Batch...' : 'Flush Bulk CSV Batch (SFTP)' }}
          </button>
        </div>

        <div class="card-body">
          <div class="mock-grid">
            @for (item of mockModes(); track item.channel) {
              <label class="mock-tile field">
                <span>{{ item.channel }}</span>
                <select
                  [value]="item.mode"
                  (change)="onModeChange(item.channel, $event)"
                  [disabled]="!isPlatformOps()"
                  [attr.aria-label]="'Mode for ' + item.channel"
                >
                  @for (mode of allowedModesFor(item.channel); track mode) {
                    <option [value]="mode">{{ mode }}</option>
                  }
                </select>
              </label>
            }
          </div>
        </div>
      </section>

      <section class="card" aria-labelledby="rails-heading">
        <div class="card-header">
          <div>
            <h2 id="rails-heading" class="card-title">Payment Rail Chaos &amp; HMAC Webhook Simulator</h2>
            <p class="card-subtitle">Test Card declines, timeouts, chargebacks, and ACH return/NOC codes (R01, R02, R29, C01).</p>
          </div>
          <span class="pill" [class.ok]="isPlatformOps()">Requires: PLATFORM_OPS</span>
        </div>

        <div class="card-body">
          <div class="mock-grid">
            @for (item of railModes(); track item.rail) {
              <label class="mock-tile field">
                <span>{{ item.rail }}</span>
                <select
                  [value]="item.mode"
                  (change)="onRailModeChange(item.rail, $event)"
                  [disabled]="!isPlatformOps()"
                  [attr.aria-label]="'Mode for ' + item.rail"
                >
                  @for (mode of allowedModesForRail(item.rail); track mode) {
                    <option [value]="mode">{{ mode }}</option>
                  }
                </select>
              </label>
            }

            <form (submit)="onSimulateWebhook($event)" novalidate class="mock-tile field">
              <span>Simulate Signed HMAC Webhook</span>
              <select [formField]="webhookForm.externalTransactionId">
                <option value="">Select Payment Instruction</option>
                @for (pi of railInstructions(); track pi.id) {
                  @if (pi.externalTransactionId) {
                    <option [value]="pi.externalTransactionId">
                      {{ pi.rail }} &middot; {{ pi.externalTransactionId }} ({{ pi.status }})
                    </option>
                  }
                }
              </select>
              <select [formField]="webhookForm.eventType">
                <option value="payment_intent.captured">payment_intent.captured</option>
                <option value="charge.dispute.created">charge.dispute.created (Chargeback)</option>
                <option value="ach.transfer.settled">ach.transfer.settled</option>
                <option value="ach.transfer.returned">ach.transfer.returned (R-Code)</option>
                <option value="ach.transfer.noc">ach.transfer.noc (NOC C01)</option>
              </select>
              <input
                type="text"
                [formField]="webhookForm.returnOrDisputeCode"
                placeholder="Return/Dispute code (e.g. R29, R01, C01)"
              />
              <button
                type="submit"
                class="btn btn-navy btn-sm"
                [disabled]="simulatingWebhook() || !isPlatformOps()"
              >
                {{ simulatingWebhook() ? 'Sending...' : 'Send HMAC Webhook' }}
              </button>
            </form>
          </div>
        </div>
      </section>

      <section class="card" aria-labelledby="batches-heading">
        <div class="card-header">
          <div>
            <h2 id="batches-heading" class="card-title">Treasury SFTP Batches &mdash; NACHA &amp; Virtual Card PGP</h2>
            <p class="card-subtitle">Generate fixed-width 94-byte NACHA (CCD/CTX) and Virtual Card batches with OpenPGP + SHA-256.</p>
          </div>
          <div class="btn-row">
            <button
              type="button"
              class="btn btn-primary btn-sm"
              (click)="dispatchNacha('CCD')"
              [disabled]="dispatchingBatch() || !hasTenant() || !isPlatformOps()"
            >
              Cut NACHA CCD (PGP)
            </button>
            <button
              type="button"
              class="btn btn-navy btn-sm"
              (click)="dispatchNacha('CTX')"
              [disabled]="dispatchingBatch() || !hasTenant() || !isPlatformOps()"
            >
              Cut NACHA CTX (PGP)
            </button>
            <button
              type="button"
              class="btn btn-outline btn-sm"
              (click)="dispatchVirtualCard()"
              [disabled]="dispatchingBatch() || !hasTenant() || !isPlatformOps()"
            >
              Cut Virtual Card Batch
            </button>
          </div>
        </div>

        <div class="card-body">
          @if (disbursementBatches().length === 0) {
            <div class="empty-state">
              <small>No PGP-encrypted NACHA or Virtual Card SFTP batches dispatched yet.</small>
            </div>
          } @else {
            <div class="ticket-list">
              @for (batch of disbursementBatches(); track batch.id) {
                <article class="ticket-card">
                  <div class="ticket-top">
                    <div class="btn-row">
                      <span class="badge badge-navy">{{ batch.rail }}</span>
                      @if (batch.secCode) {
                        <code>{{ batch.secCode }}</code>
                      }
                      <strong>{{ batch.batchNumber }}</strong>
                      <strong>{{ batch.totalCreditMinorUnits | money : batch.currency }}</strong>
                    </div>
                    <span class="status-badge" [attr.data-status]="batch.status">
                      {{ batch.status }}
                    </span>
                  </div>
                  <p class="detail">
                    File: <code>{{ batch.encryptedFileName }}</code>
                    @if (batch.entryHash) {
                      &middot; Entry Hash: <code>{{ batch.entryHash }}</code>
                    }
                    &middot; SHA-256: <code>{{ batch.ciphertextSha256.slice(0, 16) }}...</code>
                    @if (batch.recipientPgpFingerprint) {
                      &middot; PGP: <code>{{ batch.recipientPgpFingerprint.slice(0, 12) }}...</code>
                    }
                  </p>
                  <div class="ticket-foot">
                    <span class="sub-text">Items: <strong>{{ batch.recordCount }}</strong> (Modifier <code>{{ batch.fileIdModifier }}</code>)</span>
                    @if (isPlatformOps()) {
                      <div class="btn-row">
                        <button
                          type="button"
                          class="btn btn-primary btn-sm"
                          (click)="simulateBankAck(batch.batchNumber, 'ACK')"
                        >
                          Simulate Bank ACK
                        </button>
                        @if (batch.items.length > 0 && batch.rail === 'NACHA_ACH') {
                          <button
                            type="button"
                            class="btn btn-outline btn-sm"
                            (click)="simulateNachaReturn(batch.items[0].traceNumber, 'R02')"
                          >
                            Simulate R02 Return
                          </button>
                        }
                      </div>
                    }
                  </div>
                </article>
              }
            </div>
          }
        </div>
      </section>

      <section class="card" aria-labelledby="ppay-heading">
        <div class="card-header">
          <div>
            <h2 id="ppay-heading" class="card-title">Positive Pay Cutoff Queue</h2>
            <p class="card-subtitle">Dual-control Check &amp; ACH debit fraud protection with fail-closed T-15m auto-RETURN.</p>
          </div>
          <div class="btn-row">
            <span class="pill" [class.ok]="isFinanceApprover()">PAY Override: FINANCE_APPROVER</span>
            <button
              type="button"
              class="btn btn-outline btn-sm"
              (click)="simulatePositivePay()"
              [disabled]="!hasTenant() || !isPlatformOps()"
            >
              Simulate Rogue ACH Exception
            </button>
          </div>
        </div>

        <div class="card-body">
          @if (positivePayExceptions().length === 0) {
            <div class="empty-state">
              <small>No Positive Pay exceptions pending bank cutoff (fail-closed auto-RETURN at T-15m).</small>
            </div>
          } @else {
            <div class="ticket-list">
              @for (pp of positivePayExceptions(); track pp.id) {
                <article class="ticket-card">
                  <div class="ticket-top">
                    <div class="btn-row">
                      <span class="badge badge-danger">{{ pp.mismatchReason }}</span>
                      <code>{{ pp.instrumentKind }}</code>
                      <strong>{{ pp.bankItemReference }}</strong>
                    </div>
                    <span class="status-badge" [attr.data-status]="pp.status">
                      {{ pp.status }}
                    </span>
                  </div>
                  <p class="detail">
                    Presented: <strong>{{ pp.presentedPayeeName }}</strong> ({{ pp.presentedAmountMinorUnits | money : pp.currency }})
                    &middot; Serial/Co ID: <code>{{ pp.presentedSerialOrCompanyId }}</code>
                    @if (pp.issuedPayeeName) {
                      &middot; Issued: <strong>{{ pp.issuedPayeeName }}</strong>
                      @if (pp.issuedAmountMinorUnits !== null) {
                        ({{ pp.issuedAmountMinorUnits | money : pp.currency }})
                      }
                    }
                  </p>
                  <div class="ticket-foot">
                    <span class="sub-text">Bank Cutoff UTC: <strong>{{ pp.cutoffAtUtc }}</strong></span>
                    @if (pp.status === 'PENDING_DECISION') {
                      <div class="btn-row">
                        <button
                          type="button"
                          class="btn btn-outline btn-sm"
                          (click)="decidePositivePay(pp.id, 'RETURN')"
                          [disabled]="!isPlatformOps() && !isFinanceApprover()"
                        >
                          Return Item (Safe)
                        </button>
                        <button
                          type="button"
                          class="btn btn-gold btn-sm"
                          (click)="decidePositivePay(pp.id, 'PAY')"
                          [disabled]="!isFinanceApprover()"
                        >
                          Approve Pay Override
                        </button>
                      </div>
                    } @else {
                      <small class="resolved-note">{{ pp.decision }} by {{ pp.decidedByActorId }}</small>
                    }
                  </div>
                </article>
              }
            </div>
          }
        </div>
      </section>

      <section class="card" aria-labelledby="bai2-heading">
        <div class="card-header">
          <div>
            <h2 id="bai2-heading" class="card-title">BAI2 3-Way Cash Reconciliation &amp; Suspense Ledger</h2>
            <p class="card-subtitle">Ingest ANSI X9.43 statements, verify control totals, book tolerance variances, and allocate suspense items.</p>
          </div>
          <button
            type="button"
            class="btn btn-gold btn-sm"
            (click)="ingestSampleBai2()"
            [disabled]="!hasTenant() || !isPlatformOps()"
          >
            Drop &amp; Ingest Sample BAI2 (PGP)
          </button>
        </div>

        <div class="card-body">
          @if (cashSummary(); as sum) {
            <div class="summary-strip">
              <div class="detail-stat">
                <div class="detail-stat-label">Statements Ingested</div>
                <div class="detail-stat-value">{{ sum.statementsIngested }}</div>
              </div>
              <div class="detail-stat">
                <div class="detail-stat-label">3-Way Matched (Exact / Tolerance)</div>
                <div class="detail-stat-value">{{ sum.exactMatches }} / {{ sum.toleranceVarianceMatches }}</div>
              </div>
              <div class="detail-stat">
                <div class="detail-stat-label">Open Suspense Balance</div>
                <div class="detail-stat-value">{{ sum.openSuspenseTotalMinorUnits | money : sum.currency }} ({{ sum.openSuspenseCount }})</div>
              </div>
            </div>
          }

          @if (suspenseEntries().length === 0) {
            <div class="empty-state">
              <small>No Suspense Ledger entries. Unmatched BAI2 bank lines or out-of-tolerance variances route here.</small>
            </div>
          } @else {
            <div class="ticket-list">
              @for (susp of suspenseEntries(); track susp.id) {
                <article class="ticket-card">
                  <div class="ticket-top">
                    <div class="btn-row">
                      <span class="badge badge-navy">{{ susp.suspenseType }}</span>
                      <strong>{{ susp.amountMinorUnits | money : susp.currency }}</strong>
                    </div>
                    <span class="status-badge" [attr.data-status]="susp.status">{{ susp.status }}</span>
                  </div>
                  <p class="detail">{{ susp.reason }}</p>
                  <div class="ticket-foot">
                    @if (susp.status === 'OPEN' && (isPlatformOps() || isFinanceApprover())) {
                      <div class="btn-row">
                        <button type="button" class="btn btn-primary btn-sm" (click)="resolveSuspense(susp.id, 'ALLOCATED')">
                          Allocate to GL
                        </button>
                        <button type="button" class="btn btn-outline btn-sm" (click)="resolveSuspense(susp.id, 'WRITTEN_OFF')">
                          Write Off
                        </button>
                      </div>
                    } @else if (susp.resolvedByActorId) {
                      <small class="resolved-note">{{ susp.status }} by {{ susp.resolvedByActorId }} ({{ susp.resolutionNotes }})</small>
                    }
                  </div>
                </article>
              }
            </div>
          }
        </div>
      </section>
    </div>
  `,
  styles: `
    .split-grid {
      display: grid;
      grid-template-columns: 1.35fr 1fr;
      gap: 22px;
      align-items: start;
    }

    @media (max-width: 960px) {
      .split-grid {
        grid-template-columns: 1fr;
      }
    }

    .mock-grid {
      display: grid;
      grid-template-columns: repeat(3, minmax(200px, 1fr));
      gap: 14px;
    }

    @media (max-width: 820px) {
      .mock-grid {
        grid-template-columns: 1fr;
      }
    }

    .mock-tile {
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-md);
      padding: 14px;
      background: var(--bg-surface-warm);
    }

    .summary-strip {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
      gap: 12px;
      margin-bottom: 16px;
    }

    .detail-stat {
      background: var(--bg-surface-warm);
      border: 1px solid var(--bg-border);
      border-radius: var(--radius-md);
      padding: 12px 14px;
    }

    .detail-stat-label {
      font-size: 11px;
      font-weight: 800;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--bg-teal);
      margin-bottom: 4px;
    }

    .detail-stat-value {
      font-size: 16px;
      font-weight: 900;
      color: var(--bg-navy);
    }

    .ticket-list {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }

    .ticket-card {
      border: 1px solid var(--bg-border);
      border-left: 4px solid var(--bg-teal);
      border-radius: var(--radius-md);
      padding: 14px 16px;
      background: var(--bg-surface-warm);
      transition: border-color 0.15s ease, box-shadow 0.15s ease;
    }

    .ticket-card.selected {
      border-left-color: var(--bg-gold);
      background: var(--bg-teal-soft);
      box-shadow: 0 0 0 2px rgba(60, 136, 158, 0.2);
    }

    .ticket-top,
    .ticket-foot {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
    }

    .prio[data-prio='CRITICAL'] {
      background: #fee2e2;
      color: var(--danger);
    }

    .prio[data-prio='HIGH'] {
      background: #ffedd5;
      color: #9a3412;
    }

    .prio[data-prio='MEDIUM'] {
      background: var(--bg-gold-soft);
      color: var(--warn);
    }

    .prio[data-prio='LOW'] {
      background: #eceae4;
      color: #4b5563;
    }

    .ticket-card h3 {
      margin: 8px 0 4px;
      font-size: 14.5px;
      font-weight: 800;
      color: var(--bg-navy);
    }

    .detail {
      margin: 0 0 10px;
      font-size: 13px;
      color: var(--bg-text-body);
    }

    .form-stack {
      display: flex;
      flex-direction: column;
      gap: 14px;
    }

    .resolved-note {
      color: var(--success);
      font-size: 12px;
      font-weight: 700;
    }
  `,
})
export class OpsPageComponent {
  readonly session = inject(SessionContextService);
  private readonly paymentsApi = inject(PaymentsApiService);
  private readonly docketingApi = inject(DocketingApiService);

  readonly mockModes = signal<MockPtoModeDto[]>([]);
  readonly railModes = signal<MockRailModeDto[]>([]);
  readonly railInstructions = signal<PaymentInstructionDto[]>([]);
  readonly disbursementBatches = signal<DisbursementBatchDto[]>([]);
  readonly positivePayExceptions = signal<PositivePayExceptionDto[]>([]);
  readonly cashSummary = signal<CashReconciliationSummaryDto | null>(null);
  readonly suspenseEntries = signal<SuspenseLedgerEntryDto[]>([]);
  readonly tickets = signal<ExceptionTicketDto[]>([]);
  readonly loading = signal(false);
  readonly flushingBulk = signal(false);
  readonly dispatchingBatch = signal(false);
  readonly resolving = signal(false);
  readonly simulatingWebhook = signal(false);
  readonly receiptFile = signal<File | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);
  private receiptInputEl: HTMLInputElement | null = null;

  readonly hasTenant = computed(() => this.session.tenantId().length > 0);
  readonly isPlatformOps = computed(() => this.session.role() === 'PLATFORM_OPS');
  readonly isFinanceApprover = computed(() => this.session.role() === 'FINANCE_APPROVER');
  readonly openTickets = computed(() => this.tickets().filter((t) => t.status === 'OPEN'));
  readonly pendingPositivePayCount = computed(
    () => this.positivePayExceptions().filter((p) => p.status === 'PENDING_DECISION').length,
  );

  private readonly formModel = signal<ResolutionFormModel>({
    ticketId: '',
    action: 'CONTROLLED_RETRY',
    externalReceiptReference: '',
    notes: '',
  });

  readonly selectedTicketId = computed(() => this.formModel().ticketId);

  readonly resolutionForm = form(this.formModel, (path) => {
    required(path.ticketId);
    required(path.action);
  });

  private readonly webhookModel = signal<WebhookSimFormModel>({
    externalTransactionId: '',
    eventType: 'ach.transfer.returned',
    returnOrDisputeCode: 'R29',
  });

  readonly webhookForm = form(this.webhookModel, (path) => {
    required(path.externalTransactionId);
    required(path.eventType);
  });

  constructor() {
    void this.refreshAll();
  }

  allowedModesForRail(rail: PaymentRail): readonly MockRailMode[] {
    return rail === 'CREDIT_CARD_API'
      ? ['SUCCESS', 'SOFT_DECLINE', 'HARD_DECLINE', 'TIMEOUT', 'CHARGEBACK']
      : ['SUCCESS_T1', 'TIMEOUT', 'RETURN_R01', 'RETURN_R02', 'RETURN_R29', 'NOC_C01'];
  }

  allowedModesFor(channel: PtoChannel): readonly MockPtoMode[] {
    switch (channel) {
      case 'API_REST':
        return ['SUCCESS', 'TIMEOUT', 'HTTP_500'];
      case 'BULK_CSV':
        return ['SUCCESS', 'INSUFFICIENT_FUNDS', 'PARTIAL_FAIL'];
      case 'LOCAL_AGENT':
        return ['SUCCESS', 'FEE_VARIANCE'];
    }
  }

  selectTicket(ticket: ExceptionTicketDto): void {
    const suggestedAction: ExceptionResolutionAction =
      ticket.category === 'FEE_VARIANCE' ? 'APPROVE_FEE_VARIANCE' : 'CONTROLLED_RETRY';
    this.formModel.update((cur) => ({
      ...cur,
      ticketId: ticket.id,
      action: suggestedAction,
    }));
  }

  onReceiptFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.receiptInputEl = input;
    this.receiptFile.set(input.files?.[0] ?? null);
  }

  async refreshAll(): Promise<void> {
    this.loading.set(true);
    this.errorMessage.set(null);
    try {
      if (this.hasTenant()) {
        const [modes, list] = await Promise.all([
          firstValueFrom(this.paymentsApi.getMockModes()),
          firstValueFrom(this.paymentsApi.listExceptions()),
        ]);
        this.mockModes.set(modes);
        this.tickets.set(list);
        if (typeof this.paymentsApi.listPaymentInstructions === 'function') {
          this.railInstructions.set(await firstValueFrom(this.paymentsApi.listPaymentInstructions()));
        }
        if (typeof this.paymentsApi.listDisbursementBatches === 'function') {
          this.disbursementBatches.set(await firstValueFrom(this.paymentsApi.listDisbursementBatches()));
        }
        if (typeof this.paymentsApi.listPositivePayExceptions === 'function') {
          this.positivePayExceptions.set(await firstValueFrom(this.paymentsApi.listPositivePayExceptions()));
        }
        if (typeof this.paymentsApi.getCashReconciliationSummary === 'function') {
          this.cashSummary.set(await firstValueFrom(this.paymentsApi.getCashReconciliationSummary()));
        }
        if (typeof this.paymentsApi.listSuspenseEntries === 'function') {
          this.suspenseEntries.set(await firstValueFrom(this.paymentsApi.listSuspenseEntries()));
        }
      } else {
        const modes = await firstValueFrom(this.paymentsApi.getMockModes());
        this.mockModes.set(modes);
        this.tickets.set([]);
        this.railInstructions.set([]);
        this.disbursementBatches.set([]);
        this.positivePayExceptions.set([]);
        this.cashSummary.set(null);
        this.suspenseEntries.set([]);
      }

      if (typeof this.paymentsApi.getMockRailModes === 'function') {
        this.railModes.set(await firstValueFrom(this.paymentsApi.getMockRailModes()));
      }
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to load Ops dashboard.'));
    } finally {
      this.loading.set(false);
    }
  }

  async ingestSampleBai2(): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      await firstValueFrom(this.paymentsApi.ingestSampleBai2());
      this.successMessage.set('Ingested PGP-encrypted BAI2 statement and executed 3-way reconciliation.');
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to ingest BAI2 statement.'));
    }
  }

  async resolveSuspense(id: string, status: 'ALLOCATED' | 'WRITTEN_OFF'): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(
        this.paymentsApi.resolveSuspenseEntry(id, status, `Resolved as ${status} from BAI2 Suspense workbench.`),
      );
      this.successMessage.set(`Suspense entry marked ${res.status}.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to resolve Suspense Ledger entry.'));
    }
  }

  async simulatePositivePay(): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const items = await firstValueFrom(this.paymentsApi.simulatePositivePayException());
      this.successMessage.set(`Ingested ${items.length} Positive Pay exception(s) from bank SFTP.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to simulate Positive Pay exception.'));
    }
  }

  async decidePositivePay(id: string, decision: 'PAY' | 'RETURN'): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(
        this.paymentsApi.decidePositivePayException(id, decision, `Decided ${decision} from Ops Cutoff Queue.`),
      );
      this.successMessage.set(`Transmitted PGP Positive Pay decision: ${res.status}.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, `Failed to record Positive Pay ${decision}.`));
    }
  }

  async dispatchNacha(secCode: 'CCD' | 'CTX'): Promise<void> {
    this.dispatchingBatch.set(true);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(this.paymentsApi.dispatchNachaBatch(secCode));
      this.successMessage.set(
        res?.batchNumber
          ? `Uploaded PGP NACHA ${secCode} batch ${res.batchNumber} (${res.recordCount} items).`
          : `No APPROVED BULK_CSV orders waiting for NACHA ${secCode}.`,
      );
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to dispatch NACHA batch.'));
    } finally {
      this.dispatchingBatch.set(false);
    }
  }

  async dispatchVirtualCard(): Promise<void> {
    this.dispatchingBatch.set(true);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(this.paymentsApi.dispatchVirtualCardBatch());
      this.successMessage.set(
        res?.batchNumber
          ? `Uploaded PGP Virtual Card batch ${res.batchNumber} (${res.recordCount} items).`
          : 'No APPROVED LOCAL_AGENT orders waiting for Virtual Card batch.',
      );
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to dispatch Virtual Card batch.'));
    } finally {
      this.dispatchingBatch.set(false);
    }
  }

  async simulateBankAck(batchNumber: string, kind: 'ACK' | 'NAK'): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(
        this.paymentsApi.simulateBankSftpInbound(kind, batchNumber, null),
      );
      this.successMessage.set(res.summaryNotes.join(' ') || `Processed ${kind} for ${batchNumber}.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to simulate inbound bank ACK.'));
    }
  }

  async simulateNachaReturn(traceNumber: string, returnCode: string): Promise<void> {
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(
        this.paymentsApi.simulateBankSftpInbound('NACHA_RETURN', null, traceNumber, returnCode),
      );
      this.successMessage.set(res.summaryNotes.join(' ') || `Simulated ${returnCode} return.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to simulate NACHA return.'));
    }
  }

  async onRailModeChange(rail: PaymentRail, event: Event): Promise<void> {
    const select = event.target as HTMLSelectElement;
    const mode = select.value as MockRailMode;
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      await firstValueFrom(this.paymentsApi.setMockRailMode(rail, mode));
      this.successMessage.set(`Set ${rail} mock mode to ${mode}.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to update mock rail mode.'));
    }
  }

  async onSimulateWebhook(event: Event): Promise<void> {
    event.preventDefault();
    this.errorMessage.set(null);
    this.successMessage.set(null);
    await submit(this.webhookForm, async () => {
      const value = this.webhookModel();
      this.simulatingWebhook.set(true);
      try {
        const isAch = value.eventType.startsWith('ach.');
        const res = await firstValueFrom(
          this.paymentsApi.simulatePaymentWebhook({
            provider: isAch ? 'ach' : 'card',
            eventType: value.eventType,
            eventId: null,
            idempotencyKey: null,
            externalTransactionId: value.externalTransactionId.trim(),
            processorFeeMinorUnits: isAch ? null : 5105,
            networkReference: 'SIM-NET-001',
            returnOrDisputeCode: value.returnOrDisputeCode.trim() || null,
            disputeFeeMinorUnits: value.eventType === 'charge.dispute.created' ? 1500 : null,
            detail: `Simulated ${value.eventType} webhook from Ops console.`,
          }),
        );
        this.successMessage.set(
          `Processed HMAC webhook ${res.eventType} -> instruction status: ${res.resultingStatus ?? 'N/A'}.`,
        );
        await this.refreshAll();
      } catch (err) {
        this.errorMessage.set(this.extractError(err, 'Failed to simulate HMAC webhook.'));
      } finally {
        this.simulatingWebhook.set(false);
      }
    });
  }

  async onModeChange(channel: PtoChannel, event: Event): Promise<void> {
    const select = event.target as HTMLSelectElement;
    const mode = select.value as MockPtoMode;
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      await firstValueFrom(this.paymentsApi.setMockMode(channel, mode));
      this.successMessage.set(`Set ${channel} mock mode to ${mode}.`);
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to update mock PTO mode.'));
    }
  }

  async flushBulkBatch(): Promise<void> {
    this.flushingBulk.set(true);
    this.errorMessage.set(null);
    this.successMessage.set(null);
    try {
      const res = await firstValueFrom(this.paymentsApi.dispatchBulkBatch());
      this.successMessage.set(
        res.totalProcessed === 0
          ? 'No APPROVED BULK_CSV orders waiting for dispatch.'
          : `Batch ${res.batchId}: ${res.confirmedCount} confirmed, ${res.exceptionCount} exceptions.`,
      );
      await this.refreshAll();
    } catch (err) {
      this.errorMessage.set(this.extractError(err, 'Failed to dispatch bulk CSV batch.'));
    } finally {
      this.flushingBulk.set(false);
    }
  }

  async onSubmitResolution(event: Event): Promise<void> {
    event.preventDefault();
    this.errorMessage.set(null);
    this.successMessage.set(null);

    await submit(this.resolutionForm, async () => {
      const value = this.formModel();
      const ticket = this.tickets().find((t) => t.id === value.ticketId);
      this.resolving.set(true);
      try {
        let receiptDocId: string | null = null;
        const pdf = this.receiptFile();
        if (pdf && ticket) {
          const ownerId = ticket.ptoTransactionId ?? ticket.renewalOrderId;
          const uploaded = await firstValueFrom(
            this.docketingApi.uploadDocument('PTO_TRANSACTION', ownerId, pdf),
          );
          receiptDocId = uploaded.id;
        }

        const res = await firstValueFrom(
          this.paymentsApi.resolveException(value.ticketId, {
            action: value.action,
            receiptDocumentId: receiptDocId,
            externalReceiptReference: value.externalReceiptReference.trim() || null,
            actualPtoFeeMinorUnits: null,
            actualAgentFeeMinorUnits: null,
            notes: value.notes.trim() || null,
          }),
        );

        this.successMessage.set(
          `Resolved ticket with ${res.ticket.resolutionAction}; order status is now ${res.renewalOrder.status}.`,
        );
        this.formModel.set({
          ticketId: '',
          action: 'CONTROLLED_RETRY',
          externalReceiptReference: '',
          notes: '',
        });
        this.receiptFile.set(null);
        if (this.receiptInputEl) {
          this.receiptInputEl.value = '';
        }
        await this.refreshAll();
      } catch (err) {
        this.errorMessage.set(this.extractError(err, 'Failed to resolve exception ticket.'));
      } finally {
        this.resolving.set(false);
      }
    });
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
