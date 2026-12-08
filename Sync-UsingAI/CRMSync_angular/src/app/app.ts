import { Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { ToastService } from './core/toast.service';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <header class="top">
      <div class="brand">CRM Sync Engine</div>
      <nav aria-label="Main">
        @for (n of nav; track n.path) {
          <a [routerLink]="n.path" routerLinkActive="active">{{ n.label }}</a>
        }
      </nav>
    </header>
    <main><router-outlet /></main>

    <div class="toasts" aria-live="polite">
      @for (t of toasts.toasts(); track t.id) {
        <div class="toast" [class]="t.kind" role="status">
          <div class="msg">
            {{ t.message }}
            @if (t.correlationId) {
              <div class="cid">Correlation ID: <code>{{ t.correlationId }}</code></div>
            }
          </div>
          <button class="small" (click)="toasts.dismiss(t.id)" aria-label="Dismiss">×</button>
        </div>
      }
    </div>
  `,
  styles: `
    .top { display: flex; align-items: center; gap: 28px; padding: 0 24px; height: 52px; background: var(--surface); border-bottom: 1px solid var(--border); position: sticky; top: 0; z-index: 10; }
    .brand { font-weight: 700; }
    nav { display: flex; gap: 4px; flex-wrap: wrap; }
    nav a { padding: 6px 12px; border-radius: 6px; color: var(--muted); }
    nav a:hover { background: var(--surface-2); text-decoration: none; }
    nav a.active { background: var(--info-bg); color: var(--primary); font-weight: 600; }
    .toasts { position: fixed; right: 16px; bottom: 16px; display: flex; flex-direction: column; gap: 8px; z-index: 50; max-width: min(420px, calc(100vw - 32px)); }
    .toast { display: flex; gap: 10px; justify-content: space-between; align-items: flex-start; padding: 10px 12px; border-radius: var(--radius); border: 1px solid; box-shadow: 0 4px 16px rgba(0,0,0,.18); }
    .toast.error { background: var(--err-bg); color: var(--err); border-color: var(--err); }
    .toast.success { background: var(--ok-bg); color: var(--ok); border-color: var(--ok); }
    .toast.info { background: var(--info-bg); color: var(--info); border-color: var(--info); }
    .cid { font-size: 12px; margin-top: 4px; opacity: .9; word-break: break-all; }
  `,
})
export class App {
  protected readonly toasts = inject(ToastService);
  protected readonly nav = [
    { path: '/dashboard', label: 'Dashboard' },
    { path: '/schema', label: 'Schema browser' },
    { path: '/mapping', label: 'Mapping studio' },
    { path: '/push', label: 'Push' },
    { path: '/pull', label: 'Pull' },
    { path: '/runs', label: 'Run history' },
  ];
}
