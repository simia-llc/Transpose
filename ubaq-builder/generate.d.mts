// Types for ubaq-builder/generate.mjs.
import type { Description, Parameter, Recipe, StoreRecipe } from './recipe.d.mts';
import type { ExecutionParameter, Row, Templates } from './host.d.mts';
import type { Derived } from './derive.d.mts';

export interface Built {
  identity: Recipe['identity'];
  designer: Record<string, Row[]>;
  directives: Array<{ method: string; type: number; name: string; group: string; description: string; body: string; code: string }>;
}
export function generate(recipe: Recipe | StoreRecipe, description: Description | null, templates: Templates, newId: () => string, comment?: string): Promise<{ ubaqs: Built[] }>;
/** The store's directive code. */
export function storeGetListCode(recipe: StoreRecipe, u: unknown): string;
export function storeUpdateCode(recipe: StoreRecipe, u: unknown): string;
export function storeGetNewCode(recipe: StoreRecipe, u: unknown): string;
export const STORE_ASSEMBLIES: string[];
