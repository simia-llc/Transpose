// Types for quill/complete.mjs.
import type { Lang } from './highlight.mjs';

export interface Column {
  /** The name LINQ uses (EF's property). */
  name: string;
  /** The SQL type, e.g. 'nvarchar(50)', 'decimal(18,5)'. */
  type?: string;
  nullable?: boolean;
  /** A display label, shown with the type. */
  label?: string;
  /** The database column name, when it differs from name (SQL offers this). */
  column?: string;
}
export interface Table {
  /** The name LINQ and columns() use. */
  dbSet: string;
  schema: string;
  table: string;
}
export interface Schema {
  /** LINQ's table names (after Db.). */
  dbSets?: string[];
  /** SQL's tables; default: the dbSets with no schema. */
  tables?: Table[];
  /** A table's columns, or undefined when they aren't loaded yet (the result then says needs). */
  columns?: (dbSet: string) => Column[] | undefined;
}
export interface SqlFunction {
  /** The name, or schema.name (offered after the schema too). */
  name: string;
  detail?: string;
  /** What to insert (default: name + '()', the caret between the brackets). */
  insert?: string;
}
export interface SqlContext {
  /** The query's table aliases: alias -> dbSet. */
  aliases?: Record<string, string>;
  /** Offered after @ (with or without the @). */
  parameters?: string[];
  /** BAQ constants, offered after Constants. */
  constants?: string[];
  /** Offered after {. */
  subqueries?: string[];
  functions?: Array<SqlFunction | string>;
  /** BAQ SQL: the @CurrentCompany-style constants aren't offered; Constants.X and {SubQuery} are colored. */
  baq?: boolean;
}
export type ItemKind = 'table' | 'column' | 'keyword' | 'method' | 'property' | 'variable' | 'static';
export interface Item {
  label: string;
  insert: string;
  detail?: string;
  kind: ItemKind;
  /** Where the caret goes in insert, when not at its end. */
  caret?: number;
}
export interface CompleteOptions {
  lang?: Lang;
  /** Asked for (Ctrl+Space): offer even with nothing typed. */
  explicit?: boolean;
  context?: SqlContext | null;
  /** Translates each description shown (default: the English). */
  t?: ((english: string) => string) | null;
}
export interface Completion {
  /** The range the chosen item replaces. */
  from: number;
  to: number;
  items: Item[];
  /** A table whose columns aren't loaded yet: load them and ask again. */
  needs?: string;
}
export function complete(text: string, caret: number, schema: Schema, options?: CompleteOptions): Completion;
/** The C# type a column of this SQL type has in LINQ. */
export function valueType(sqlType: string): string;
/** Items whose label starts with the word first (exact case first), then those containing it. */
export function rank(items: Item[], word: string): Item[];
