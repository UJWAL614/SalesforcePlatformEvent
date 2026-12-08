import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { of } from 'rxjs';
import { describe, expect, it, vi } from 'vitest';
import { ConfidenceBadge } from './badges';
import { pollRun } from './run-poller';
import { correlationIdOf, describeError } from '../core/error.interceptor';
import { ApiService } from '../core/api.service';
import { RunDetails } from '../models/api.models';

describe('ConfidenceBadge', () => {
  function render(value: number): HTMLElement {
    const f = TestBed.createComponent(ConfidenceBadge);
    f.componentRef.setInput('value', value);
    f.detectChanges();
    return f.nativeElement as HTMLElement;
  }
  it('warns below 0.70', () => expect(render(0.62).querySelector('.low')).not.toBeNull());
  it('does not warn at 0.70 or above', () => {
    expect(render(0.7).querySelector('.low')).toBeNull();
    expect(render(0.97).textContent).toContain('0.97');
  });
});

describe('error helpers', () => {
  it('prefers problem-details detail and reads the correlation id from the body', () => {
    const e = new HttpErrorResponse({ status: 400, error: { title: 'Bad', detail: 'Instruction contains an email.', correlationId: 'abc' } });
    expect(describeError(e)).toBe('Instruction contains an email.');
    expect(correlationIdOf(e)).toBe('abc');
  });
  it('falls back to the X-Correlation-Id header', () => {
    const e = new HttpErrorResponse({ status: 500, headers: new HttpHeaders({ 'X-Correlation-Id': 'hdr' }) });
    expect(correlationIdOf(e)).toBe('hdr');
  });
  it('explains an unreachable API', () => {
    expect(describeError(new HttpErrorResponse({ status: 0 }))).toContain('unreachable');
  });
});

describe('pollRun', () => {
  const run = (status: string) => ({ run: { status }, errors: [] }) as unknown as RunDetails;

  it('polls until the run stops Running, then completes', async () => {
    vi.useFakeTimers();
    const statuses = ['Running', 'Running', 'Succeeded'];
    let call = 0;
    const api = { run: () => of(run(statuses[call++])) } as unknown as ApiService;
    const seen: string[] = [];
    let completed = false;
    pollRun(api, 'id', 2000).subscribe({ next: (d) => seen.push(d.run.status), complete: () => (completed = true) });
    await vi.advanceTimersByTimeAsync(10000);
    expect(seen).toEqual(['Running', 'Running', 'Succeeded']);
    expect(completed).toBe(true);
    expect(call).toBe(3); // no calls after the terminal status
    vi.useRealTimers();
  });
});
