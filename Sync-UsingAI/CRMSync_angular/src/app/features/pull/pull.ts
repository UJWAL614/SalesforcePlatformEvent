import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { correlationIdOf, describeError } from '../../core/error.interceptor';
import { ToastService } from '../../core/toast.service';
import { MappingHeader, StagingRecord, SyncRun } from '../../models/api.models';
import { StatusBadge } from '../../shared/badges';
import { RunProgress } from '../../shared/run-progress';
import { pollRun } from '../../shared/run-poller';

/**
 * Pull: Salesforce → SQL Server, via staging and a human review (design doc, sections 6 and 10).
 * The backend does not expose the pull endpoints yet, so every call here is silent on 404/405
 * and the screen shows one banner instead.
 */
@Component({
  selector: 'app-pull',
  imports: [RouterLink, StatusBadge, RunProgress],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1>Pull from Salesforce</h1>
          <p>Salesforce → staging → review → apply to SQL Server. Nothing reaches the business table until you apply it.</p>
        </div>
      </div>

      @if (unavailable()) {
        <div class="banner info" role="status">
          The pull endpoints are not available on this API yet (<code>/sync/pull</code>, <code>/sync/pull/preview</code>, <code>/sync/pull/&#123;runId&#125;/staging</code>, <code>/sync/pull/&#123;runId&#125;/apply</code>).
          This screen is ready and will work once they are added.
        </div>
      }

      <section class="card">
        <h2>1. Choose</h2>
        <div class="row">
          <label class="field" style="min-width:300px">Approved mapping
            <select [value]="mappingId()" (change)="pick($any($event.target).value)">
              <option value="">Select a mapping…</option>
              @for (m of mappings(); track m.mappingId) { <option [value]="m.mappingId">{{ m.sourceTable }} ← {{ m.targetObject }} · v{{ m.version }}</option> }
            </select>
          </label>
          <label class="field">Modified since
            <input type="datetime-local" [value]="modifiedSince()" (input)="modifiedSince.set($any($event.target).value)" />
          </label>
        </div>
        @if (mappings().length === 0) {
          <div class="banner err" style="margin-top:12px">No Approved mapping. Pull needs one. <a routerLink="/mapping">Open the Mapping studio</a>.</div>
        }
        @if (hasConcat()) {
          <div class="banner warn" style="margin-top:12px">This mapping uses Concat rules, which cannot be reversed exactly. Review those columns carefully.</div>
        }
      </section>

      <section class="card">
        <h2>2. Preview and pull</h2>
        <div class="row">
          <button (click)="preview()" [disabled]="!mappingId() || busy()">Preview first 10</button>
          <button class="primary" (click)="pull()" [disabled]="!mappingId() || busy() || running()">Pull into staging</button>
        </div>
        @if (previewRows().length) {
          <div class="table-wrap" style="margin-top:12px"><table>
            <thead><tr>@for (c of previewCols(); track c) { <th>{{ c }}</th> }</tr></thead>
            <tbody>@for (r of previewRows(); track $index) { <tr>@for (c of previewCols(); track c) { <td>{{ show(r[c]) }}</td> }</tr> }</tbody>
          </table></div>
        }
        @if (run(); as r) { <div style="margin-top:14px"><app-run-progress [run]="r" /></div> }
      </section>

      @if (staged().length) {
        <section class="card">
          <div class="row">
            <h2 style="margin:0">3. Review staged rows</h2>
            <span class="spacer"></span>
            <span class="muted small">{{ selected().size }} selected</span>
            <button (click)="selectChanged()">Select New and Changed</button>
            <button class="primary" (click)="apply()" [disabled]="selected().size === 0 || busy()">Apply selected</button>
          </div>
          <div class="table-wrap" style="margin-top:10px"><table>
            <thead><tr><th></th><th>Key</th><th>Tag</th><th>Old → new</th><th>Review</th></tr></thead>
            <tbody>
              @for (s of staged(); track s.stagingId) {
                <tr>
                  <td><input type="checkbox" [checked]="selected().has(s.stagingId)" [disabled]="s.changeTag === 'Unchanged' || s.needsRepull" (change)="toggle(s.stagingId)" [attr.aria-label]="'Select row ' + s.sourceKey" /></td>
                  <td class="mono">{{ s.sourceKey ?? '(new)' }}</td>
                  <td><app-status-badge [status]="s.changeTag" /> @if (s.needsRepull) { <span class="small" style="color:var(--warn)">re-pull</span> }</td>
                  <td>
                    @for (k of keys(s); track k) {
                      <div class="small"><b>{{ k }}</b>: @if (s.oldValues) { <s class="muted">{{ show(s.oldValues[k]) }}</s> → } {{ show(s.newValues[k]) }}</div>
                    }
                  </td>
                  <td><app-status-badge [status]="s.reviewStatus" /></td>
                </tr>
              }
            </tbody>
          </table></div>
          <p class="muted small">Apply refuses any row whose source row changed since the pull. Those rows show a “re-pull” tag.</p>
        </section>
      }
    </div>
  `,
})
export class Pull implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toasts = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private poll?: Subscription;

  protected readonly mappings = signal<MappingHeader[]>([]);
  protected readonly mappingId = signal('');
  protected readonly modifiedSince = signal('');
  protected readonly unavailable = signal(false);
  protected readonly busy = signal(false);
  protected readonly previewRows = signal<Record<string, unknown>[]>([]);
  protected readonly run = signal<SyncRun | null>(null);
  protected readonly staged = signal<StagingRecord[]>([]);
  protected readonly selected = signal<Set<number>>(new Set());

  protected readonly running = computed(() => this.run()?.status === 'Running');
  protected readonly previewCols = computed(() => [...new Set(this.previewRows().flatMap((r) => Object.keys(r)))]);
  protected readonly hasConcat = signal(false);

  ngOnInit(): void {
    this.api.listMappings({ status: 'Approved' }).subscribe((m) => {
      this.mappings.set(m);
      if (m[0]) this.pick(m[0].mappingId);
    });
    this.destroyRef.onDestroy(() => this.poll?.unsubscribe());
  }

  protected pick(id: string): void {
    this.mappingId.set(id);
    this.hasConcat.set(false);
    if (!id) return;
    this.api.getMapping(id).subscribe((m) => {
      if (this.mappingId() === id) this.hasConcat.set(m.rules.some((r) => r.rule.transform.type === 'Concat'));
    });
  }

  private since(): string | null {
    const v = this.modifiedSince();
    return v ? new Date(v).toISOString() : null;
  }
  private fail(err: HttpErrorResponse): void {
    this.busy.set(false);
    if (err.status === 404 || err.status === 405) this.unavailable.set(true);
    else this.toasts.error(describeError(err), correlationIdOf(err));
  }

  protected preview(): void {
    this.busy.set(true);
    this.api.pullPreview({ mappingId: this.mappingId(), modifiedSince: this.since(), limit: 10 }).subscribe({
      next: (p) => { this.busy.set(false); this.previewRows.set(p.records); },
      error: (e) => this.fail(e),
    });
  }

  protected pull(): void {
    this.busy.set(true);
    this.api.pull({ mappingId: this.mappingId(), modifiedSince: this.since() }).subscribe({
      next: (s) => {
        this.busy.set(false);
        this.toasts.info('Pull started.');
        this.poll?.unsubscribe();
        this.poll = pollRun(this.api, s.runId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
          next: (d) => this.run.set(d.run),
          complete: () => this.loadStaging(s.runId),
        });
      },
      error: (e) => this.fail(e),
    });
  }

  private loadStaging(runId: string): void {
    this.api.staging(runId).subscribe({ next: (rows) => { this.staged.set(rows); this.selected.set(new Set()); }, error: (e) => this.fail(e) });
  }

  protected toggle(id: number): void {
    this.selected.update((s) => { const n = new Set(s); n.has(id) ? n.delete(id) : n.add(id); return n; });
  }
  protected selectChanged(): void {
    this.selected.set(new Set(this.staged().filter((s) => s.changeTag !== 'Unchanged' && !s.needsRepull).map((s) => s.stagingId)));
  }

  protected apply(): void {
    const runId = this.run()?.runId;
    if (!runId || !window.confirm(`Apply ${this.selected().size} row(s) to the SQL Server table? This changes your business data.`)) return;
    this.busy.set(true);
    this.api.applyPull(runId, [...this.selected()]).subscribe({
      next: () => { this.busy.set(false); this.toasts.success('Applied.'); this.loadStaging(runId); },
      error: (e) => this.fail(e),
    });
  }

  protected keys(s: StagingRecord): string[] { return Object.keys(s.newValues); }
  protected show(v: unknown): string { return v === null || v === undefined ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v); }
}
