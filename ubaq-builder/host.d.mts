// Types for the UBAQ Builder's host: everything that touches Epicor. The builder calls only these; all are async.
export type Row = Record<string, unknown>;
export type Tableset = Record<string, unknown>;

export interface ExecutionParameter { ParameterID: string; ParameterValue: string; ValueType: string; IsEmpty: boolean; }
export interface TablesetTables { top: string; tables: Array<{ name: string; columns: Array<{ name: string; type: string; format?: string; label?: string }> }>; }
export interface Templates { header?: Row; subquery?: Row; table?: Row; field?: Row; parameter?: Row; control?: Row; controlValue?: Row; customAction?: Row; updateSettings?: Row; }
export interface DirectiveCheck { Element?: string; ElementId?: string; Severity: number; Text: string; }

/** What checkQueryId() answers for an existing query. `builder` says whether the UBAQ Builder built it. A host written
 *  for the older marker format answers `jig` instead; the builder reads `builder ?? jig` (markers.mjs builtWithBuilder), so
 *  either works. New hosts answer `builder`. */
export interface ExistingQuery { builder?: boolean; /** @deprecated The older marker format's field: answer `builder`. */ jig?: boolean; comment?: string; owner?: string; }

export interface UbaqBuilderHost {
  /** The session company (the signature query binds it). */
  company(): Promise<string>;
  libraries(): Promise<Array<{ id: string; description?: string; published?: boolean; disabled?: boolean }>>;
  functions(library: string): Promise<Array<{ id: string; description?: string }>>;
  /** Runs BAQ Designer rows as an unsaved query with these ExecutionParameter rows; returns the Results rows. */
  memoryQuery(rows: Record<string, Row[]>, parameters: ExecutionParameter[]): Promise<Row[]>;
  /** A typed tableset's tables, from its business object ("Ice.UD01"). Optional: without it, table outputs can't be rows. */
  tableset?(boName: string): Promise<TablesetTables>;
  /** BAQ Designer's GetNew* rows. */
  templates(): Promise<Templates>;
  /** null when the ID is free; otherwise whether the builder built it (`builder`; see ExistingQuery) and its comment. */
  checkQueryId(queryId: string): Promise<null | ExistingQuery>;
  /** Saves the designer rows (generate()'s `designer`): a new query, or the generated parts of an existing one. */
  saveQuery(designer: Record<string, Row[]>, options: { existing: boolean }): Promise<void>;
  /** BpMethod.GetRowsEx("DQ", BusinessObject = '<company>/<queryId>'). */
  methods(queryId: string): Promise<Tableset>;
  regenerateBpm(queryId: string): Promise<void>;
  /** BpMethod.GetNewBpDirectiveEx(ds, "DQ", bpMethodCode, directiveType). */
  newDirective(methods: Tableset, bpMethodCode: string, directiveType: number): Promise<Tableset>;
  /** BpMethod.ValidateKineticDirective(ds): the BpValidation rows. */
  validateDirective(ds: Tableset): Promise<DirectiveCheck[]>;
  /** BpMethod.Update(ds). */
  saveDirectives(ds: Tableset): Promise<void>;
  /** DynamicQuery.ExecuteByID: { Results, ExecutionInfo, Errors }. */
  run(queryId: string, parameters: Array<{ id: string; type: string; value: string }>): Promise<{ Results?: Row[]; ExecutionInfo?: Row[]; Errors?: Row[] }>;
  /** A JSON store's document: the FileStore row named exactly `name` (ReadAllFilesByKey, then
   *  ReadAllBytes) as text; null when there is none. The builder passes store.mjs storeName(company, queryId, recipe). */
  storeRead?(name: string): Promise<string | null>;
  /** DynamicQuery.UpdateByID with these rows as new rows (RowMod "A"): a store's initial rows go in through its own
   *  Update directive. Returns the dataset that comes back (Errors, ExecutionInfo). */
  addRows?(queryId: string, rows: Row[]): Promise<{ Results?: Row[]; ExecutionInfo?: Row[]; Errors?: Row[] }>;
  /** DynamicQuery.UpdateByID with these rows as they are (RowMod "A", "U" or "D"): Import data. */
  updateRows?(queryId: string, rows: Row[]): Promise<{ Results?: Row[]; ExecutionInfo?: Row[]; Errors?: Row[] }>;
  /** Saves text as a file the user downloads: Export data. */
  download?(fileName: string, text: string): void;
  /** Lets the user pick one file; its text, or null when canceled: Import data. */
  pickFile?(accept: string): Promise<string | null>;
  /** Deletes the document, if there is one. */
  storeDelete?(name: string): Promise<void>;
  openQuery(queryId: string): void;
  openInCaret?(queryId: string, method: string): void;
  rights(): Promise<{ advBaqRights: boolean; bpmAdvancedUser: boolean }>;
}
