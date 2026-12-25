import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  InvoiceDto,
  OnboardTenantRequest,
  OnboardTenantResultDto,
} from '../models/tenancy.models';

@Injectable({ providedIn: 'root' })
export class TenancyApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = `${environment.apiBaseUrl}/api/v1`;

  onboardTenant(request: OnboardTenantRequest): Observable<OnboardTenantResultDto> {
    return this.http.post<OnboardTenantResultDto>(`${this.baseUrl}/tenants`, request);
  }

  getInvoices(invoiceType?: 'SOFTWARE' | 'RENEWAL'): Observable<InvoiceDto[]> {
    let params = new HttpParams();
    if (invoiceType) {
      params = params.set('type', invoiceType);
    }

    return this.http.get<InvoiceDto[]>(`${this.baseUrl}/invoices`, { params });
  }
}
