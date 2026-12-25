import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { SessionContextService } from '../services/session-context.service';

export const tenantContextInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.includes('/api/v1/')) {
    return next(req);
  }

  const session = inject(SessionContextService);
  let headers = req.headers
    .set('X-Actor-Id', session.actorId())
    .set('X-Role', session.role());

  const tenantId = session.tenantId();
  if (tenantId) {
    headers = headers.set('X-Tenant-Id', tenantId);
  }

  return next(req.clone({ headers }));
};
