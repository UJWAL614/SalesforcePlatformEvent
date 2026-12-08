// TypeScript mirror of the CrmSync.Api DTOs (JSON is camelCase, enums travel as text).

export type TransformType = 'None' | 'Trim' | 'DateFormat' | 'PicklistMap' | 'Concat' | 'Default' | 'Truncate';
export const TRANSFORM_TYPES: TransformType[] = ['None', 'Trim', 'DateFormat', 'PicklistMap', 'Concat', 'Default', 'Truncate'];

export type MappingStatus = 'Draft' | 'Validated' | 'Approved' | 'Retired';
export type ReviewStatus = 'Pending' | 'Accepted' | 'Rejected' | 'Edited';
export type IssueSeverity = 'Error' | 'Warning';
export type PushMode = 'DryRun' | 'Incremental' | 'Full';

export interface SourcesResponse {
  sourceTables: string[];
  targetObjects: string[];
}

// ---- schema ----
export interface SchemaField {
  name: string;
  label: string;
  dataType: string;
  length: number | null;
  nullable: boolean;
  required: boolean;
  createable: boolean;
  updateable: boolean;
  picklistValues: string[];
  isExternalId: boolean;
  isPrimaryKey: boolean;
  restrictedPicklist: boolean;
}
export interface SchemaObject {
  name: string;
  fields: SchemaField[];
  keyField: string | null;
}

// ---- mappings ----
export interface TransformSpec {
  type: TransformType;
  map?: Record<string, string> | null;
  value?: string | null;
  separator?: string | null;
}
export interface MappingRuleDraft {
  sourceColumn: string;
  targetField: string | null;
  transform: TransformSpec;
  confidence: number;
  reason: string | null;
}
export interface StoredRule {
  ruleId: number;
  rule: MappingRuleDraft;
  reviewStatus: ReviewStatus;
  changedByRefine: boolean;
}
export interface MappingHeader {
  mappingId: string;
  sourceTable: string;
  targetObject: string;
  externalIdField: string;
  version: number;
  status: MappingStatus;
  generatedBy: string;
  llmModel: string | null;
  approvedBy: string | null;
  approvedAt: string | null;
  createdAt: string;
}
export interface ValidationIssue {
  severity: IssueSeverity;
  code: string;
  message: string;
  sourceColumn: string | null;
  targetField: string | null;
}
export interface ValidationResponse {
  isValid: boolean;
  errorCount: number;
  warningCount: number;
  issues: ValidationIssue[];
}
export interface MappingResponse {
  header: MappingHeader;
  rules: StoredRule[];
  unmappedColumns: string[];
  validation: ValidationResponse;
  changedRuleIds: number[];
}
export interface PromptHistoryItem {
  mappingId: string;
  version: number;
  kind: string;
  instruction: string | null;
  createdBy: string;
  createdAt: string;
  llmModel: string | null;
}
export interface GenerateMappingRequest {
  sourceTable: string;
  targetObject: string;
  instruction?: string | null;
}
export interface RuleEditRequest {
  action: 'Accept' | 'Edit' | 'Reject';
  targetField?: string | null;
  transform?: TransformSpec | null;
}
export interface MappingListFilter {
  sourceTable?: string;
  targetObject?: string;
  status?: MappingStatus;
}

// ---- push ----
export interface PushFilter {
  isActive?: boolean | null;
  keyFrom?: string | null;
  keyTo?: string | null;
  changedSince?: string | null;
}
export interface PreviewRecord {
  sourceKey: string;
  payload: Record<string, unknown>;
  issues: ValidationIssue[];
}
export interface PushPreviewResponse {
  mappingId: string;
  version: number;
  status: MappingStatus;
  recordsWithErrors: number;
  records: PreviewRecord[];
  mappingIssues: ValidationIssue[];
}

// ---- runs ----
export interface SyncRun {
  runId: string;
  mappingId: string;
  direction: string;
  mode: string;
  status: string;
  startedAt: string;
  endedAt: string | null;
  rowsRead: number;
  rowsSucceeded: number;
  rowsFailed: number;
  rowsSkipped: number;
  triggeredBy: string;
  requestedBy: string;
  filter: Record<string, unknown> | null;
  dryRun: { wouldCreate?: number; wouldUpdate?: number } | null;
}
export interface SyncError {
  errorId: number;
  runId: string;
  sourceKey: string;
  errorCode: string;
  errorMessage: string;
  payloadJson: string | null;
  retryCount: number;
  nextRetryAt: string | null;
  status: string;
}
export interface RunDetails {
  run: SyncRun;
  errors: SyncError[];
}
export interface RunListFilter {
  direction?: string;
  status?: string;
  page?: number;
  pageSize?: number;
}
export interface ApiLimits {
  available: boolean;
  used: number;
  limit: number;
  percent: number;
  readAtUtc: string | null;
}

// ---- pull (design doc section 10; the backend endpoints are not built yet) ----
export interface PullRequest {
  mappingId: string;
  modifiedSince?: string | null;
}
export type StagingTag = 'New' | 'Changed' | 'Unchanged';
export interface StagingRecord {
  stagingId: number;
  sourceKey: string | null;
  changeTag: StagingTag;
  reviewStatus: string;
  oldValues: Record<string, unknown> | null;
  newValues: Record<string, unknown>;
  needsRepull?: boolean;
}

/** RFC 7807 problem details plus the correlation id the API adds. */
export interface ProblemDetails {
  title?: string;
  detail?: string;
  status?: number;
  correlationId?: string;
  errors?: Record<string, string[]>;
}
