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
