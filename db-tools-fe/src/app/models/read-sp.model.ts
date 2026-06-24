export interface ReadSpRequest {
  connectionKey: string;
  spName: string;
}

export interface SpParameterInfo {
  name: string;
  dataType: string;
  defaultValue?: string;
  isOutput: boolean;
}

export interface SpTableInfo {
  name: string;
  schemaName: string;
  aliases: string[];
  joinType: string;
  operations: string[];
}

export interface SpJoinRelationship {
  leftTable: string;
  rightTable: string;
  joinType: string;
  condition: string;
}

export interface SpCteInfo {
  name: string;
  definition: string;
}

export interface SpOperationSnippet {
  operation: string;   // SELECT | INSERT | UPDATE | DELETE | MERGE
  snippets: string[];
}

export interface SpRelatedObject {
  schemaName: string;
  objectName: string;
  objectType: string;   // SQL Server type_desc
  direction:  string;   // REFERENCES | REFERENCED_BY
  isResolved: boolean;
}

export interface ReadSpResult {
  spName: string;
  schemaName: string;
  definition: string;
  headerComment?: string;
  generatedSummary: string;
  parameters: SpParameterInfo[];
  tables: SpTableInfo[];
  relationships: SpJoinRelationship[];
  operations: string[];
  operationSnippets: SpOperationSnippet[];
  ctes: SpCteInfo[];
  tempTables: string[];
  relatedObjects: SpRelatedObject[];
  hasTransactions: boolean;
  hasErrorHandling: boolean;
  hasDynamicSql: boolean;
  hasCursors: boolean;
  hasOutputParams: boolean;
  hasReturnValue: boolean;
  hasResultSet: boolean;
  errorMessage?: string;
}
