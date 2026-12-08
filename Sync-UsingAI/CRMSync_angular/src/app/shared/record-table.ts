import { Component, computed, input } from '@angular/core';
import { PreviewRecord } from '../models/api.models';

/** The first mapped records as a table of target-field values, exactly as they would be sent. */
@Component({
  selector: 'app-record-table',
  template: `
    <div class="table-wrap">
      <table>
        <thead>
          <tr>
            <th>Source key</th>
            @for (c of columns(); track c) { <th>{{ c }}</th> }
            <th>Issues</th>
          </tr>
        </thead>
        <tbody>
          @for (r of records(); track r.sourceKey) {
            <tr [class.bad]="hasError(r)">
              <td class="mono">{{ r.sourceKey }}</td>
              @for (c of columns(); track c) { <td>{{ show(r.payload[c]) }}</td> }
              <td>
                @for (i of r.issues; track $index) {
                  <div class="issue" [class.e]="i.severity === 'Error'" [title]="i.code">{{ i.severity === 'Error' ? '✖' : '⚠' }} {{ i.message }}</div>
                } @empty { <span class="muted">—</span> }
              </td>
            </tr>
          } @empty {
            <tr><td [attr.colspan]="columns().length + 2" class="empty">No matching rows.</td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
  styles: `
    tr.bad td { background: var(--err-bg); }
    .issue { font-size: 12px; color: var(--warn); }
    .issue.e { color: var(--err); }
  `,
})
export class RecordTable {
  readonly records = input.required<PreviewRecord[]>();
  protected readonly columns = computed(() => {
    const seen = new Set<string>();
    for (const r of this.records()) for (const k of Object.keys(r.payload)) seen.add(k);
    return [...seen];
  });
  protected hasError(r: PreviewRecord): boolean {
    return r.issues.some((i) => i.severity === 'Error');
  }
  protected show(v: unknown): string {
    if (v === null || v === undefined) return '';
    return typeof v === 'object' ? JSON.stringify(v) : String(v);
  }
}
