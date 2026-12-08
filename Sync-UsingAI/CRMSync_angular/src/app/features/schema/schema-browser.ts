import { Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { SchemaObject } from '../../models/api.models';

@Component({
  selector: 'app-schema-browser',
  imports: [RouterLink],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1>Schema browser</h1>
          <p>Pick a source table and a Salesforce object, then compare columns and fields side by side.</p>
        </div>
        <a class="btn" [routerLink]="['/mapping']" [queryParams]="{ source: table(), target: object() }">Create a mapping from this pair →</a>
      </div>

      <div class="card row">
        <label class="field">Source table
          <select [value]="table()" (change)="pickTable($any($event.target).value)">
            @for (t of tables(); track t) { <option [value]="t">{{ t }}</option> }
          </select>
        </label>
        <label class="field">Salesforce object
          <select [value]="object()" (change)="pickObject($any($event.target).value)">
            @for (o of objects(); track o) { <option [value]="o">{{ o }}</option> }
          </select>
        </label>
      </div>

      <div class="grid cols-2" style="margin-top:16px">
        <section class="card">
          <h2>{{ table() || 'Source' }} <span class="muted small">SQL Server</span></h2>
          @if (srcLoading()) { <div class="empty">Loading columns…</div> }
          @else if (src(); as s) {
            <div class="table-wrap">
              <table>
                <thead><tr><th>Column</th><th>Type</th><th>Len</th><th>Null</th></tr></thead>
                <tbody>
                  @for (f of s.fields; track f.name) {
                    <tr>
                      <td>{{ f.name }} @if (f.isPrimaryKey) { <span class="tag">PK</span> }</td>
                      <td class="mono">{{ f.dataType }}</td>
                      <td>{{ f.length ?? '' }}</td>
                      <td>{{ f.nullable ? 'yes' : 'no' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          } @else { <div class="empty">Choose a table.</div> }
        </section>

        <section class="card">
          <h2>{{ object() || 'Target' }} <span class="muted small">Salesforce</span></h2>
          @if (sfLoading()) { <div class="empty">Loading fields…</div> }
          @else if (sf(); as s) {
            <div class="table-wrap">
              <table>
                <thead><tr><th>Field</th><th>Type</th><th>Req</th><th>Write</th></tr></thead>
                <tbody>
                  @for (f of s.fields; track f.name) {
                    <tr>
                      <td>
                        {{ f.name }}
                        @if (f.isExternalId) { <span class="tag">External ID</span> }
                        <div class="muted small">{{ f.label }}</div>
                        @if (f.picklistValues.length) { <div class="muted small">{{ f.picklistValues.slice(0, 6).join(', ') }}{{ f.picklistValues.length > 6 ? '…' : '' }}</div> }
                      </td>
                      <td class="mono">{{ f.dataType }}{{ f.length ? '(' + f.length + ')' : '' }}</td>
                      <td>{{ f.required ? 'yes' : '' }}</td>
                      <td>{{ f.createable ? 'C' : '' }}{{ f.updateable ? 'U' : '' }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          } @else { <div class="empty">Choose an object.</div> }
        </section>
      </div>
    </div>
  `,
  styles: `
    .btn { display: inline-block; padding: 7px 14px; border-radius: 6px; background: var(--primary); color: var(--primary-contrast); }
    .btn:hover { text-decoration: none; filter: brightness(1.08); }
    .tag { font-size: 11px; padding: 1px 6px; border-radius: 4px; background: var(--info-bg); color: var(--info); margin-left: 4px; }
  `,
})
export class SchemaBrowser implements OnInit {
  private readonly api = inject(ApiService);
  protected readonly tables = signal<string[]>([]);
  protected readonly objects = signal<string[]>([]);
  protected readonly table = signal('');
  protected readonly object = signal('');
  protected readonly src = signal<SchemaObject | null>(null);
  protected readonly sf = signal<SchemaObject | null>(null);
  protected readonly srcLoading = signal(false);
  protected readonly sfLoading = signal(false);

  ngOnInit(): void {
    this.api.sources().subscribe((s) => {
      this.tables.set(s.sourceTables);
      this.objects.set(s.targetObjects);
      if (s.sourceTables[0]) this.pickTable(s.sourceTables[0]);
      if (s.targetObjects[0]) this.pickObject(s.targetObjects[0]);
    });
  }

  protected pickTable(t: string): void {
    this.table.set(t);
    this.src.set(null);
    this.srcLoading.set(true);
    this.api.sourceSchema(t).subscribe({
      next: (s) => { if (this.table() === t) { this.src.set(s); this.srcLoading.set(false); } },
      error: () => this.srcLoading.set(false),
    });
  }

  protected pickObject(o: string): void {
    this.object.set(o);
    this.sf.set(null);
    this.sfLoading.set(true);
    this.api.salesforceSchema(o).subscribe({
      next: (s) => { if (this.object() === o) { this.sf.set(s); this.sfLoading.set(false); } },
      error: () => this.sfLoading.set(false),
    });
  }
}
