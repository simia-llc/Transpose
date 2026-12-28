// Types for ubaq-builder/stamp.mjs.
import type { Description, Parameter, Recipe } from './recipe.d.mts';
import type { ExecutionParameter, Row, Templates } from './host.d.mts';

/** The header a query the builder makes now carries; markers.mjs HEADERS has every one it recognizes. */
export const HEADER: string;
export function signatureLines(description: Description): string[];
export function signatureHash(description: Description): Promise<string>;
export function sha256(text: string): Promise<string>;
export function canonical(recipe: Recipe): Recipe;
export function readBlock(comment: string): Promise<{ notes: string; recipe: Recipe | null; hash: string; modified: boolean; version: number; error?: string }>;
export function writeBlock(comment: string, recipe: Recipe): Promise<string>;
export function drift(recipe: Recipe, description: Description): { same: boolean; added: string[]; removed: string[]; changed: Array<{ was: string; now: string }>; shapes: unknown[] };

