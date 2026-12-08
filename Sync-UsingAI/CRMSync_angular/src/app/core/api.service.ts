import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  ApiLimits, GenerateMappingRequest, MappingHeader, MappingListFilter, MappingResponse, PromptHistoryItem,
  PullRequest, PushFilter, PushMode, PushPreviewResponse, RuleEditRequest, RunDetails, RunListFilter,
  SchemaObject, SourcesResponse, StagingRecord, SyncRun,
} from '../models/api.models';

/** Typed client for the CrmSync API. `/api` is proxied to the backend by proxy.conf.json in development. */
@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private readonly base = '/api';
  /** For endpoints the backend may not have yet: the caller reports 404/405 itself instead of a toast. */
  private readonly silent = { headers: { 'X-Silent': '1' } };

  // ---- sources and schema ----
  sources(): Observable<SourcesResponse> {
    return this.http.get<SourcesResponse>(`${this.base}/sources`);
  }
  sourceSchema(table: string): Observable<SchemaObject> {
    return this.http.get<SchemaObject>(`${this.base}/schema/source/${encodeURIComponent(table)}`);
  }
  salesforceSchema(objectName: string): Observable<SchemaObject> {
    return this.http.get<SchemaObject>(`${this.base}/schema/salesforce/${encodeURIComponent(objectName)}`);
  }

  // ---- mappings ----
  listMappings(filter: MappingListFilter = {}): Observable<MappingHeader[]> {
    let params = new HttpParams();
    if (filter.sourceTable) params = params.set('sourceTable', filter.sourceTable);
    if (filter.targetObject) params = params.set('targetObject', filter.targetObject);
    if (filter.status) params = params.set('status', filter.status);
    return this.http.get<MappingHeader[]>(`${this.base}/mappings`, { params });
  }
  getMapping(id: string): Observable<MappingResponse> {
    return this.http.get<MappingResponse>(`${this.base}/mappings/${id}`);
  }
  generate(body: GenerateMappingRequest): Observable<MappingResponse> {
    return this.http.post<MappingResponse>(`${this.base}/mappings/generate`, body);
  }
  refine(id: string, instruction: string): Observable<MappingResponse> {
    return this.http.post<MappingResponse>(`${this.base}/mappings/${id}/refine`, { instruction });
  }
  editRule(id: string, ruleId: number, body: RuleEditRequest): Observable<MappingResponse> {
    return this.http.patch<MappingResponse>(`${this.base}/mappings/${id}/rules/${ruleId}`, body);
  }
  validate(id: string): Observable<MappingResponse> {
    return this.http.post<MappingResponse>(`${this.base}/mappings/${id}/validate`, {});
  }
  approve(id: string): Observable<MappingResponse> {
    return this.http.post<MappingResponse>(`${this.base}/mappings/${id}/approve`, {});
  }
  prompts(id: string): Observable<PromptHistoryItem[]> {
    return this.http.get<PromptHistoryItem[]>(`${this.base}/mappings/${id}/prompts`);
  }

  // ---- push ----
  pushPreview(mappingId: string, filter: PushFilter | null, limit = 10): Observable<PushPreviewResponse> {
    return this.http.post<PushPreviewResponse>(`${this.base}/sync/push/preview`, { mappingId, filter, limit });
  }
  push(mappingId: string, mode: PushMode, filter: PushFilter | null): Observable<{ runId: string; status: string }> {
    return this.http.post<{ runId: string; status: string }>(`${this.base}/sync/push`, { mappingId, mode, filter });
  }

  // ---- runs ----
  runs(filter: RunListFilter = {}): Observable<SyncRun[]> {
    let params = new HttpParams();
    if (filter.direction) params = params.set('direction', filter.direction);
    if (filter.status) params = params.set('status', filter.status);
    if (filter.page) params = params.set('page', filter.page);
    if (filter.pageSize) params = params.set('pageSize', filter.pageSize);
    return this.http.get<SyncRun[]>(`${this.base}/sync/runs`, { params });
  }
  run(id: string): Observable<RunDetails> {
    return this.http.get<RunDetails>(`${this.base}/sync/runs/${id}`);
  }
  retryError(errorId: number): Observable<unknown> {
    return this.http.post(`${this.base}/sync/errors/${errorId}/retry`, {}, this.silent);
  }
  limits(): Observable<ApiLimits> {
    return this.http.get<ApiLimits>(`${this.base}/health/limits`);
  }

  // ---- pull (design doc section 10; backend not built yet) ----
  pullPreview(body: PullRequest & { limit?: number }): Observable<{ records: Record<string, unknown>[]; warnings: string[] }> {
    return this.http.post<{ records: Record<string, unknown>[]; warnings: string[] }>(`${this.base}/sync/pull/preview`, body, this.silent);
  }
  pull(body: PullRequest): Observable<{ runId: string; status: string }> {
    return this.http.post<{ runId: string; status: string }>(`${this.base}/sync/pull`, body, this.silent);
  }
  staging(runId: string, page = 1, pageSize = 50): Observable<StagingRecord[]> {
    return this.http.get<StagingRecord[]>(`${this.base}/sync/pull/${runId}/staging`, { params: { page, pageSize }, ...this.silent });
  }
  applyPull(runId: string, stagingIds: number[]): Observable<unknown> {
    return this.http.post(`${this.base}/sync/pull/${runId}/apply`, { stagingIds }, this.silent);
  }
}
