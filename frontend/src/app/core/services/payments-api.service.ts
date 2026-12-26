import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  BankInboundIngestionResultDto,
  BulkDispatchResultDto,
  CashReconciliationSummaryDto,
  CreatePaymentInstructionRequest,
  DisbursementBatchDto,
  ExceptionTicketDto,
  MockPtoMode,
  MockPtoModeDto,
  MockRailMode,
  MockRailModeDto,
  PaymentInstructionDto,
  PaymentInstrumentDto,
  PaymentRail,
  PositivePayExceptionDto,
  PtoChannel,
  RegisterPaymentInstrumentRequest,
  RenewalInstructionDecision,
  RenewalOrderDto,
  ResolveExceptionRequest,
  ResolveExceptionResultDto,
  SimulateWebhookRequest,
  SuspenseLedgerEntryDto,
  VerifyMicroDepositsResultDto,
  WebhookProcessResultDto,
} from '../models/payments.models';

@Injectable({ providedIn: 'root' })
export class PaymentsApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiBaseUrl;

  listRenewals(): Observable<RenewalOrderDto[]> {
    return this.http.get<RenewalOrderDto[]>(`${this.baseUrl}/api/v1/renewals`);
  }

  instructRenewal(
    orderId: string,
    decision: RenewalInstructionDecision,
  ): Observable<RenewalOrderDto> {
    return this.http.post<RenewalOrderDto>(`${this.baseUrl}/api/v1/renewals/${orderId}/instruct`, {
      decision,
    });
  }

  approveRenewal(orderId: string): Observable<RenewalOrderDto> {
    return this.http.post<RenewalOrderDto>(`${this.baseUrl}/api/v1/renewals/${orderId}/approve`, {});
  }

  dispatchBulkBatch(): Observable<BulkDispatchResultDto> {
    return this.http.post<BulkDispatchResultDto>(
      `${this.baseUrl}/api/v1/renewals/bulk/dispatch`,
      {},
    );
  }

  listExceptions(status?: 'OPEN' | 'RESOLVED'): Observable<ExceptionTicketDto[]> {
    const query = status ? `?status=${status}` : '';
    return this.http.get<ExceptionTicketDto[]>(`${this.baseUrl}/api/v1/ops/exceptions${query}`);
  }

  resolveException(
    ticketId: string,
    request: ResolveExceptionRequest,
  ): Observable<ResolveExceptionResultDto> {
    return this.http.post<ResolveExceptionResultDto>(
      `${this.baseUrl}/api/v1/ops/exceptions/${ticketId}/resolve`,
      request,
    );
  }

  getMockModes(): Observable<MockPtoModeDto[]> {
    return this.http.get<MockPtoModeDto[]>(`${this.baseUrl}/api/v1/mocks/pto/modes`);
  }

  setMockMode(channel: PtoChannel, mode: MockPtoMode): Observable<MockPtoModeDto> {
    return this.http.post<MockPtoModeDto>(`${this.baseUrl}/api/v1/mocks/pto/${channel}/mode`, {
      mode,
    });
  }

  listPaymentInstruments(): Observable<PaymentInstrumentDto[]> {
    return this.http.get<PaymentInstrumentDto[]>(`${this.baseUrl}/api/v1/payment-instruments`);
  }

  registerPaymentInstrument(
    request: RegisterPaymentInstrumentRequest,
  ): Observable<PaymentInstrumentDto> {
    return this.http.post<PaymentInstrumentDto>(
      `${this.baseUrl}/api/v1/payment-instruments`,
      request,
    );
  }

  verifyMicroDeposits(
    instrumentId: string,
    amountAMinorUnits: number,
    amountBMinorUnits: number,
  ): Observable<VerifyMicroDepositsResultDto> {
    return this.http.post<VerifyMicroDepositsResultDto>(
      `${this.baseUrl}/api/v1/payment-instruments/${instrumentId}/verify-microdeposits`,
      { amountAMinorUnits, amountBMinorUnits },
    );
  }

  listPaymentInstructions(): Observable<PaymentInstructionDto[]> {
    return this.http.get<PaymentInstructionDto[]>(`${this.baseUrl}/api/v1/payments/instructions`);
  }

  createPaymentInstruction(
    request: CreatePaymentInstructionRequest,
  ): Observable<PaymentInstructionDto> {
    return this.http.post<PaymentInstructionDto>(
      `${this.baseUrl}/api/v1/payments/instructions`,
      request,
    );
  }

  capturePaymentInstruction(instructionId: string): Observable<PaymentInstructionDto> {
    return this.http.post<PaymentInstructionDto>(
      `${this.baseUrl}/api/v1/payments/instructions/${instructionId}/capture`,
      {},
    );
  }

  getMockRailModes(): Observable<MockRailModeDto[]> {
    return this.http.get<MockRailModeDto[]>(`${this.baseUrl}/api/v1/mocks/rails/modes`);
  }

  setMockRailMode(rail: PaymentRail, mode: MockRailMode): Observable<MockRailModeDto> {
    return this.http.post<MockRailModeDto>(`${this.baseUrl}/api/v1/mocks/rails/${rail}/mode`, {
      mode,
    });
  }

  simulatePaymentWebhook(request: SimulateWebhookRequest): Observable<WebhookProcessResultDto> {
    return this.http.post<WebhookProcessResultDto>(
      `${this.baseUrl}/api/v1/mocks/rails/simulate-webhook`,
      request,
    );
  }

  listDisbursementBatches(): Observable<DisbursementBatchDto[]> {
    return this.http.get<DisbursementBatchDto[]>(`${this.baseUrl}/api/v1/payments/batches`);
  }

  dispatchNachaBatch(secCode: 'CCD' | 'CTX' = 'CCD'): Observable<DisbursementBatchDto> {
    return this.http.post<DisbursementBatchDto>(
      `${this.baseUrl}/api/v1/payments/batches/nacha/dispatch`,
      { secCode, renewalOrderIds: null },
    );
  }

  dispatchVirtualCardBatch(): Observable<DisbursementBatchDto> {
    return this.http.post<DisbursementBatchDto>(
      `${this.baseUrl}/api/v1/payments/batches/virtual-card/dispatch`,
      { renewalOrderIds: null },
    );
  }

  simulateBankSftpInbound(
    fileKind: 'ACK' | 'NAK' | 'NACHA_RETURN' | 'VCARD_SETTLEMENT',
    batchNumber: string | null,
    traceOrIdempotencyKey: string | null,
    returnCode: string | null = null,
  ): Observable<BankInboundIngestionResultDto> {
    return this.http.post<BankInboundIngestionResultDto>(
      `${this.baseUrl}/api/v1/mocks/bank-sftp/simulate-inbound`,
      { fileKind, batchNumber, traceOrIdempotencyKey, returnCode, settledAmountMinorUnits: null, detail: null },
    );
  }

  listPositivePayExceptions(): Observable<PositivePayExceptionDto[]> {
    return this.http.get<PositivePayExceptionDto[]>(
      `${this.baseUrl}/api/v1/ops/positive-pay/exceptions`,
    );
  }

  decidePositivePayException(
    id: string,
    decision: 'PAY' | 'RETURN',
    notes: string,
  ): Observable<PositivePayExceptionDto> {
    return this.http.post<PositivePayExceptionDto>(
      `${this.baseUrl}/api/v1/ops/positive-pay/exceptions/${id}/decide`,
      { decision, notes },
    );
  }

  simulatePositivePayException(): Observable<PositivePayExceptionDto[]> {
    const suffix = Math.floor(Math.random() * 90000 + 10000);
    return this.http.post<PositivePayExceptionDto[]>(
      `${this.baseUrl}/api/v1/mocks/positive-pay/simulate-exception`,
      {
        exceptions: [
          {
            bankItemReference: `BK-ROGUE-${suffix}`,
            instrumentKind: 'ACH_DEBIT_RULE',
            presentedSerialOrCompanyId: '9999888877',
            presentedPayeeName: 'ROGUE DEBIT CORP',
            presentedAmountMinorUnits: 395000,
            currency: 'USD',
            mismatchReason: 'UNAUTHORIZED_ACH_COMPANY_ID',
            cutoffAtUtc: null,
          },
        ],
      },
    );
  }

  getCashReconciliationSummary(): Observable<CashReconciliationSummaryDto> {
    return this.http.get<CashReconciliationSummaryDto>(
      `${this.baseUrl}/api/v1/ops/reconciliation/summary`,
    );
  }

  listSuspenseEntries(): Observable<SuspenseLedgerEntryDto[]> {
    return this.http.get<SuspenseLedgerEntryDto[]>(
      `${this.baseUrl}/api/v1/ops/reconciliation/suspense`,
    );
  }

  resolveSuspenseEntry(
    id: string,
    resolutionStatus: 'ALLOCATED' | 'WRITTEN_OFF',
    notes: string,
  ): Observable<SuspenseLedgerEntryDto> {
    return this.http.post<SuspenseLedgerEntryDto>(
      `${this.baseUrl}/api/v1/ops/reconciliation/suspense/${id}/resolve`,
      { resolutionStatus, notes },
    );
  }

  ingestSampleBai2(): Observable<unknown> {
    const fileId = `BAI2${Date.now().toString().slice(-8)}`;
    const rawBai2Content = [
      `01,021000021,IPPLATFORMSVC,261229,0600,${fileId},80,1,2/`,
      '02,IPPLATFORMSVC,021000021,1,261228,2359,USD,2/',
      '03,440099887766,USD,010,50000000,,,015,49998500,,,100,0,0,,400,1500,1,/',
      '16,699,1500,0,BKREF900104,NONEREF,MONTHLY ACCOUNT ANALYSIS CHARGE/',
      '49,100001500,3/',
      '98,100001500,1,5/',
      '99,100001500,1,7/',
    ].join('\n');
    return this.http.post(`${this.baseUrl}/api/v1/mocks/bai2/drop-and-ingest`, { rawBai2Content });
  }
}
