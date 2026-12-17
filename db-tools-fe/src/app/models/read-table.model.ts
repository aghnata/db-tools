export interface ReadTableRequest {
  connectionKey: string;
  tableName: string;
}

export interface TableColumnInfo {
  ordinalPosition: number;
  name: string;
  dataType: string;
  isNullable: boolean;
  defaultValue?: string;
  isIdentity: boolean;
  isComputed: boolean;
  isPrimaryKey: boolean;
  fkRefSchema?: string;
  fkRefTable?: string;
  fkRefColumn?: string;
}

export interface TableIndexInfo {
  name: string;
  indexType: string;
  isUnique: boolean;
  isPrimaryKey: boolean;
  keyColumns: string[];
  includedColumns: string[];
}

export interface TableForeignKeyInfo {
  name: string;
  direction: string;   // OUTBOUND | INBOUND
  fromSchema: string;
  fromTable: string;
  fromColumn: string;
  toSchema: string;
  toTable: string;
  toColumn: string;
}

export interface TableConstraintInfo {
  name: string;
  type: string;        // CHECK
  definition?: string;
  column?: string;
}

export interface TableTriggerInfo {
  name: string;
  events: string;      // e.g. "INSERT UPDATE"
  isEnabled: boolean;
  definition?: string;
}

export interface TableStats {
  rowCount: number;
  dataSizeMB: number;
  indexSizeMB: number;
}

export interface TableRelatedObject {
  schemaName: string;
  objectName: string;
  objectType: string;  // SQL Server type_desc
  databaseName?: string; // set only when found via another connection
  connectionKey?: string;
}

export interface ReadTableResult {
  tableName: string;
  schemaName: string;
  generatedSummary: string;
  columns: TableColumnInfo[];
  indexes: TableIndexInfo[];
  foreignKeys: TableForeignKeyInfo[];
  constraints: TableConstraintInfo[];
  triggers: TableTriggerInfo[];
  stats?: TableStats;
  relatedObjects: TableRelatedObject[];
  insertProcedures: TableRelatedObject[];
  updateProcedures: TableRelatedObject[];
  connectionWarnings: string[];
  hasIdentityColumn: boolean;
  hasComputedColumns: boolean;
  hasTriggers: boolean;
  hasCheckConstraints: boolean;
  errorMessage?: string;
}
