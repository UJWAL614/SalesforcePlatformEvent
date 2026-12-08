import { Component, DestroyRef, computed, effect, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { correlationIdOf, describeError } from '../../core/error.interceptor';
import { ToastService } from '../../core/toast.service';
import { RunDetails, SyncError } from '../../models/api.models';
import { StatusBadge } from '../../shared/badges';
import { RunProgress } from '../../shared/run-progress';
import { pollRun } from '../../shared/run-poller';

@Component({
  selector: 'app-run-detail',
  imports: [RouterLink, DatePipe, StatusBadge, RunProgress],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1>Run detail</h1>
          <p class="mono">{{ id() }}</p>
        </div>
        <a routerLink="/runs">← Run history</a>
      </div>

      @if (details(); as d) {
        <section class="card">
          <app-run-progress [run]="d.run" />
          <p class="muted small" style="margin-top:12px">
            Requested by {{ d.run.requestedBy }} ({{ d.run.triggeredBy }})
            @if (d.run.endedAt) { · ended {{ d.run.endedAt | date: 'medium' }} }
            · mapping <a [routerLink]="['/mapping', d.run.mappingId]">{{ d.run.mappingId.slice(0, 8) }}…</a>
          </p>
          @if (d.run.status === 'Failed') {
            <div class="banner err">The run failed. If the daily Salesforce API limit was hit, wait for the limit to reset before trying again.</div>
          }
        </section>

        <section class="card">
          <div class="row">
            <h2 style="margin:0">Failed records <span class="muted small">({{ d.errors.length }}{{ d.errors.length >= 200 ? '+, first 200 shown' : '' }})</span></h2>
            <span class="spacer"></span>
            <button (click)="retryAll()" [disabled]="retrying() || retryable().length === 0">
              {{ retrying() ? 'Retrying…' : 'Retry all (' + retryable().length + ')' }}
            </button>
          </div>

          @if (retryUnavailable()) {
            <div class="banner info" style="margin-top:12px">Retry is not available on this API yet (POST /sync/errors/&#123;id&#125;/retry is not implemented).</div>
          }

          <div class="table-wrap" style="margin-top:10px">
            <table>
              <thead><tr><th>Source key</th><th>Error</th><th>Retries</th><th>Next retry</th><th>Status</th><th></th></tr></thead>
              <tbody>
                @for (e of d.errors; track e.errorId) {
                  <tr>
                    <td class="mono">{{ e.sourceKey }}</td>
                    <td>
                      <b class="mono">{{ e.errorCode }}</b>
                      <div class="small">{{ e.errorMessage }}</div>
                      @if (e.payloadJson) {
                        <details><summary class="small muted">Payload</summary><pre class="payload">{{ pretty(e.payloadJson) }}</pre></details>
                      }
                    </td>
                    <td>{{ e.retryCount }}</td>
                    <td>{{ e.nextRetryAt ? (e.nextRetryAt | date: 'short') : '—' }}</td>
                    <td><app-status-badge [status]="e.status" /></td>
                    <td><button class="small" (click)="retryOne(e)" [disabled]="retrying() || !canRetry(e)">Retry</button></td>
                  </tr>
                } @empty {
                  <tr><td colspan="6" class="empty">No failed records.</td></tr>
                }
              </tbody>
            </table>
          </div>
        </section>
      } @else {
        <div class="empty">{{ loading() ? 'Loading run…' : 'Run not found.' }}</div>
      }
    </div>
  `,
  styles: `.payload { margin: 6px 0 0; padding: 8px; background: var(--surface-2); border-radius: 6px; max-width: 520px; overflow: auto; font: 12px var(--mono); }`,
})
export class RunDetail {
  private readonly api = inject(ApiService);
  private readonly toasts = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private poll?: Subscription;

  readonly id = input.required<string>();
  protected readonly details = signal<RunDetails | null>(null);
  protected readonly loading = signal(true);
  protected readonly retrying = signal(false);
  protected readonly retryUnavailable = signal(false);

  /** Errors that a retry can still help with. */
  protected readonly retryable = computed(() => (this.details()?.errors ?? []).filter((e) => this.canRetry(e)));

  constructor() {
    effect(() => this.watch(this.id()));
    this.destroyRef.onDestroy(() => this.poll?.unsubscribe());
  }

  private watch(id: string): void {
    this.poll?.unsubscribe();
    this.loading.set(true);
    // Polls every 2 seconds while the run is Running; a finished run is read once.
    this.poll = pollRun(this.api, id).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (d) => { this.details.set(d); this.loading.set(false); },
    });
  }

  protected canRetry(e: SyncError): boolean {
    return e.status !== 'Resolved' && e.status !== 'Succeeded' && e.status !== 'Abandoned';
  }
  protected pretty(json: string): string {
    try { return JSON.stringify(JSON.parse(json), null, 2); } catch { return json; }
  }

  protected retryOne(e: SyncError): void { this.retry([e]); }
  protected retryAll(): void { this.retry(this.retryable()); }

  private retry(errors: SyncError[]): void {
    if (errors.length === 0) return;
    this.retrying.set(true);
    let pending = errors.length;
    let ok = 0;
    const finish = () => {
      if (--pending > 0) return;
      this.retrying.set(false);
      if (ok > 0) {
        this.toasts.success(`Retry requested for ${ok} record(s).`);
        this.watch(this.id());
      }
    };
    for (const e of errors) {
      this.api.retryError(e.errorId).subscribe({
        next: () => { ok++; finish(); },
        error: (err: HttpErrorResponse) => {
          if (err.status === 404 || err.status === 405) this.retryUnavailable.set(true);
          else this.toasts.error(describeError(err), correlationIdOf(err));
          finish();
        },
      });
    }
  }
}
