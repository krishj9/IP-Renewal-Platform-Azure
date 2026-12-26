import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  BulkDispatchResultDto,
  CreatePaymentInstructionRequest,
  ExceptionTicketDto,
  MockPtoMode,
  MockPtoModeDto,
  MockRailMode,
  MockRailModeDto,
  PaymentInstructionDto,
  PaymentInstrumentDto,
  PaymentRail,
  PtoChannel,
  RegisterPaymentInstrumentRequest,
  RenewalInstructionDecision,
  RenewalOrderDto,
  ResolveExceptionRequest,
  ResolveExceptionResultDto,
  SimulateWebhookRequest,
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
}
