import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  CreateAssetRequest,
  CreateAssetResultDto,
  DocumentAttachmentDto,
  DocumentOwnerType,
  IpAssetDto,
  VerifyDocketEventResultDto,
} from '../models/docketing.models';

@Injectable({ providedIn: 'root' })
export class DocketingApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiBaseUrl;

  listAssets(): Observable<IpAssetDto[]> {
    return this.http.get<IpAssetDto[]>(`${this.baseUrl}/api/v1/assets`);
  }

  createAsset(request: CreateAssetRequest): Observable<CreateAssetResultDto> {
    return this.http.post<CreateAssetResultDto>(`${this.baseUrl}/api/v1/assets`, request);
  }

  uploadDocument(
    ownerType: DocumentOwnerType,
    ownerId: string,
    file: File,
  ): Observable<DocumentAttachmentDto> {
    const formData = new FormData();
    formData.append('ownerType', ownerType);
    formData.append('ownerId', ownerId);
    formData.append('file', file, file.name);
    return this.http.post<DocumentAttachmentDto>(`${this.baseUrl}/api/v1/documents`, formData);
  }

  downloadDocument(documentId: string): Observable<Blob> {
    return this.http.get(`${this.baseUrl}/api/v1/documents/${documentId}/download`, {
      responseType: 'blob',
    });
  }

  verifyDocketEvent(docketEventId: string): Observable<VerifyDocketEventResultDto> {
    return this.http.post<VerifyDocketEventResultDto>(
      `${this.baseUrl}/api/v1/docket-events/${docketEventId}/verify`,
      {},
    );
  }
}
