import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe, DecimalPipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ApiLimits, MappingHeader, SyncRun } from '../../models/api.models';
import { StatusBadge } from '../../shared/badges';

@Component({
  selector: 'app-dashboard',
  imports: [RouterLink, DatePipe, DecimalPipe, StatusBadge],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1>Dashboard</h1>
          <p>Approved mappings, the last 10 runs, failed rows and Salesforce API usage.</p>
        </div>
        <button (click)="load()" [disabled]="loading()">{{ loading() ? 'Refreshing…' : 'Refresh' }}</button>
      </div>

      @if (loadFailed()) {
        <div class="banner err">Could not load the dashboard. Check that the API is running, then refresh.</div>
      }

      <div class="grid cols-4">
        <div class="card">
          <div class="kpi-label">Approved mappings</div>
          <div class="kpi">{{ approved().length }}</div>
        </div>
        <div class="card">
          <div class="kpi-label">Failed rows (last 10 runs)</div>
          <div class="kpi" [style.color]="failedRows() > 0 ? 'var(--err)' : ''">{{ failedRows() }}</div>
        </div>
        <div class="card">
          <div class="kpi-label">Runs needing attention</div>
          <div class="kpi">{{ attention() }}</div>
        </div>
        <div class="card">
          <div class="kpi-label">Salesforce API usage</div>
          @if (limits()?.available) {
            <div class="kpi">{{ limits()!.percent | number: '1.0-0' }}%</div>
            <div class="meter" role="meter" aria-label="API usage" [attr.aria-valuenow]="limits()!.percent" aria-valuemin="0" aria-valuemax="100">
              <div [style.width.%]="limits()!.percent" [class.hot]="limits()!.percent >= 80"></div>
            </div>
            <div class="muted small">{{ limits()!.used }} of {{ limits()!.limit }} calls</div>
          } @else {
            <div class="muted">No reading yet. It appears after the first Salesforce call.</div>
          }
        </div>
      </div>

      <div class="grid cols-2" style="margin-top:16px">
        <section class="card">
          <h2>Approved mappings</h2>
          @for (m of approved(); track m.mappingId) {
            <div class="item">
              <a [routerLink]="['/mapping', m.mappingId]">{{ m.sourceTable }} → {{ m.targetObject }}</a>
              <span class="muted small">v{{ m.version }} · approved {{ m.approvedAt | date: 'medium' }} by {{ m.approvedBy }}</span>
            </div>
          } @empty {
            <div class="empty">No approved mapping yet. <a routerLink="/mapping">Open the Mapping studio</a>.</div>
          }
        </section>

        <section class="card">
          <h2>Last 10 runs</h2>
          <div class="table-wrap">
            <table>
              <thead><tr><th>Started</th><th>Direction</th><th>Status</th><th>OK</th><th>Failed</th></tr></thead>
              <tbody>
                @for (r of runs(); track r.runId) {
                  <tr class="clickable" (click)="open(r)">
                    <td><a [routerLink]="['/runs', r.runId]">{{ r.startedAt | date: 'short' }}</a></td>
                    <td>{{ r.direction }} · {{ r.mode }}</td>
                    <td><app-status-badge [status]="r.status" /></td>
                    <td>{{ r.rowsSucceeded }}</td>
                    <td>{{ r.rowsFailed }}</td>
                  </tr>
                } @empty {
                  <tr><td colspan="5" class="empty">No runs yet.</td></tr>
                }
              </tbody>
            </table>
          </div>
        </section>
      </div>
    </div>
  `,
  styles: `
    .item { display: flex; flex-direction: column; padding: 8px 0; border-bottom: 1px solid var(--border); }
    .item:last-child { border-bottom: 0; }
    .meter { height: 8px; border-radius: 999px; background: var(--surface-2); border: 1px solid var(--border); overflow: hidden; margin: 8px 0 4px; }
    .meter div { height: 100%; background: var(--ok); }
    .meter div.hot { background: var(--err); }
  `,
})
export class Dashboard implements OnInit {
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);
  protected readonly approved = signal<MappingHeader[]>([]);
  protected readonly runs = signal<SyncRun[]>([]);
  protected readonly limits = signal<ApiLimits | null>(null);
  protected readonly loading = signal(false);
  protected readonly loadFailed = signal(false);

  protected readonly failedRows = computed(() => this.runs().reduce((n, r) => n + r.rowsFailed, 0));
  protected readonly attention = computed(() => this.runs().filter((r) => r.status === 'Failed' || r.status === 'PartiallyFailed').length);

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadFailed.set(false);
    let pending = 3;
    const done = () => { if (--pending === 0) this.loading.set(false); };
    const fail = () => { this.loadFailed.set(true); done(); };

    this.api.listMappings({ status: 'Approved' }).subscribe({ next: (m) => { this.approved.set(m); done(); }, error: fail });
    this.api.runs({ pageSize: 10 }).subscribe({ next: (r) => { this.runs.set(r.slice(0, 10)); done(); }, error: fail });
    this.api.limits().subscribe({ next: (l) => { this.limits.set(l); done(); }, error: fail });
  }

  protected open(r: SyncRun): void {
    this.router.navigate(['/runs', r.runId]);
  }
}
