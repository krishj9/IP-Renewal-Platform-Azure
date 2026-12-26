import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  BulkDispatchResultDto,
  ExceptionTicketDto,
  MockPtoMode,
  MockPtoModeDto,
  PtoChannel,
  RenewalInstructionDecision,
  RenewalOrderDto,
  ResolveExceptionRequest,
  ResolveExceptionResultDto,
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
}
