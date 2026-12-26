export type PtoChannel = 'API_REST' | 'BULK_CSV' | 'LOCAL_AGENT';
export type MockPtoMode =
  | 'SUCCESS'
  | 'TIMEOUT'
  | 'HTTP_500'
  | 'INSUFFICIENT_FUNDS'
  | 'PARTIAL_FAIL'
  | 'FEE_VARIANCE';
export type RenewalOrderStatus =
  | 'ESTIMATED'
  | 'INSTRUCTED_PAY'
  | 'INSTRUCTED_LAPSE'
  | 'APPROVED'
  | 'DISPATCHED'
  | 'AWAITING_CONFIRMATION'
  | 'CONFIRMED_PAID'
  | 'EXCEPTION';
export type RenewalInstructionDecision = 'PAY' | 'LAPSE';
export type ExceptionResolutionAction =
  | 'CONTROLLED_RETRY'
  | 'APPROVE_FEE_VARIANCE'
  | 'MANUAL_RECEIPT';

export interface PtoTransactionDto {
  readonly id: string;
  readonly renewalOrderId: string;
  readonly channel: PtoChannel;
  readonly idempotencyKey: string;
  readonly attemptNumber: number;
  readonly batchId: string | null;
  readonly status: string;
  readonly externalReference: string | null;
  readonly receiptDocumentId: string | null;
  readonly actualPtoFeeMinorUnits: number | null;
  readonly actualAgentFeeMinorUnits: number | null;
  readonly currency: string;
  readonly failureCode: string | null;
  readonly failureDetail: string | null;
  readonly submittedAtUtc: string;
  readonly reconciledAtUtc: string | null;
}

export interface RenewalOrderDto {
  readonly id: string;
  readonly tenantId: string;
  readonly docketEventId: string;
  readonly assetId: string;
  readonly assetType: string;
  readonly jurisdictionCode: string;
  readonly windowLabel: string;
  readonly dueDate: string;
  readonly graceEndDate: string;
  readonly channel: PtoChannel;
  readonly quotedPtoFeeMinorUnits: number;
  readonly quotedAgentFeeMinorUnits: number;
  readonly quotedServiceFeeMinorUnits: number;
  readonly quotedTotalMinorUnits: number;
  readonly currency: string;
  readonly actualPtoFeeMinorUnits: number | null;
  readonly actualAgentFeeMinorUnits: number | null;
  readonly status: RenewalOrderStatus;
  readonly attemptCount: number;
  readonly instructedByActorId: string | null;
  readonly instructedAtUtc: string | null;
  readonly approvedByActorId: string | null;
  readonly approvedAtUtc: string | null;
  readonly confirmedReceiptDocumentId: string | null;
  readonly externalReceiptReference: string | null;
  readonly confirmedAtUtc: string | null;
  readonly lastExceptionReason: string | null;
  readonly createdAtUtc: string;
  readonly transactions: readonly PtoTransactionDto[];
}

export interface ExceptionTicketDto {
  readonly id: string;
  readonly tenantId: string;
  readonly renewalOrderId: string;
  readonly ptoTransactionId: string | null;
  readonly channel: PtoChannel;
  readonly category: string;
  readonly priority: 'CRITICAL' | 'HIGH' | 'MEDIUM' | 'LOW';
  readonly dueDate: string;
  readonly status: 'OPEN' | 'RESOLVED';
  readonly summary: string;
  readonly detail: string;
  readonly resolutionAction: string | null;
  readonly resolutionNotes: string | null;
  readonly resolvedByActorId: string | null;
  readonly resolvedAtUtc: string | null;
  readonly createdAtUtc: string;
}

export interface BulkDispatchResultDto {
  readonly batchId: string | null;
  readonly totalProcessed: number;
  readonly confirmedCount: number;
  readonly exceptionCount: number;
  readonly orders: readonly RenewalOrderDto[];
}

export interface ResolveExceptionRequest {
  readonly action: ExceptionResolutionAction;
  readonly receiptDocumentId: string | null;
  readonly externalReceiptReference: string | null;
  readonly actualPtoFeeMinorUnits: number | null;
  readonly actualAgentFeeMinorUnits: number | null;
  readonly notes: string | null;
}

export interface ResolveExceptionResultDto {
  readonly ticket: ExceptionTicketDto;
  readonly renewalOrder: RenewalOrderDto;
}

export interface MockPtoModeDto {
  readonly channel: PtoChannel;
  readonly mode: MockPtoMode;
}

export type PaymentInstrumentType = 'CARD' | 'BANK_ACH';
export type PaymentRail = 'CREDIT_CARD_API' | 'ACH_API';
export type MockRailMode =
  | 'SUCCESS'
  | 'SOFT_DECLINE'
  | 'HARD_DECLINE'
  | 'TIMEOUT'
  | 'CHARGEBACK'
  | 'SUCCESS_T1'
  | 'RETURN_R01'
  | 'RETURN_R02'
  | 'RETURN_R29'
  | 'NOC_C01';

export interface PaymentInstrumentDto {
  readonly id: string;
  readonly tenantId: string;
  readonly instrumentType: PaymentInstrumentType;
  readonly externalToken: string;
  readonly brandOrBank: string;
  readonly last4: string;
  readonly routingLast4: string | null;
  readonly expMonth: number | null;
  readonly expYear: number | null;
  readonly verificationStatus: string;
  readonly failedVerifyAttempts: number;
  readonly isDefault: boolean;
  readonly statusReason: string | null;
  readonly createdAtUtc: string;
  readonly updatedAtUtc: string;
}

export interface PaymentRailAttemptDto {
  readonly id: string;
  readonly idempotencyKey: string;
  readonly phase: string;
  readonly attemptNumber: number;
  readonly outcome: string;
  readonly processorFeeMinorUnits: number | null;
  readonly networkReference: string | null;
  readonly failureCode: string | null;
  readonly failureDetail: string | null;
  readonly occurredAtUtc: string;
}

export interface PaymentInstructionDto {
  readonly id: string;
  readonly tenantId: string;
  readonly renewalOrderId: string | null;
  readonly invoiceId: string | null;
  readonly invoiceKind: string | null;
  readonly instrumentId: string;
  readonly rail: PaymentRail;
  readonly direction: string;
  readonly secCode: string | null;
  readonly amountMinorUnits: number;
  readonly currency: string;
  readonly status: string;
  readonly attemptCount: number;
  readonly externalTransactionId: string | null;
  readonly authExpiresAtUtc: string | null;
  readonly returnOrDeclineCode: string | null;
  readonly lastDetail: string | null;
  readonly disputeFeeMinorUnits: number | null;
  readonly createdAtUtc: string;
  readonly updatedAtUtc: string;
  readonly attempts: readonly PaymentRailAttemptDto[];
}

export interface RegisterPaymentInstrumentRequest {
  readonly instrumentType: PaymentInstrumentType;
  readonly externalToken: string;
  readonly brandOrBank: string;
  readonly last4: string;
  readonly routingNumber9Digits: string | null;
  readonly expMonth: number | null;
  readonly expYear: number | null;
  readonly instantVerified: boolean;
  readonly isDefault: boolean;
}

export interface VerifyMicroDepositsResultDto {
  readonly instrumentId: string;
  readonly verified: boolean;
  readonly verificationStatus: string;
  readonly failedVerifyAttempts: number;
  readonly statusReason: string | null;
}

export interface CreatePaymentInstructionRequest {
  readonly rail: PaymentRail;
  readonly instrumentId: string;
  readonly renewalOrderId: string | null;
  readonly invoiceId: string | null;
  readonly invoiceKind: string | null;
  readonly secCode: string | null;
  readonly amountMinorUnits: number;
  readonly currency: string;
  readonly direction: 'INBOUND_COLLECTION' | 'OUTBOUND_DISBURSEMENT';
  readonly autoCapture: boolean;
}

export interface MockRailModeDto {
  readonly rail: PaymentRail;
  readonly mode: MockRailMode;
}

export interface SimulateWebhookRequest {
  readonly provider: 'card' | 'ach';
  readonly eventType: string;
  readonly eventId: string | null;
  readonly idempotencyKey: string | null;
  readonly externalTransactionId: string | null;
  readonly processorFeeMinorUnits: number | null;
  readonly networkReference: string | null;
  readonly returnOrDisputeCode: string | null;
  readonly disputeFeeMinorUnits: number | null;
  readonly detail: string | null;
}

export interface WebhookProcessResultDto {
  readonly provider: string;
  readonly providerEventId: string;
  readonly eventType: string;
  readonly duplicateIgnored: boolean;
  readonly paymentInstructionId: string | null;
  readonly resultingStatus: string | null;
  readonly exceptionTicketId: string | null;
}
