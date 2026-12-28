// Types for ubaq-builder/sources.mjs.
import type { Description, Parameter, Recipe, StoreRecipe, StoreDescription } from './recipe.d.mts';
import type { ExecutionParameter, Row, Templates } from './host.d.mts';

export interface DescribeQuery { rows: Record<string, Row[]>; parameters: ExecutionParameter[]; }
export const SOURCES: {
  function: {
    kind: 'function';
    describe(args: { library: string; function: string; company: string }): DescribeQuery;
    read(rows: Row[], args: { library: string; function: string }): Description;
    tablesetOf(parameter: Parameter): { boName: string; typeName: string } | null;
    invoke(description: Description, args: string[]): string;
  };
  store: {
    kind: 'store';
    describe(recipe: StoreRecipe): StoreDescription;
  };
};
export function builtQueriesQuery(company: string): DescribeQuery;
export function readBuiltQueries(rows: Row[]): Array<{ queryId: string; description: string; comment: string }>;
export function csString(s: string): string;

