// Types for ubaq-builder/builder.mjs.
import type { UbaqBuilderHost, Tableset } from './host.d.mts';
import type { Recipe } from './recipe.d.mts';
export type { UbaqBuilderHost,ExistingQuery, Templates, Tableset, Row, ExecutionParameter, TablesetTables, DirectiveCheck } from './host.d.mts';
export type { Recipe, Description, Problem } from './recipe.d.mts';

export const STEPS: string[];
export const STORE_STEPS: string[];
/** The GetList directive's name in a query the builder makes now ("UBAQ Builder GetList"). */
export const DIRECTIVE_NAME: string;
export function fill(text: string, values?: Record<string, unknown>): string;
export function methodRow(ts: Tableset, name: string): Record<string, unknown> | null;
export function getListMethod(ts: Tableset): Record<string, unknown> | null;
export function directiveSet(ts: Tableset, code: string, directives: Array<Record<string, unknown>>): Tableset;

export interface BuilderOptions {
  host: UbaqBuilderHost;
  /** Translates every string the builder shows (English in; `{name}` placeholders are filled after). */
  t?: (english: string) => string;
  /** Open this recipe, or the recipe in this query comment (Open in builder). */
  recipe?: Recipe | null;
  comment?: string | null;
  /** Start on the built-queries list. */
  view?: 'steps' | 'built';
  onDone?: (result: { queryId: string }) => void;
  onCancel?: () => void;
}
export class Builder {
  constructor(element: HTMLElement, options: BuilderOptions);
  readonly root: HTMLElement;
  showBuilt(): Promise<void>;
  reopen(comment: string, recipe?: Recipe | null): Promise<void>;
  destroy(): void;
}
