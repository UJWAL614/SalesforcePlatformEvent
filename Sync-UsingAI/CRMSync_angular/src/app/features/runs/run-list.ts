import { Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { SyncRun } from '../../models/api.models';
import { StatusBadge } from '../../shared/badges';

@Component({
  selector: 'app-run-list',
  imports: [DatePipe, RouterLink, StatusBadge],
  template: `
    <div class="page">
      <div class="page-head">
        <div><h1>Run history</h1><p>Every push and pull, newest first. Open a run to see failed records and retry them.</p></div>
        <button (click)="load()">Refresh</button>
      </div>
      <div class="card">
        <div class="row">
          <label class="field" style="min-width:140px">Direction
            <select [value]="direction()" (change)="direction.set($any($event.target).value); page.set(1); load()">
              <option value="">All</option><option>Push</option><option>Pull</option>
            </select>
          </label>
          <label class="field" style="min-width:160px">Status
            <select [value]="status()" (change)="status.set($any($event.target).value); page.set(1); load()">
              <option value="">All</option>
              @for (s of statuses; track s) { <option>{{ s }}</option> }
            </select>
          </label>
        </div>
        <div class="table-wrap" style="margin-top:12px">
          <table>
            <thead><tr><th>Started</th><th>Direction</th><th>Mode</th><th>Status</th><th>Read</th><th>OK</th><th>Failed</th><th>Skipped</th><th>By</th></tr></thead>
            <tbody>
              @for (r of runs(); track r.runId) {
                <tr class="clickable" (click)="open(r)">
                  <td><a [routerLink]="['/runs', r.runId]" (click)="$event.stopPropagation()">{{ r.startedAt | date: 'medium' }}</a></td>
                  <td>{{ r.direction }}</td><td>{{ r.mode }}</td>
                  <td><app-status-badge [status]="r.status" /></td>
                  <td>{{ r.rowsRead }}</td><td>{{ r.rowsSucceeded }}</td><td>{{ r.rowsFailed }}</td><td>{{ r.rowsSkipped }}</td>
                  <td>{{ r.requestedBy }}</td>
                </tr>
              } @empty {
                <tr><td colspan="9" class="empty">{{ loading() ? 'Loading…' : 'No runs match.' }}</td></tr>
              }
            </tbody>
          </table>
        </div>
        <div class="row end" style="margin-top:10px">
          <button (click)="go(-1)" [disabled]="page() === 1">‹ Previous</button>
          <span class="muted small">Page {{ page() }}</span>
          <button (click)="go(1)" [disabled]="runs().length < pageSize">Next ›</button>
        </div>
      </div>
    </div>
  `,
})
export class RunList implements OnInit {
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);
  protected readonly pageSize = 25;
  protected readonly statuses = ['Running', 'Succeeded', 'PartiallyFailed', 'Failed'];
  protected readonly runs = signal<SyncRun[]>([]);
  protected readonly loading = signal(true);
  protected readonly direction = signal('');
  protected readonly status = signal('');
  protected readonly page = signal(1);

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.loading.set(true);
    this.api.runs({ direction: this.direction(), status: this.status(), page: this.page(), pageSize: this.pageSize }).subscribe({
      next: (r) => { this.runs.set(r); this.loading.set(false); },
      error: () => this.loading.set(false),
    });
  }
  protected go(delta: number): void { this.page.update((p) => Math.max(1, p + delta)); this.load(); }
  protected open(r: SyncRun): void { this.router.navigate(['/runs', r.runId]); }
}
