import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
  { path: 'dashboard', title: 'Dashboard', loadComponent: () => import('./features/dashboard/dashboard').then((m) => m.Dashboard) },
  { path: 'schema', title: 'Schema browser', loadComponent: () => import('./features/schema/schema-browser').then((m) => m.SchemaBrowser) },
  { path: 'mapping', title: 'Mapping studio', loadComponent: () => import('./features/mapping/mapping-list').then((m) => m.MappingList) },
  { path: 'mapping/:id', title: 'Mapping studio', loadComponent: () => import('./features/mapping/mapping-studio').then((m) => m.MappingStudio) },
  { path: 'push', title: 'Push', loadComponent: () => import('./features/push/push').then((m) => m.Push) },
  { path: 'pull', title: 'Pull', loadComponent: () => import('./features/pull/pull').then((m) => m.Pull) },
  { path: 'runs', title: 'Run history', loadComponent: () => import('./features/runs/run-list').then((m) => m.RunList) },
  { path: 'runs/:id', title: 'Run detail', loadComponent: () => import('./features/runs/run-detail').then((m) => m.RunDetail) },
  { path: '**', redirectTo: 'dashboard' },
];
