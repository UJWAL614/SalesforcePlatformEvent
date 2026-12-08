import { Injectable, signal } from '@angular/core';

export interface Toast {
  id: number;
  kind: 'error' | 'success' | 'info';
  message: string;
  correlationId?: string;
}

@Injectable({ providedIn: 'root' })
export class ToastService {
  readonly toasts = signal<Toast[]>([]);
  private nextId = 1;

  error(message: string, correlationId?: string): void {
    this.push({ kind: 'error', message, correlationId }, 10000);
  }
  success(message: string): void {
    this.push({ kind: 'success', message }, 4000);
  }
  info(message: string): void {
    this.push({ kind: 'info', message }, 5000);
  }
  dismiss(id: number): void {
    this.toasts.update((t) => t.filter((x) => x.id !== id));
  }

  private push(t: Omit<Toast, 'id'>, ms: number): void {
    const id = this.nextId++;
    this.toasts.update((list) => [...list, { ...t, id }]);
    setTimeout(() => this.dismiss(id), ms);
  }
}
