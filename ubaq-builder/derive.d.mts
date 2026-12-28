// Types for ubaq-builder/derive.mjs.
import type { Description, Parameter, Recipe } from './recipe.d.mts';
import type { ExecutionParameter, Row, Templates } from './host.d.mts';

export interface Derived {
  identity: Recipe['identity']; mode: 'single' | 'rows' | 'nameValue'; rowsFrom: string | null;
  parameters: Array<{ id: string; type: string; format: string; label: string; mandatory: boolean; default: string; from: string }>;
  columns: Array<{ name: string; type: string; format: string; label: string; from: string | null; field: string | null }>;
  sideTables: { ExecutionInfo: string[]; Errors: string[] };
}
export function derive(recipe: Recipe, description: Description): { ubaqs: Derived[] };

