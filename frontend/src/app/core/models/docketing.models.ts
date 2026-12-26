export type AssetType = 'PATENT' | 'TRADEMARK';
export type VerificationStatus = 'UNVERIFIED' | 'VERIFIED';
export type DocumentOwnerType = 'ASSET' | 'PTO_TRANSACTION';

export interface DocketEventDto {
  readonly id: string;
  readonly assetId: string;
  readonly eventType: string;
  readonly windowLabel: string;
  readonly windowOpenDate: string;
  readonly rawDueDate: string;
  readonly dueDate: string;
  readonly graceEndDate: string;
  readonly ruleVersion: string;
  readonly verificationStatus: VerificationStatus;
  readonly verifiedByActorId: string | null;
  readonly verifiedAtUtc: string | null;
  readonly createdAtUtc: string;
}

export interface DocumentAttachmentDto {
  readonly id: string;
  readonly tenantId: string;
  readonly ownerType: DocumentOwnerType;
  readonly ownerId: string;
  readonly fileName: string;
  readonly contentType: string;
  readonly fileSizeBytes: number;
  readonly blobUri: string;
  readonly sha256Hash: string;
  readonly uploadedByActorId: string;
  readonly uploadedAtUtc: string;
}

export interface IpAssetDto {
  readonly id: string;
  readonly tenantId: string;
  readonly assetType: AssetType;
  readonly jurisdictionCode: string;
  readonly title: string;
  readonly officialNumber: string;
  readonly filingDate: string | null;
  readonly grantDate: string;
  readonly status: string;
  readonly createdAtUtc: string;
  readonly docketEvents: readonly DocketEventDto[];
  readonly documents: readonly DocumentAttachmentDto[];
}

export interface CreateAssetRequest {
  readonly assetType: AssetType;
  readonly jurisdictionCode: string;
  readonly title: string;
  readonly officialNumber: string;
  readonly grantDate: string;
  readonly filingDate: string | null;
}

export interface CreateAssetResultDto {
  readonly asset: IpAssetDto;
}

export interface VerifyDocketEventResultDto {
  readonly docketEvent: DocketEventDto;
  readonly outboxMessageId: string;
}
