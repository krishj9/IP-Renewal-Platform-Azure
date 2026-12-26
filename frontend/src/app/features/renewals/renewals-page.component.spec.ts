import { provideHttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { PaymentsApiService } from '../../core/services/payments-api.service';
import { SessionContextService } from '../../core/services/session-context.service';
import { TenancyApiService } from '../../core/services/tenancy-api.service';
import { RenewalsPageComponent } from './renewals-page.component';

describe('RenewalsPageComponent', () => {
  const sampleOrders = [
    {
      id: 'ord-1',
      tenantId: 'tenant-1',
      docketEventId: 'ev-1',
      assetId: 'asset-1',
      assetType: 'PATENT',
      jurisdictionCode: 'EP',
      windowLabel: 'EP-YR-04',
      dueDate: '2026-06-01',
      graceEndDate: '2026-12-01',
      channel: 'API_REST' as const,
      quotedPtoFeeMinorUnits: 120000,
      quotedAgentFeeMinorUnits: 0,
      quotedServiceFeeMinorUnits: 15000,
      quotedTotalMinorUnits: 135000,
      currency: 'USD',
      actualPtoFeeMinorUnits: null,
      actualAgentFeeMinorUnits: null,
      status: 'INSTRUCTED_PAY' as const,
      attemptCount: 0,
      instructedByActorId: 'ip-1',
      instructedAtUtc: '2026-02-01T10:00:00Z',
      approvedByActorId: null,
      approvedAtUtc: null,
      confirmedReceiptDocumentId: null,
      externalReceiptReference: null,
      confirmedAtUtc: null,
      lastExceptionReason: null,
      createdAtUtc: '2026-02-01T09:00:00Z',
      transactions: [],
    },
  ];

  function setup(role: 'IP_MANAGER' | 'FINANCE_APPROVER') {
    TestBed.configureTestingModule({
      imports: [RenewalsPageComponent],
      providers: [
        provideHttpClient(),
        {
          provide: PaymentsApiService,
          useValue: {
            listRenewals: () => of(sampleOrders),
            instructRenewal: () => of(sampleOrders[0]),
            approveRenewal: () => of(sampleOrders[0]),
            listPaymentInstruments: () =>
              of([
                {
                  id: 'inst-1',
                  tenantId: 'tenant-1',
                  instrumentType: 'BANK_ACH' as const,
                  externalToken: 'ba_tok_test_001',
                  brandOrBank: 'SVB Commercial',
                  last4: '6789',
                  routingLast4: '0021',
                  expMonth: null,
                  expYear: null,
                  verificationStatus: 'MICRO_DEPOSITS_SENT',
                  failedVerifyAttempts: 0,
                  isDefault: true,
                  statusReason: null,
                  createdAtUtc: '2026-02-01T09:00:00Z',
                  updatedAtUtc: '2026-02-01T09:00:00Z',
                },
              ]),
            listPaymentInstructions: () => of([]),
          },
        },
        {
          provide: TenancyApiService,
          useValue: { getInvoices: () => of([]) },
        },
        {
          provide: DocketingApiService,
          useValue: { downloadDocument: () => of(new Blob(['%PDF-1.4'])) },
        },
      ],
    });

    const session = TestBed.inject(SessionContextService);
    session.switchToTenantRole('tenant-1', role);
    session.setRole(role);
    return TestBed.createComponent(RenewalsPageComponent);
  }

  it('shows Approve Payment button for FINANCE_APPROVER on INSTRUCTED_PAY order', async () => {
    const fixture = setup('FINANCE_APPROVER');
    await fixture.componentInstance.refreshAll();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('EP-YR-04');
    expect(text).toContain('$1,350.00');
    expect(text).toContain('Approve Payment');
    expect(text).toContain('MICRO_DEPOSITS_SENT');
    expect(text).toContain('Verify 32¢ & 45¢');
  });

  it('hides Approve Payment button for IP_MANAGER', async () => {
    const fixture = setup('IP_MANAGER');
    await fixture.componentInstance.refreshAll();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent as string;
    expect(text).not.toContain('Approve Payment');
    expect(text).toContain('Awaiting FINANCE_APPROVER');
  });

  it('switches form labels and sample defaults between Bank Account (ACH) and Credit Card', async () => {
    const fixture = setup('FINANCE_APPROVER');
    await fixture.componentInstance.refreshAll();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent as string).toContain('Add Bank Account');
    expect(fixture.nativeElement.textContent as string).toContain('Routing Number (9 digits)');

    fixture.componentInstance.selectInstrumentType('CARD');
    fixture.detectChanges();

    const cardText = fixture.nativeElement.textContent as string;
    expect(cardText).toContain('Add Credit Card');
    expect(cardText).toContain('Expiry (MM / YYYY)');
    expect(cardText).not.toContain('Routing Number (9 digits)');
  });
});
