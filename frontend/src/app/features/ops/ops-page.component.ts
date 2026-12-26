import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { FormField, form, required, submit } from '@angular/forms/signals';
import { firstValueFrom } from 'rxjs';
import {
  ExceptionResolutionAction,
  ExceptionTicketDto,
  MockPtoMode,
  MockPtoModeDto,
  MockRailMode,
  MockRailModeDto,
  PaymentInstructionDto,
  PaymentRail,
  PtoChannel,
} from '../../core/models/payments.models';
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
  imports: [FormField],
  template: `
    <div class="page">
      <header class="page-header">
        <div>
          <p class="eyebrow">BR-05 &middot; BR-07 &middot; Platform Operations &amp; Mock PTO Controls</p>
          <h1>Ops Exception Queue &amp; Failure-Mode Simulator</h1>
          <p class="subtitle">
            Toggle failure modes across all 3 Mock PTO adapters, flush USPTO Bulk CSV batches to SFTP, and resolve payment exceptions with controlled retries or manual Receipt PDFs.
          </p>
        </div>

        <button type="button" class="btn-secondary" (click)="refreshAll()" [disabled]="loading()">
          {{ loading() ? 'Refreshing...' : 'Refresh' }}
        </button>
      </header>

      @if (!isPlatformOps()) {
        <div class="notice warn">
          Current role is <strong>{{ session.role() }}</strong>. Switch to <strong>PLATFORM_OPS</strong> to toggle Mock PTO modes, flush bulk batches, or resolve exception tickets.
        </div>
      }

      @if (errorMessage()) {
        <div class="notice error-banner" role="alert">{{ errorMessage() }}</div>
      }

      @if (successMessage()) {
        <div class="notice ok-banner" role="status">{{ successMessage() }}</div>
      }

      <section class="card" aria-labelledby="mocks-heading">
        <div class="card-header">
          <h2 id="mocks-heading">Mock PTO Failure-Mode Switcher</h2>
          <button
            type="button"
            class="btn-primary-sm"
            (click)="flushBulkBatch()"
            [disabled]="flushingBulk() || !hasTenant() || !isPlatformOps()"
          >
            {{ flushingBulk() ? 'Dispatching CSV Batch...' : 'Flush Bulk CSV Batch (SFTP)' }}
          </button>
        </div>

        <div class="mock-grid">
          @for (item of mockModes(); track item.channel) {
            <div class="mock-tile">
              <div class="mock-title">{{ item.channel }}</div>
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
            </div>
          }
        </div>
      </section>

      <section class="card" aria-labelledby="rails-heading">
        <div class="card-header">
          <h2 id="rails-heading">Card &amp; ACH Payment Rail Chaos &amp; HMAC Webhook Simulator (Slice 5)</h2>
          <span class="pill" [class.ok]="isPlatformOps()">Requires: PLATFORM_OPS</span>
        </div>

        <div class="mock-grid">
          @for (item of railModes(); track item.rail) {
            <div class="mock-tile">
              <div class="mock-title">{{ item.rail }}</div>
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
            </div>
          }

          <form (submit)="onSimulateWebhook($event)" novalidate class="mock-tile">
            <div class="mock-title">Simulate Signed HMAC Webhook</div>
            <select [formField]="webhookForm.externalTransactionId">
              <option value="">Select Payment Instruction</option>
              @for (pi of railInstructions(); track pi.id) {
                @if (pi.externalTransactionId) {
                  <option [value]="pi.externalTransactionId">
                    {{ pi.rail }} · {{ pi.externalTransactionId }} ({{ pi.status }})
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
              placeholder="Return/Dispute code (e.g. R29, R01, C01, fraudulent)"
            />
            <button
              type="submit"
              class="btn-primary-sm"
              [disabled]="simulatingWebhook() || !isPlatformOps()"
            >
              {{ simulatingWebhook() ? 'Sending...' : 'Send HMAC Webhook' }}
            </button>
          </form>
        </div>
      </section>

      <div class="grid">
        <section class="card" aria-labelledby="queue-heading">
          <div class="card-header">
            <h2 id="queue-heading">Exception Queue</h2>
            <span class="pill">{{ openTickets().length }} open</span>
          </div>

          @if (tickets().length === 0) {
            <div class="empty-state">
              <p>No exception tickets for this tenant.</p>
              <small>Toggle a failure mode above (TIMEOUT, PARTIAL_FAIL, or FEE_VARIANCE) and approve a renewal to exercise Ops triage.</small>
            </div>
          } @else {
            <div class="ticket-list">
              @for (ticket of tickets(); track ticket.id) {
                <article
                  class="ticket-card"
                  [class.selected]="selectedTicketId() === ticket.id"
                >
                  <div class="ticket-top">
                    <div class="badges">
                      <span class="prio" [attr.data-prio]="ticket.priority">{{ ticket.priority }}</span>
                      <span class="cat">{{ ticket.category }}</span>
                      <code>{{ ticket.channel }}</code>
                    </div>
                    <span class="status" [class.resolved]="ticket.status === 'RESOLVED'">
                      {{ ticket.status }}
                    </span>
                  </div>
                  <h3>{{ ticket.summary }}</h3>
                  <p class="detail">{{ ticket.detail }}</p>
                  <div class="ticket-foot">
                    <span>Due: <strong>{{ ticket.dueDate }}</strong></span>
                    @if (ticket.status === 'OPEN' && isPlatformOps()) {
                      <button
                        type="button"
                        class="btn-select"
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
        </section>

        <section class="card" aria-labelledby="resolve-heading">
          <div class="card-header">
            <h2 id="resolve-heading">Resolve Exception</h2>
            <span class="pill" [class.ok]="isPlatformOps()">Requires: PLATFORM_OPS</span>
          </div>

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
                <small class="hint">Attached: {{ receiptFile()!.name }}</small>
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
              class="btn-primary"
              [disabled]="resolving() || !isPlatformOps() || !hasTenant()"
            >
              {{ resolving() ? 'Resolving...' : 'Submit Resolution' }}
            </button>
          </form>
        </section>
      </div>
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
      margin-bottom: 1rem;
      gap: 0.75rem;
    }

    .card-header h2 {
      margin: 0;
      font-size: 1.05rem;
      color: #0f172a;
    }

    .mock-grid {
      display: grid;
      grid-template-columns: repeat(3, minmax(180px, 1fr));
      gap: 0.85rem;
    }

    @media (max-width: 780px) {
      .mock-grid {
        grid-template-columns: 1fr;
      }
    }

    .mock-tile {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.85rem;
      background: #f8fafc;
      display: flex;
      flex-direction: column;
      gap: 0.45rem;
    }

    .mock-title {
      font-weight: 700;
      font-size: 0.82rem;
      color: #0f172a;
    }

    .grid {
      display: grid;
      grid-template-columns: 1.3fr 1fr;
      gap: 1.25rem;
      align-items: start;
    }

    @media (max-width: 960px) {
      .grid {
        grid-template-columns: 1fr;
      }
    }

    .ticket-list {
      display: flex;
      flex-direction: column;
      gap: 0.85rem;
    }

    .ticket-card {
      border: 1px solid #e2e8f0;
      border-radius: 8px;
      padding: 0.9rem;
      background: #f8fafc;
    }

    .ticket-card.selected {
      border-color: #0284c7;
      box-shadow: 0 0 0 2px rgba(2, 132, 199, 0.15);
    }

    .ticket-top,
    .ticket-foot {
      display: flex;
      justify-content: space-between;
      align-items: center;
      gap: 0.5rem;
      flex-wrap: wrap;
    }

    .badges {
      display: flex;
      gap: 0.4rem;
      align-items: center;
    }

    .prio,
    .cat,
    .status,
    .pill {
      font-size: 0.68rem;
      font-weight: 700;
      padding: 0.16rem 0.5rem;
      border-radius: 999px;
    }

    .prio[data-prio='CRITICAL'] {
      background: #fee2e2;
      color: #991b1b;
    }

    .prio[data-prio='HIGH'] {
      background: #ffedd5;
      color: #9a3412;
    }

    .prio[data-prio='MEDIUM'] {
      background: #fef3c7;
      color: #92400e;
    }

    .prio[data-prio='LOW'] {
      background: #e2e8f0;
      color: #334155;
    }

    .cat {
      background: #ede9fe;
      color: #5b21b6;
    }

    .status {
      background: #fef3c7;
      color: #92400e;
    }

    .status.resolved {
      background: #dcfce7;
      color: #166534;
    }

    .pill {
      background: #f1f5f9;
      color: #475569;
    }

    .pill.ok {
      background: #dcfce7;
      color: #166534;
    }

    .ticket-card h3 {
      margin: 0.45rem 0 0.2rem;
      font-size: 0.94rem;
      color: #0f172a;
    }

    .detail {
      margin: 0 0 0.55rem;
      font-size: 0.8rem;
      color: #475569;
    }

    .form-stack {
      display: flex;
      flex-direction: column;
      gap: 0.8rem;
    }

    .field {
      display: flex;
      flex-direction: column;
      gap: 0.3rem;
      font-size: 0.82rem;
    }

    .field span {
      font-weight: 600;
      color: #334155;
    }

    input,
    select {
      border: 1px solid #cbd5e1;
      border-radius: 6px;
      padding: 0.48rem 0.6rem;
      font-size: 0.84rem;
      font-family: inherit;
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

    button {
      cursor: pointer;
      font-family: inherit;
      font-weight: 600;
      border-radius: 6px;
      border: none;
    }

    button:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }

    .btn-primary {
      background: #0284c7;
      color: #ffffff;
      padding: 0.6rem 1rem;
      font-size: 0.86rem;
    }

    .btn-primary-sm {
      background: #0f766e;
      color: #ffffff;
      padding: 0.42rem 0.8rem;
      font-size: 0.78rem;
    }

    .btn-secondary {
      background: #ffffff;
      border: 1px solid #cbd5e1;
      color: #0f172a;
      padding: 0.48rem 0.9rem;
      font-size: 0.82rem;
    }

    .btn-select {
      background: #0284c7;
      color: #ffffff;
      padding: 0.3rem 0.65rem;
      font-size: 0.74rem;
    }

    .resolved-note {
      color: #166534;
      font-size: 0.74rem;
    }

    .hint {
      color: #475569;
      font-size: 0.75rem;
    }

    .empty-state {
      text-align: center;
      padding: 1.75rem 1rem;
      color: #64748b;
      border: 1px dashed #cbd5e1;
      border-radius: 8px;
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
  readonly tickets = signal<ExceptionTicketDto[]>([]);
  readonly loading = signal(false);
  readonly flushingBulk = signal(false);
  readonly resolving = signal(false);
  readonly simulatingWebhook = signal(false);
  readonly receiptFile = signal<File | null>(null);
  readonly errorMessage = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);
  private receiptInputEl: HTMLInputElement | null = null;

  readonly hasTenant = computed(() => this.session.tenantId().length > 0);
  readonly isPlatformOps = computed(() => this.session.role() === 'PLATFORM_OPS');
  readonly openTickets = computed(() => this.tickets().filter((t) => t.status === 'OPEN'));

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
      } else {
        const modes = await firstValueFrom(this.paymentsApi.getMockModes());
        this.mockModes.set(modes);
        this.tickets.set([]);
        this.railInstructions.set([]);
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
