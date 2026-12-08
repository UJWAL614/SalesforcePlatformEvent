import { Component, computed, input } from '@angular/core';

/** Mapping or run status as a coloured pill. */
@Component({
  selector: 'app-status-badge',
  template: `<span class="pill" [class]="tone()">{{ status() }}</span>`,
  styles: `
    .pill { display: inline-block; padding: 2px 9px; border-radius: 999px; font-size: 12px; font-weight: 600; border: 1px solid; }
    .ok { background: var(--ok-bg); color: var(--ok); border-color: var(--ok); }
    .warn { background: var(--warn-bg); color: var(--warn); border-color: var(--warn); }
    .err { background: var(--err-bg); color: var(--err); border-color: var(--err); }
    .info { background: var(--info-bg); color: var(--info); border-color: var(--info); }
    .neutral { background: var(--surface-2); color: var(--muted); border-color: var(--border); }
  `,
})
export class StatusBadge {
  readonly status = input.required<string>();
  protected readonly tone = computed(() => {
    switch (this.status()) {
      case 'Approved': case 'Succeeded': case 'Completed': case 'Applied': case 'Accepted': return 'ok';
      case 'Validated': case 'Running': case 'New': return 'info';
      case 'Draft': case 'PartiallyFailed': case 'Changed': case 'Pending': case 'Edited': return 'warn';
      case 'Failed': case 'Rejected': return 'err';
      default: return 'neutral';
    }
  });
}

export const LOW_CONFIDENCE = 0.7;

/** Confidence from 0 to 1. Anything below 0.70 gets a warning badge (design doc, section 4). */
@Component({
  selector: 'app-confidence-badge',
  template: `
    <span class="conf" [class.low]="low()" [title]="low() ? 'Low confidence: please review' : 'Confidence'">
      @if (low()) { <span aria-hidden="true">⚠ </span><span class="sr">Low confidence </span> }
      {{ value().toFixed(2) }}
    </span>
  `,
  styles: `
    .conf { font-variant-numeric: tabular-nums; font-weight: 600; }
    .low { color: var(--warn); background: var(--warn-bg); padding: 2px 8px; border-radius: 999px; border: 1px solid var(--warn); }
    .sr { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
  `,
})
export class ConfidenceBadge {
  readonly value = input.required<number>();
  protected readonly low = computed(() => this.value() < LOW_CONFIDENCE);
}
