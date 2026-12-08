import { Component, computed, input } from '@angular/core';
import { DatePipe } from '@angular/common';
import { SyncRun } from '../models/api.models';
import { StatusBadge } from './badges';

/** Progress bar and the read / succeeded / failed / skipped counters of one run. */
@Component({
  selector: 'app-run-progress',
  imports: [StatusBadge, DatePipe],
  template: `
    @let r = run();
    <div class="head">
      <app-status-badge [status]="r.status" />
      <span class="muted small">{{ r.direction }} · {{ r.mode }} · started {{ r.startedAt | date: 'medium' }}</span>
    </div>
    <div class="bar" role="progressbar" [attr.aria-valuenow]="done()" [attr.aria-valuemax]="r.rowsRead" aria-label="Run progress">
      <div class="seg ok" [style.width.%]="pct(r.rowsSucceeded)"></div>
      <div class="seg skip" [style.width.%]="pct(r.rowsSkipped)"></div>
      <div class="seg err" [style.width.%]="pct(r.rowsFailed)"></div>
    </div>
    <div class="counters">
      <div><b>{{ r.rowsRead }}</b><span>read</span></div>
      <div class="ok-t"><b>{{ r.rowsSucceeded }}</b><span>{{ r.mode === 'DryRun' ? 'would succeed' : 'succeeded' }}</span></div>
      <div class="err-t"><b>{{ r.rowsFailed }}</b><span>failed</span></div>
      <div><b>{{ r.rowsSkipped }}</b><span>skipped</span></div>
      @if (r.dryRun) {
        <div><b>{{ r.dryRun.wouldCreate ?? 0 }}</b><span>would create</span></div>
        <div><b>{{ r.dryRun.wouldUpdate ?? 0 }}</b><span>would update</span></div>
      }
    </div>
  `,
  styles: `
    .head { display: flex; gap: 10px; align-items: center; margin-bottom: 10px; }
    .bar { display: flex; height: 10px; border-radius: 999px; background: var(--surface-2); overflow: hidden; border: 1px solid var(--border); }
    .seg { transition: width .4s; }
    .seg.ok { background: var(--ok); } .seg.skip { background: var(--muted); } .seg.err { background: var(--err); }
    .counters { display: flex; gap: 28px; margin-top: 12px; flex-wrap: wrap; }
    .counters div { display: flex; flex-direction: column; }
    .counters b { font-size: 22px; font-variant-numeric: tabular-nums; }
    .counters span { color: var(--muted); font-size: 12px; }
    .ok-t b { color: var(--ok); } .err-t b { color: var(--err); }
  `,
})
export class RunProgress {
  readonly run = input.required<SyncRun>();
  protected readonly done = computed(() => {
    const r = this.run();
    return r.rowsSucceeded + r.rowsFailed + r.rowsSkipped;
  });
  protected pct(n: number): number {
    const total = this.run().rowsRead;
    return total > 0 ? Math.min(100, (n / total) * 100) : 0;
  }
}
