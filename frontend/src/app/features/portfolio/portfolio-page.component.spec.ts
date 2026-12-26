import { provideHttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { DocketingApiService } from '../../core/services/docketing-api.service';
import { SessionContextService } from '../../core/services/session-context.service';
import { PortfolioPageComponent } from './portfolio-page.component';

describe('PortfolioPageComponent', () => {
  const sampleAssets = [
    {
      id: 'asset-1',
      tenantId: 'tenant-1',
      assetType: 'PATENT' as const,
      jurisdictionCode: 'US',
      title: 'Lidar Sensor',
      officialNumber: 'US12345678B2',
      filingDate: '2024-01-10',
      grantDate: '2026-01-15',
      status: 'ACTIVE',
      createdAtUtc: '2026-01-15T12:00:00Z',
      docketEvents: [
        {
          id: 'ev-1',
          assetId: 'asset-1',
          eventType: 'MAINTENANCE_FEE',
          windowLabel: 'US-3.5YR',
          windowOpenDate: '2029-01-15',
          rawDueDate: '2029-07-15',
          dueDate: '2029-07-16',
          graceEndDate: '2030-01-15',
          ruleVersion: 'US-PAT-MAINT-V1',
          verificationStatus: 'UNVERIFIED' as const,
          verifiedByActorId: null,
          verifiedAtUtc: null,
          createdAtUtc: '2026-01-15T12:00:00Z',
        },
      ],
      documents: [],
    },
  ];

  function setup(role: 'IP_MANAGER' | 'FINANCE_APPROVER') {
    const apiMock = {
      listAssets: () => of(sampleAssets),
      createAsset: () => of({ asset: sampleAssets[0] }),
      uploadDocument: () => of(null),
      downloadDocument: () => of(new Blob(['%PDF-1.4'], { type: 'application/pdf' })),
      verifyDocketEvent: () =>
        of({
          docketEvent: { ...sampleAssets[0].docketEvents[0], verificationStatus: 'VERIFIED' },
          outboxMessageId: 'outbox-1',
        }),
    };

    TestBed.configureTestingModule({
      imports: [PortfolioPageComponent],
      providers: [
        provideHttpClient(),
        { provide: DocketingApiService, useValue: apiMock },
      ],
    });

    const session = TestBed.inject(SessionContextService);
    session.switchToTenantRole('tenant-1', role);
    if (role === 'IP_MANAGER') {
      session.setRole('IP_MANAGER');
    }

    const fixture = TestBed.createComponent(PortfolioPageComponent);
    return fixture;
  }

  it('shows Verify Deadline button for IP_MANAGER on unverified deadline', async () => {
    const fixture = setup('IP_MANAGER');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('US-3.5YR');
    expect(text).toContain('Verify Deadline');
  });

  it('hides Verify Deadline button for FINANCE_APPROVER', async () => {
    const fixture = setup('FINANCE_APPROVER');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('US-3.5YR');
    expect(text).not.toContain('Verify Deadline');
    expect(text).toContain('IP_MANAGER only');
  });
});
