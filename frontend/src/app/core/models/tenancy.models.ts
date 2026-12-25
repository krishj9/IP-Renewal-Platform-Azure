export interface MoneyAmount {
  amountMinorUnits: number;
  currency: string;
}

export interface InvoiceLineItemDto {
  lineItemId: string;
  category: string;
  description: string;
  quantity: number;
  unitAmountMinorUnits: number;
  lineTotalMinorUnits: number;
  currency: string;
}

export interface InvoiceDto {
  invoiceId: string;
  tenantId: string;
  subscriptionId: string;
  invoiceNumber: string;
  invoiceType: string;
  status: string;
  totalAmountMinorUnits: number;
  currency: string;
  issuedAtUtc: string;
  dueAtUtc: string;
  lineItems: InvoiceLineItemDto[];
}

export interface OnboardTenantRequest {
  legalName: string;
  adminFullName: string;
  billingEmail: string;
  countryCode: string;
  paymentMethodBrand: string;
  paymentMethodLast4: string;
  paymentMethodToken: string;
}

export interface OnboardTenantResultDto {
  tenantId: string;
  legalName: string;
  adminFullName: string;
  billingEmail: string;
  countryCode: string;
  subscriptionId: string;
  planTier: string;
  subscriptionStatus: string;
  monthlyAmountMinorUnits: number;
  currency: string;
  periodStart: string;
  periodEnd: string;
  paymentMethodBrand: string;
  paymentMethodLast4: string;
  initialInvoice: InvoiceDto;
}

export interface ProblemDetailsError {
  status?: number;
  title?: string;
  detail?: string;
  code?: string;
}
