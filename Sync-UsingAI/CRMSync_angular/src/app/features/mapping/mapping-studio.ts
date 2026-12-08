import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../../core/api.service';
import { ToastService } from '../../core/toast.service';
import {
  MappingResponse, PromptHistoryItem, SchemaField, StoredRule, TRANSFORM_TYPES, TransformSpec, TransformType,
} from '../../models/api.models';
import { ConfidenceBadge, StatusBadge } from '../../shared/badges';

interface EditState {
  ruleId: number;
  targetField: string;
  type: TransformType;
  mapText: string; // one "A=Customer" pair per line
  value: string;
  separator: string;
}

@Component({
  selector: 'app-mapping-studio',
  imports: [RouterLink, DatePipe, NgTemplateOutlet, StatusBadge, ConfidenceBadge],
  template: `
    <div class="page">
      @if (!mapping()) {
        <div class="empty">{{ loading() ? 'Loading mapping…' : 'Mapping not found.' }}</div>
      } @else {
        @let m = mapping()!;
        <div class="page-head">
          <div>
            <h1>{{ m.header.sourceTable }} → {{ m.header.targetObject }}</h1>
            <p>
              Version {{ m.header.version }} <app-status-badge [status]="m.header.status" />
              · {{ m.header.generatedBy }}@if (m.header.llmModel) { ({{ m.header.llmModel }}) }
              · External ID <code>{{ m.header.externalIdField }}</code>
            </p>
          </div>
          <a routerLink="/mapping">← All mappings</a>
        </div>

        @if (readOnly()) {
          <div class="banner info">
            This version is {{ m.header.status }}, so its rules are locked. Use Refine to create a new draft version.
          </div>
        }

        <div class="studio">
          <!-- Instruction panel -->
          <section class="card side">
            <h2>Instruction</h2>
            <textarea maxlength="1000" [value]="instruction()" (input)="instruction.set($any($event.target).value)"
              placeholder="For example: Also map City to BillingCity"></textarea>
            <div class="small muted">{{ instruction().length }} / 1000. No emails, phone numbers or real data.</div>
            <div class="row" style="margin-top:10px">
              <button class="primary" (click)="refine()" [disabled]="busy() || !instruction().trim()">
                {{ busy() === 'refine' ? 'Refining…' : 'Refine' }}
              </button>
            </div>
            <p class="small muted">Refine sends this mapping plus your instruction and saves the result as the next draft version. Changed rules are highlighted.</p>

            <h3 style="margin-top:18px">Prompt history</h3>
            <ol class="timeline">
              @for (p of prompts(); track p.mappingId) {
                <li>
                  <a [routerLink]="['/mapping', p.mappingId]" [class.current]="p.mappingId === m.header.mappingId">
                    v{{ p.version }} {{ p.kind === 'Refine' ? 'refined' : 'generated' }}
                  </a>
                  @if (p.instruction) { <div class="small">“{{ p.instruction }}”</div> }
                  <div class="small muted">{{ p.createdBy }} · {{ p.createdAt | date: 'short' }}</div>
                </li>
              } @empty { <li class="muted small">No instruction typed for this mapping.</li> }
            </ol>
          </section>

          <!-- Rule grid -->
          <section class="card main">
            <div class="row">
              <h2 style="margin:0">Rules <span class="muted small">(lowest confidence first)</span></h2>
              <span class="spacer"></span>
              <span class="muted small">{{ lowCount() }} below 0.70</span>
            </div>

            <div class="table-wrap" style="margin-top:10px">
              <table>
                <thead>
                  <tr><th>Source column</th><th>Target field</th><th>Transform</th><th>Conf.</th><th>Review</th><th>Actions</th></tr>
                </thead>
                <tbody>
                  @for (r of sortedRules(); track r.ruleId) {
                    @if (edit(); as e) {
                      @if (e.ruleId === r.ruleId) {
                        <tr class="editing">
                          <td>{{ r.rule.sourceColumn }}</td>
                          <td>
                            <select [value]="e.targetField" (change)="patchEdit({ targetField: $any($event.target).value })" aria-label="Target field">
                              @for (f of targetOptions(r); track f.name) { <option [value]="f.name">{{ f.name }} — {{ f.label }}</option> }
                            </select>
                          </td>
                          <td colspan="3">
                            <select [value]="e.type" (change)="patchEdit({ type: $any($event.target).value })" aria-label="Transform">
                              @for (t of transformTypes; track t) { <option [value]="t">{{ t }}</option> }
                            </select>
                            @if (e.type === 'PicklistMap') {
                              <textarea style="margin-top:6px;min-height:70px" [value]="e.mapText" (input)="patchEdit({ mapText: $any($event.target).value })"
                                placeholder="One pair per line, e.g. A=Customer"></textarea>
                            }
                            @if (e.type === 'Default') {
                              <input style="margin-top:6px;width:100%" [value]="e.value" (input)="patchEdit({ value: $any($event.target).value })" placeholder="Default value" />
                            }
                            @if (e.type === 'Concat') {
                              <input style="margin-top:6px;width:100%" [value]="e.separator" (input)="patchEdit({ separator: $any($event.target).value })" placeholder="Separator (a space is fine)" />
                            }
                          </td>
                          <td>
                            <button class="small primary" (click)="saveEdit()" [disabled]="busy() === 'rule'">Save</button>
                            <button class="small" (click)="edit.set(null)">Cancel</button>
                          </td>
                        </tr>
                      } @else { <ng-container *ngTemplateOutlet="plain; context: { r: r }" /> }
                    } @else {
                      <ng-container *ngTemplateOutlet="plain; context: { r: r }" />
                    }
                  } @empty {
                    <tr><td colspan="6" class="empty">No rules.</td></tr>
                  }
                </tbody>
              </table>
            </div>

            @if (m.unmappedColumns.length) {
              <p class="small" style="margin-top:12px"><b>Unmapped columns:</b> <span class="mono">{{ m.unmappedColumns.join(', ') }}</span></p>
            }
          </section>
        </div>

        <!-- Validation and approve bar -->
        <section class="card bar" [class.bad]="m.validation.errorCount > 0">
          <div class="row">
            <b>Validation: {{ m.validation.errorCount }} {{ m.validation.errorCount === 1 ? 'error' : 'errors' }},
              {{ m.validation.warningCount }} {{ m.validation.warningCount === 1 ? 'warning' : 'warnings' }}</b>
            <span class="spacer"></span>
            <button (click)="validate()" [disabled]="busy() !== '' || readOnly()">{{ busy() === 'validate' ? 'Validating…' : 'Validate' }}</button>
            <button class="primary" (click)="approve()" [disabled]="!canApprove()"
              [title]="approveHint()">{{ busy() === 'approve' ? 'Approving…' : 'Approve' }}</button>
          </div>
          @if (!canApprove() && approveHint()) { <div class="small muted" style="margin-top:6px">{{ approveHint() }}</div> }
          @if (m.validation.issues.length) {
            <ul class="issues">
              @for (i of m.validation.issues; track $index) {
                <li [class.e]="i.severity === 'Error'">
                  <b>{{ i.severity === 'Error' ? '✖ Error' : '⚠ Warning' }}</b> {{ i.message }}
                  @if (i.sourceColumn || i.targetField) { <span class="muted small mono">({{ i.sourceColumn }}{{ i.targetField ? ' → ' + i.targetField : '' }})</span> }
                </li>
              }
            </ul>
          }
        </section>

        <ng-template #plain let-r="r">
          <tr [class.changed]="isChanged(r)" [class.rejected]="r.reviewStatus === 'Rejected'">
            <td>
              {{ r.rule.sourceColumn }}
              @if (r.rule.reason) { <div class="small muted">{{ r.rule.reason }}</div> }
            </td>
            <td>@if (r.rule.targetField) { {{ r.rule.targetField }} } @else { <span class="muted">(unmapped)</span> }</td>
            <td>
              {{ r.rule.transform.type }}
              @if (r.rule.transform.map) { <div class="small mono">{{ mapSummary(r.rule.transform) }}</div> }
              @if (r.rule.transform.value) { <div class="small mono">= {{ r.rule.transform.value }}</div> }
              @if (r.rule.transform.separator !== null && r.rule.transform.separator !== undefined) { <div class="small mono">sep “{{ r.rule.transform.separator }}”</div> }
            </td>
            <td><app-confidence-badge [value]="r.rule.confidence" /></td>
            <td>
              <app-status-badge [status]="r.reviewStatus" />
              @if (isChanged(r)) { <span class="small chg">changed</span> }
            </td>
            <td class="actions">
              <button class="small" (click)="accept(r)" [disabled]="readOnly() || busy() !== '' || r.reviewStatus === 'Accepted'">Accept</button>
              <button class="small" (click)="startEdit(r)" [disabled]="readOnly() || busy() !== ''">Edit</button>
              <button class="small danger" (click)="reject(r)" [disabled]="readOnly() || busy() !== '' || r.reviewStatus === 'Rejected'">Reject</button>
            </td>
          </tr>
        </ng-template>
      }
    </div>
  `,
  styles: `
    .studio { display: grid; grid-template-columns: 320px minmax(0, 1fr); gap: 16px; align-items: start; }
    @media (max-width: 960px) { .studio { grid-template-columns: 1fr; } }
    .card + .card { margin-top: 0; }
    .bar { margin-top: 16px; position: sticky; bottom: 8px; box-shadow: 0 -2px 12px rgba(0,0,0,.12); }
    .bar.bad { border-color: var(--err); }
    .timeline { list-style: none; margin: 0; padding: 0 0 0 12px; border-left: 2px solid var(--border); }
    .timeline li { margin: 0 0 10px; padding-left: 8px; }
    .timeline a.current { font-weight: 700; }
    .issues { margin: 10px 0 0; padding-left: 18px; }
    .issues li { margin: 4px 0; color: var(--warn); }
    .issues li.e { color: var(--err); }
    tr.changed td { background: var(--changed); }
    tr.rejected td { opacity: .55; text-decoration: line-through; }
    tr.rejected td:last-child, tr.rejected td:nth-child(5) { text-decoration: none; }
    tr.editing td { background: var(--info-bg); }
    .actions { white-space: nowrap; }
    .chg { color: var(--warn); margin-left: 4px; }
  `,
})
export class MappingStudio {
  private readonly api = inject(ApiService);
  private readonly toasts = inject(ToastService);
  private readonly router = inject(Router);

  /** Route parameter :id (component input binding). */
  readonly id = input.required<string>();

  protected readonly transformTypes = TRANSFORM_TYPES;
  protected readonly mapping = signal<MappingResponse | null>(null);
  protected readonly sfFields = signal<SchemaField[]>([]);
  protected readonly prompts = signal<PromptHistoryItem[]>([]);
  protected readonly loading = signal(true);
  protected readonly busy = signal<'' | 'refine' | 'rule' | 'validate' | 'approve'>('');
  protected readonly instruction = signal('');
  protected readonly edit = signal<EditState | null>(null);

  protected readonly readOnly = computed(() => {
    const s = this.mapping()?.header.status;
    return s === 'Approved' || s === 'Retired';
  });
  protected readonly sortedRules = computed(() =>
    [...(this.mapping()?.rules ?? [])].sort((a, b) => a.rule.confidence - b.rule.confidence || a.ruleId - b.ruleId),
  );
  protected readonly lowCount = computed(() => this.sortedRules().filter((r) => r.rule.confidence < 0.7).length);
  protected readonly canApprove = computed(() => {
    const m = this.mapping();
    return !!m && this.busy() === '' && !this.readOnly() && m.validation.errorCount === 0;
  });
  protected readonly approveHint = computed(() => {
    const m = this.mapping();
    if (!m) return '';
    if (m.header.status === 'Approved') return 'Already approved.';
    if (m.header.status === 'Retired') return 'A retired version cannot be approved.';
    if (m.validation.errorCount > 0) return 'Fix the validation errors before approving.';
    return '';
  });

  constructor() {
    effect(() => this.load(this.id())); // reload when navigating between versions
  }

  private load(id: string): void {
    this.loading.set(true);
    this.edit.set(null);
    this.api.getMapping(id).subscribe({
      next: (m) => {
        this.mapping.set(m);
        this.loading.set(false);
        this.api.prompts(id).subscribe((p) => this.prompts.set(p));
        if (this.sfFields().length === 0 || this.sfObject !== m.header.targetObject) {
          this.sfObject = m.header.targetObject;
          this.api.salesforceSchema(m.header.targetObject).subscribe((s) => this.sfFields.set(s.fields));
        }
      },
      error: () => { this.mapping.set(null); this.loading.set(false); },
    });
  }
  private sfObject = '';

  protected isChanged(r: StoredRule): boolean {
    return r.changedByRefine || (this.mapping()?.changedRuleIds ?? []).includes(r.ruleId);
  }

  protected mapSummary(t: TransformSpec): string {
    return Object.entries(t.map ?? {}).map(([k, v]) => `${k}→${v}`).join(', ');
  }

  /** Only writable Salesforce fields can be chosen, so a typo cannot create an invented field. */
  protected targetOptions(r: StoredRule): SchemaField[] {
    const list = this.sfFields().filter((f) => f.createable || f.updateable || f.isExternalId);
    const current = r.rule.targetField;
    return current && !list.some((f) => f.name === current)
      ? [{ name: current, label: 'not in Describe', dataType: '', length: null, nullable: true, required: false, createable: false, updateable: false, picklistValues: [], isExternalId: false, isPrimaryKey: false, restrictedPicklist: false }, ...list]
      : list;
  }

  // ---- rule actions ----
  protected accept(r: StoredRule): void {
    this.ruleCall(() => this.api.editRule(this.id(), r.ruleId, { action: 'Accept' }));
  }
  protected reject(r: StoredRule): void {
    this.ruleCall(() => this.api.editRule(this.id(), r.ruleId, { action: 'Reject' }));
  }
  protected startEdit(r: StoredRule): void {
    const t = r.rule.transform;
    this.edit.set({
      ruleId: r.ruleId,
      targetField: r.rule.targetField ?? this.sfFields().find((f) => f.createable)?.name ?? '',
      type: t.type,
      mapText: Object.entries(t.map ?? {}).map(([k, v]) => `${k}=${v}`).join('\n'),
      value: t.value ?? '',
      separator: t.separator ?? '',
    });
  }
  protected patchEdit(p: Partial<EditState>): void {
    this.edit.update((e) => (e ? { ...e, ...p } : e));
  }
  protected saveEdit(): void {
    const e = this.edit();
    if (!e) return;
    const transform: TransformSpec = { type: e.type };
    if (e.type === 'PicklistMap') {
      const map: Record<string, string> = {};
      for (const line of e.mapText.split('\n')) {
        const i = line.indexOf('=');
        if (i > 0) map[line.slice(0, i).trim()] = line.slice(i + 1).trim();
      }
      if (Object.keys(map).length === 0) { this.toasts.error('A picklist map needs at least one pair such as A=Customer.'); return; }
      transform.map = map;
    }
    if (e.type === 'Default') {
      if (!e.value) { this.toasts.error('Enter a default value.'); return; }
      transform.value = e.value;
    }
    if (e.type === 'Concat') transform.separator = e.separator;
    this.ruleCall(() => this.api.editRule(this.id(), e.ruleId, { action: 'Edit', targetField: e.targetField, transform }));
  }
  private ruleCall(call: () => ReturnType<ApiService['editRule']>): void {
    this.busy.set('rule');
    call().subscribe({
      next: (m) => { this.mapping.set(m); this.edit.set(null); this.busy.set(''); },
      error: () => this.busy.set(''),
    });
  }

  // ---- whole-mapping actions ----
  protected refine(): void {
    const text = this.instruction().trim();
    if (!text) return;
    this.busy.set('refine');
    this.api.refine(this.id(), text).subscribe({
      next: (m) => {
        this.busy.set('');
        this.instruction.set('');
        this.toasts.success(`Saved as version ${m.header.version}. ${m.changedRuleIds.length} rule(s) changed.`);
        this.router.navigate(['/mapping', m.header.mappingId]);
      },
      error: () => this.busy.set(''),
    });
  }
  protected validate(): void {
    this.busy.set('validate');
    this.api.validate(this.id()).subscribe({
      next: (m) => { this.mapping.set(m); this.busy.set(''); },
      error: () => this.busy.set(''),
    });
  }
  protected approve(): void {
    if (!window.confirm('Approve this mapping? Only the approved version is used to move data, and any earlier approved version becomes Retired.')) return;
    this.busy.set('approve');
    const go = () =>
      this.api.approve(this.id()).subscribe({
        next: (m) => { this.mapping.set(m); this.busy.set(''); this.toasts.success('Mapping approved.'); },
        error: () => this.busy.set(''), // a 409 (errors remain, or another version was approved first) is shown by the interceptor
      });
    // Approve is only valid on a Validated mapping, so validate first when the version is still a Draft.
    if (this.mapping()?.header.status === 'Draft') {
      this.api.validate(this.id()).subscribe({
        next: (m) => {
          this.mapping.set(m);
          if (m.validation.errorCount > 0) { this.busy.set(''); this.toasts.error('Validation found errors. Fix them before approving.'); }
          else go();
        },
        error: () => this.busy.set(''),
      });
    } else go();
  }
}
