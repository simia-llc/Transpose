// Types for ubaq-builder/store.mjs.
import type { StoreColumn, Recipe, StoreRecipe } from './recipe.d.mts';
import type { Profile } from './markers.d.mts';

export interface StoreRow { _id: string; _rev: number; [column: string]: unknown; }
/** A store's document. Its format version is under `ubaqBuilder`; a store in the older marker format has it under `jig`
 *  (markers.mjs documentVersion reads either). */
export interface StoreDocument { ubaqBuilder?: number; jig?: number; kind: 'store'; queryId: string; company: string; rev: number; updatedBy?: string; updatedAt?: string; rows: StoreRow[]; }
export interface RowProblem { row: number; column: string; message: string; }

export const STORE_VERSION: number;
export const DATE_FORMAT: string;
/** The document's FileStore name under the recipe's naming; without one, the legacy name. */
export function storeName(company: string, queryId: string, recipe?: Recipe | StoreRecipe | Profile | null): string;
/** Every name the document may have, the given recipe's first. */
export function storeNames(company: string, queryId: string, recipe?: Recipe | StoreRecipe | Profile | null): string[];
export function emptyDocument(queryId: string, company: string, recipe?: Recipe | StoreRecipe | Profile | null): StoreDocument;
export function storeVersionOf(doc: unknown): number | undefined;
export function toStored(type: string, value: unknown): { ok: boolean; value?: string | number | boolean | null };
export function rowsFromDocument(doc: StoreDocument, columns: StoreColumn[]): StoreRow[];
export function checkRows(rows: unknown, columns: StoreColumn[]): RowProblem[];
export function documentFromRows(rows: Array<Record<string, unknown>>, columns: StoreColumn[], newId: () => string,
  identity: { queryId: string; company: string; user?: string; at?: string; recipe?: Recipe | StoreRecipe | Profile | null }): StoreDocument;
export function documentStatus(doc: unknown, queryId: string, company: string): null | 'not-store' | 'other-query';
export function documentProblem(doc: unknown, queryId: string, company: string, tr?: (english: string, values?: Record<string, unknown>) => string): string;
/** Column rules. */
export const NUMBER_TYPES: string[];
export const DATE_TYPES: string[];
export function dateBound(text: string): { ok: boolean; days?: number; value?: string };
export function listValues(column: StoreColumn): Array<{ value: unknown; label: string }>;
export function ruleProblem(column: StoreColumn, value: unknown, today?: string): string;
/** Comment storage: the <data> block below the recipe block. */
export function readDataBlock(comment: string): Promise<null | { doc: StoreDocument | null; rev: number; hash: string; modified: boolean; error?: string }>;
export function writeDataBlock(comment: string, doc: StoreDocument): Promise<string>;
/** `comment` with its data block replaced by the one in `live` (the comment as stored now). */
export function keepLiveData(comment: string, live: string): string;
