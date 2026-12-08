import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { ApiService } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import { MappingHeader, PushFilter, PushMode, PushPreviewResponse, SyncRun } from '../../models/api.models';
import { RecordTable } from '../../shared/record-table';
import { RunProgress } from '../../shared/run-progress';
import { pollRun } from '../../shared/run-poller';

@Component({
  selector: 'app-push',
  imports: [RouterLink, RecordTable, RunProgress],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1>Push to Salesforce</h1>
          <p>SQL Server → Salesforce (upsert on the External ID). Preview first, then a dry run, then push.</p>
        </div>
      </div>

      <section class="card">
        <h2>1. Choose</h2>
        <div class="row">
          <label class="field" style="min-width:300px">Mapping
            <select [value]="mappingId()" (change)="pick($any($event.target).value)">
              <option value="">Select a mapping…</option>
              @for (m of mappings(); track m.mappingId) {
                <option [value]="m.mappingId">{{ m.sourceTable }} → {{ m.targetObject }} · v{{ m.version }} · {{ m.status }}</option>
              }
            </select>
          </label>
          <label class="field">Active rows
            <select [value]="isActive()" (change)="isActive.set($any($event.target).value)">
              <option value="">All</option><option value="true">Only active</option><option value="false">Only inactive</option>
            </select>
          </label>
          <label class="field">Key from <input [value]="keyFrom()" (input)="keyFrom.set($any($event.target).value)" /></label>
          <label class="field">Key to <input [value]="keyTo()" (input)="keyTo.set($any($event.target).value)" /></label>
          <label class="field">Changed since (rowversion)
            <input class="mono" placeholder="0x00000000000007D1" [value]="changedSince()" (input)="changedSince.set($any($event.target).value)" />
          </label>
        </div>

        @if (mapping(); as m) {
          @if (m.status === 'Retired') {
            <div class="banner err" style="margin-top:12px">This mapping is Retired and cannot be used. <a routerLink="/mapping">Open the Mapping studio</a>.</div>
          } @else if (m.status !== 'Approved') {
            <div class="banner err" style="margin-top:12px" role="alert">
              This mapping is {{ m.status }}, not Approved. Preview and dry run are allowed, but Run is disabled until a reviewer approves it.
              <a [routerLink]="['/mapping', m.mappingId]">Open in the Mapping studio</a>.
            </div>
          }
        }
        @if (!filterValid()) {
          <div class="banner warn" style="margin-top:12px">Changed since must be a rowversion of 16 hex digits, for example 0x00000000000007D1.</div>
        }
      </section>

      <section class="card">
        <h2>2. Preview</h2>
        <div class="row">
          <button (click)="preview()" [disabled]="!canPreview() || previewing()">{{ previewing() ? 'Loading…' : 'Preview first 10' }}</button>
          <span class="muted small">Shows the payloads exactly as they would be sent. Nothing is written.</span>
        </div>
        @if (previewData(); as p) {
          @if (p.mappingIssues.length) {
            <div class="banner warn" style="margin-top:12px">
              @for (i of p.mappingIssues; track $index) { <div>{{ i.severity }}: {{ i.message }}</div> }
            </div>
          }
          @if (p.recordsWithErrors > 0) {
            <div class="banner warn" style="margin-top:12px">{{ p.recordsWithErrors }} of {{ p.records.length }} previewed records have errors and would not be sent.</div>
          }
          <div style="margin-top:12px"><app-record-table [records]="p.records" /></div>
        }
      </section>

      <section class="card">
        <h2>3. Dry run, then push</h2>
        <div class="row">
          <button (click)="start('DryRun')" [disabled]="!canPreview() || running()">Dry run</button>
          <button class="primary" (click)="start('Incremental')" [disabled]="!canRun()" [title]="runHint()">Run incremental</button>
          <button class="primary" (click)="start('Full')" [disabled]="!canRun()" [title]="runHint()">Run full</button>
          @if (!canRun() && runHint()) { <span class="muted small">{{ runHint() }}</span> }
        </div>
        <p class="muted small">A dry run reads, maps, hashes and validates the rows (including Apex) without writing, then reports what would be created or updated.</p>

        @if (run(); as r) {
          <div style="margin-top:14px">
            <app-run-progress [run]="r" />
            @if (r.status !== 'Running') {
              <p style="margin-top:12px"><a [routerLink]="['/runs', r.runId]">Open run details{{ r.rowsFailed ? ' and failed records' : '' }} →</a></p>
            }
          </div>
        }
      </section>
    </div>
  `,
})
export class Push implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toasts = inject(ToastService);
  private readonly destroyRef = inject(DestroyRef);
  private poll?: Subscription;

  protected readonly mappings = signal<MappingHeader[]>([]);
  protected readonly mappingId = signal('');
  protected readonly isActive = signal('');
  protected readonly keyFrom = signal('');
  protected readonly keyTo = signal('');
  protected readonly changedSince = signal('');
  protected readonly previewData = signal<PushPreviewResponse | null>(null);
  protected readonly previewing = signal(false);
  protected readonly run = signal<SyncRun | null>(null);

  protected readonly mapping = computed(() => this.mappings().find((m) => m.mappingId === this.mappingId()) ?? null);
  protected readonly running = computed(() => this.run()?.status === 'Running');
  protected readonly filterValid = computed(() => {
    const v = this.changedSince().trim();
    return v === '' || /^(0x)?[0-9a-fA-F]{16}$/.test(v);
  });
  protected readonly canPreview = computed(() => {
    const m = this.mapping();
    return !!m && m.status !== 'Draft' && m.status !== 'Retired' && this.filterValid();
  });
  protected readonly canRun = computed(() => this.mapping()?.status === 'Approved' && this.filterValid() && !this.running());
  protected readonly runHint = computed(() => {
    const m = this.mapping();
    if (!m) return 'Choose a mapping first.';
    if (m.status !== 'Approved') return 'Only an Approved mapping can run.';
    return '';
  });

  ngOnInit(): void {
    // Preview and dry run need Validated or Approved; Draft ones are listed too so the banner can explain why they are blocked.
    this.api.listMappings().subscribe((list) => {
      const usable = list.filter((m) => m.status !== 'Retired');
      this.mappings.set(usable);
      const approved = usable.find((m) => m.status === 'Approved');
      if (approved) this.pick(approved.mappingId);
    });
    this.destroyRef.onDestroy(() => this.poll?.unsubscribe());
  }

  protected pick(id: string): void {
    this.mappingId.set(id);
    this.previewData.set(null);
  }

  private filter(): PushFilter | null {
    const f: PushFilter = {
      isActive: this.isActive() === '' ? null : this.isActive() === 'true',
      keyFrom: this.keyFrom().trim() || null,
      keyTo: this.keyTo().trim() || null,
      changedSince: this.changedSince().trim() || null,
    };
    return f.isActive === null && !f.keyFrom && !f.keyTo && !f.changedSince ? null : f;
  }

  protected preview(): void {
    this.previewing.set(true);
    this.api.pushPreview(this.mappingId(), this.filter(), 10).subscribe({
      next: (p) => { this.previewData.set(p); this.previewing.set(false); },
      error: () => this.previewing.set(false),
    });
  }

  protected start(mode: PushMode): void {
    if (mode !== 'DryRun') {
      const what = mode === 'Full' ? 'every matching row' : 'rows changed since the last run';
      if (!window.confirm(`Push ${what} to Salesforce now? This writes to Salesforce.`)) return;
    }
    this.api.push(this.mappingId(), mode, this.filter()).subscribe((started) => {
      this.toasts.info(mode === 'DryRun' ? 'Dry run started.' : 'Push started.');
      this.poll?.unsubscribe();
      this.poll = pollRun(this.api, started.runId).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (d) => this.run.set(d.run),
        complete: () => {
          const r = this.run();
          if (r && r.status !== 'Running') {
            if (r.status === 'Failed') this.toasts.error('The run failed. Open the run details for the reason.');
            else if (r.status === 'PartiallyFailed') this.toasts.error(`${r.rowsFailed} record(s) failed. Open the run to retry them.`);
            else this.toasts.success(mode === 'DryRun' ? 'Dry run finished. Nothing was written.' : 'Push finished.');
          }
        },
      });
    });
  }
}
