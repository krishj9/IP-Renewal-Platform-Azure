import { provideHttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { PaymentsApiService } from '../../core/services/payments-api.service';
import { SessionContextService } from '../../core/services/session-context.service';
import { OpsPageComponent } from './ops-page.component';

describe('OpsPageComponent', () => {
  it('renders Mock PTO modes and open exception tickets for PLATFORM_OPS', async () => {
    TestBed.configureTestingModule({
      imports: [OpsPageComponent],
      providers: [
        provideHttpClient(),
        {
          provide: PaymentsApiService,
          useValue: {
            getMockModes: () =>
              of([
                { channel: 'API_REST', mode: 'TIMEOUT' },
                { channel: 'BULK_CSV', mode: 'PARTIAL_FAIL' },
                { channel: 'LOCAL_AGENT', mode: 'FEE_VARIANCE' },
              ]),
            getMockRailModes: () =>
              of([
                { rail: 'CREDIT_CARD_API', mode: 'SUCCESS' },
                { rail: 'ACH_API', mode: 'RETURN_R29' },
              ]),
            listPaymentInstructions: () => of([]),
            listExceptions: () =>
              of([
                {
                  id: 'tkt-1',
                  tenantId: 'tenant-1',
                  renewalOrderId: 'ord-1',
                  ptoTransactionId: 'tx-1',
                  channel: 'API_REST',
                  category: 'PAYMENT_TIMEOUT',
                  priority: 'CRITICAL',
                  dueDate: '2026-01-05',
                  status: 'OPEN',
                  summary: 'Timeout on API_REST',
                  detail: 'Do not auto-retry.',
                  resolutionAction: null,
                  resolutionNotes: null,
                  resolvedByActorId: null,
                  resolvedAtUtc: null,
                  createdAtUtc: '2026-01-01T10:00:00Z',
                },
              ]),
          },
        },
        {
          provide: DocketingApiService,
          useValue: { uploadDocument: () => of({ id: 'doc-1' }) },
        },
      ],
    });

    const session = TestBed.inject(SessionContextService);
    session.switchToTenantRole('tenant-1', 'PLATFORM_OPS');
    session.setRole('PLATFORM_OPS');

    const fixture = TestBed.createComponent(OpsPageComponent);
    await fixture.componentInstance.refreshAll();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('API_REST');
    expect(text).toContain('PAYMENT_TIMEOUT');
    expect(text).toContain('Resolve Ticket');
    expect(text).toContain('CREDIT_CARD_API');
    expect(text).toContain('ACH_API');
  });
});
