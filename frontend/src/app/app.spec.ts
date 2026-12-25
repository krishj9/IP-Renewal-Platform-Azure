import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { MoneyPipe } from './core/pipes/money.pipe';
import { SessionContextService } from './core/services/session-context.service';
import { tenantContextInterceptor } from './core/interceptors/tenant-context.interceptor';

describe('MoneyPipe', () => {
  const pipe = new MoneyPipe();

  it('formats USD integer minor units accurately without float arithmetic', () => {
    expect(pipe.transform(50_000, 'USD')).toBe('$500.00');
    expect(pipe.transform(105, 'USD')).toBe('$1.05');
    expect(pipe.transform(0, 'USD')).toBe('$0.00');
    expect(pipe.transform(150_000, 'EUR')).toContain('1,500.00');
  });

  it('handles zero-decimal currencies and invalid inputs safely', () => {
    expect(pipe.transform(5000, 'JPY')).toBe('¥5,000');
    expect(pipe.transform(null, 'USD')).toBe('—');
    expect(pipe.transform(12.34, 'USD')).toBe('—');
  });
});

describe('tenantContextInterceptor', () => {
  let http: HttpClient;
  let httpMock: HttpTestingController;
  let session: SessionContextService;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([tenantContextInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    httpMock = TestBed.inject(HttpTestingController);
    session = TestBed.inject(SessionContextService);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('attaches X-Tenant-Id, X-Actor-Id, and X-Role headers to /api/v1 requests', () => {
    session.switchToTenantRole('11111111-1111-1111-1111-111111111111', 'FINANCE_APPROVER');

    http.get('/api/v1/invoices').subscribe();

    const req = httpMock.expectOne('/api/v1/invoices');
    expect(req.request.headers.get('X-Tenant-Id')).toBe('11111111-1111-1111-1111-111111111111');
    expect(req.request.headers.get('X-Actor-Id')).toBe('finance-approver');
    expect(req.request.headers.get('X-Role')).toBe('FINANCE_APPROVER');
    req.flush([]);
  });

  it('omits X-Tenant-Id when not set (e.g. SYSTEM onboarding)', () => {
    session.setRole('SYSTEM');
    session.setTenantId('');

    http.post('/api/v1/tenants', {}).subscribe();

    const req = httpMock.expectOne('/api/v1/tenants');
    expect(req.request.headers.has('X-Tenant-Id')).toBe(false);
    expect(req.request.headers.get('X-Role')).toBe('SYSTEM');
    req.flush({});
  });
});
