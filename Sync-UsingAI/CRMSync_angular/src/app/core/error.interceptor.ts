import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { ProblemDetails } from '../models/api.models';
import { ToastService } from './toast.service';

/** Turns an API failure (RFC 7807 problem details) into a toast that carries the correlation ID. */
export const errorInterceptor: HttpInterceptorFn = (req, next) => {
  const toasts = inject(ToastService);

  return next(req).pipe(
    catchError((err: HttpErrorResponse) => {
      // Callers that handle a failure themselves (for example a not-yet-built endpoint) opt out with this header.
      if (req.headers.has('X-Silent')) return throwError(() => err);

      toasts.error(describeError(err), correlationIdOf(err));
      return throwError(() => err);
    }),
  );
};

export function problemOf(err: unknown): ProblemDetails | null {
  const body = (err as HttpErrorResponse)?.error;
  return body && typeof body === 'object' ? (body as ProblemDetails) : null;
}

export function correlationIdOf(err: HttpErrorResponse): string | undefined {
  return problemOf(err)?.correlationId ?? err.headers?.get('X-Correlation-Id') ?? undefined;
}

export function describeError(err: HttpErrorResponse): string {
  if (err.status === 0) return 'The API is unreachable. Check that the backend is running.';
  const p = problemOf(err);
  const validation = p?.errors ? Object.values(p.errors).flat().join(' ') : '';
  return p?.detail || validation || p?.title || `Request failed (${err.status}).`;
}
