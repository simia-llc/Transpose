// Types for ubaq-builder/recipe.mjs, stamp.mjs, derive.mjs, sources.mjs and generate.mjs.
export interface Parameter { order: number; name: string; type: string; typeInfo: Record<string, unknown> | null; optional: boolean;
  /** A typed tableset output's tables (from the host). */
  top?: string; tables?: Array<{ name: string; columns: Array<{ name: string; type: string; format?: string; label?: string }> }>; }
export interface Description {
  kind: 'function'; library: string; function: string; found: boolean;
  published: boolean; disabled: boolean; private: boolean; functionKind: number; requireTransaction: boolean;
  description: string; notes: string; inputs: Parameter[]; outputs: Parameter[];
}
export interface Column { name: string; type: string; format?: string; label?: string; from?: string; }
export type Input =
  | { name: string; as: 'parameter'; parameter: string; label?: string; required?: boolean; default?: string }
  | { name: string; as: 'constant'; constant: 'CurrentCompany' | 'CurrentUserID' | 'CurrentPlant' }
  | { name: string; as: 'fixed'; value: string }
  | { name: string; as: 'rows' | 'column'; column?: string };
export type Output =
  | { name: string; as: 'columns'; columns: Column[] }
  | { name: string; as: 'rows'; table: string; shape?: 'signature' | 'sample' | 'superset'; columns: Column[] }
  | { name: string; as: 'json'; column?: string }
  | { name: string; as: 'nameValue' | 'ignore' }
  | { name: string; as: 'separate' | 'join' | 'union'; shareInvocation?: boolean };
export interface Recipe {
  builder: number;
  /** The names the query is built under (markers.mjs). Absent: a query in the older marker format, which keeps its names. */
  naming?: 'ubaq-builder';
  source: { kind: 'function'; library: string; function: string };
  signature: string;
  signatureLines: string[];
  identity: { queryId: string; description: string; securityCode: string; shared: boolean };
  granularity: 'single' | 'perFunction' | 'perLibrary';
  inputs: Input[];
  outputs: Output[];
  updates: { mode: 'none' | 'perRow' | 'batch' | 'customAction' };
  customActions: unknown[];
  extras: { executionInfo: Array<'status' | 'elapsed' | 'outputsJson'> };
  drift: { runtime: 'types' | 'signature' };
}
/** A refusal. `template` and `values`, when present, are the English words before `{name}` is filled in (for t()). */
export interface Problem { code: string; message: string; at: string; template?: string; values?: Record<string, unknown>; }

/** A JSON store's column. */
export interface StoreColumn { id?: string; name: string; type: string; format?: string; label?: string; key?: boolean; required?: boolean; default?: string; updatable?: boolean;
  /** limits and a list. */
  min?: string; max?: string; maxLength?: number;
  list?: { source: 'values'; values: Array<{ value: unknown; label?: string }> } | { source: 'userCodes'; codeType: string } | { source: 'baq'; queryId: string; valueColumn: string; displayColumn?: string };
  /** the column is an optional filter parameter. */
  filter?: boolean; }
/** A JSON store's recipe. */
export interface StoreRecipe {
  builder: number;
  /** As Recipe['naming']. */
  naming?: 'ubaq-builder';
  source: { kind: 'store'; storage: 'fileStore' | 'comment'; scope: 'company' | 'shared' };
  signature: string;
  signatureLines: string[];
  identity: Recipe['identity'];
  columns: StoreColumn[];
  rules: { allowNew: boolean; allowDelete: boolean; deleteColumn: string; sort: string[] };
  extras: { executionInfo: Array<'status' | 'elapsed'> };
}
/** What SOURCES.store.describe() returns. */
export interface StoreDescription { kind: 'store'; found: true; queryId: string; columns: StoreColumn[]; inputs: []; outputs: []; }

export const RECIPE_VERSION: number;
export const CONSTANTS: string[];
export const EXECUTION_INFO: string[];
/** Names no column can take under any naming. */
export const RESERVED: string[];
/** The names a column of `recipe` can't take: RESERVED and the Row column of the recipe's own naming. */
export function reservedFor(recipe: Recipe | StoreRecipe | null | undefined): string[];
export const STORAGES: string[];
export function defaultRecipe(description: Description, identity?: Partial<Recipe['identity']>): Promise<Recipe>;
export function defaultStoreRecipe(identity?: Partial<Recipe['identity']>, columns?: StoreColumn[]): Promise<StoreRecipe>;
export function storeColumn(column: StoreColumn): StoreColumn;
export function stampStore(recipe: StoreRecipe): Promise<StoreRecipe>;
export function validate(recipe: Recipe | StoreRecipe, description: Description | StoreDescription | null): Problem[];
export function fixedOk(value: string, netType: string): boolean;
