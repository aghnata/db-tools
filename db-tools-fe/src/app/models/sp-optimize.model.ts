export interface SpOptimizeRequest {
  connectionKey: string;
  spName: string;
  approach: 'DMV' | 'ExecutionPlan';
}

export interface SpParamMeta {
  name: string;
  dataType: string;
  hasDefault: boolean;
  isOutput: boolean;
}

export interface SpRunRequest {
  connectionKey: string;
  spName: string;
  parameters: Record<string, string | null>;
}

export interface SpRunResult {
  success: boolean;
  errorMessage?: string;
  rowsAffected: number;
  message?: string;
}

export interface SpOptimizationIssue {
  severity: 'High' | 'Medium' | 'Low' | 'Info';
  category: string;
  issue: string;
  recommendation: string;
  codeSnippet?: string;
  suggestionCorrectCode?: string;
}

export interface SpRuntimeStats {
  executionCount: number;
  avgDurationMs: number;
  avgLogicalReads: number;
  avgCpuMs: number;
  lastExecutionTime?: string;
}

export interface MissingIndexRecommendation {
  tableName: string;
  equalityColumns?: string;
  inequalityColumns?: string;
  includedColumns?: string;
  avgUserImpact: number;
  userSeeks: number;
  userScans: number;
  createIndexScript: string;
}

export interface SpOptimizeResult {
  spName: string;
  schemaName: string;
  definition: string;
  missingIndexSource: string;
  missingIndexMessage?: string;
  score: number;
  isOptimized: boolean;
  issues: SpOptimizationIssue[];
  missingIndexes: MissingIndexRecommendation[];
  runtimeStats?: SpRuntimeStats;
  errorMessage?: string;
}
