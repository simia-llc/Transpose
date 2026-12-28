// Types for ubaq-builder/markers.mjs: the names a built query carries, under each naming profile, and their recognition.
import type { Recipe, StoreRecipe } from './recipe.d.mts';

export interface Profile {
  /** The recipe's `naming` value ('jig' stands for a recipe without one). */
  naming: 'ubaq-builder' | 'jig';
  /** The header above the recipe block in the query's comment. */
  header: string;
  /** Who the "Built by … <version>" lines name. */
  builtBy: string;
  directivePrefix: string;
  group: string;
  /** A store's FileStore document name starts with this, then the format version. */
  storePrefix: string;
  /** The Row column's name. */
  rowColumn: string;
  /** The key of a store document's format version. */
  versionKey: string;
  signatureQuery: string;
  signatureDescription: string;
  /** The prefix of every local and helper the generated C# declares ('ub', or 'jig' for the legacy profile). */
  id: 'ub' | 'jig';
  /** The code an emptied directive holds while it's regenerated. */
  regenerating: string;
  /** The code a disabled directive holds when the recipe no longer generates its method. */
  retired: string;
}
type Named = Recipe | StoreRecipe | Profile | null | undefined;

export const NAMING: 'ubaq-builder';
export const UBAQ_BUILDER: Profile;
/** The older marker format's names, kept so its queries are recognized and regenerated unchanged. */
export const LEGACY: Profile;
export const PROFILES: readonly Profile[];
export function profileOf(recipe: Recipe | StoreRecipe | null | undefined): Profile;
export function withNaming<R extends Recipe | StoreRecipe>(recipe: R, profile: Named): R;
export const HEADERS: readonly string[];
export function stripHeaders(text: string): string;
export const RECIPE_BLOCK: RegExp;
export function directiveName(method: string, of: Named): string;
export function directiveMethod(name: string): string;
export function isBuilderDirective(name: string): boolean;
export function isBuilderGroup(group: string): boolean;
export function builtBy(text: string): { profile: Profile; version: number } | null;
export function storeFileName(version: number, company: string, queryId: string, of: Named): string;
export function readStoreName(name: string): { profile: Profile; version: number; company: string; queryId: string } | null;
export function documentVersion(doc: unknown): number | undefined;
export const ROW_COLUMNS: readonly string[];
export function builtWithBuilder(found: { builder?: boolean; jig?: boolean } | null | undefined): boolean;
