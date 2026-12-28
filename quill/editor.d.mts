// Types for quill/editor.mjs.
import type { Lang, Token } from './highlight.mjs';
import type { Schema, SqlContext } from './complete.mjs';

export const INDENT: string;
export interface Edit { from: number; to: number; text: string; start: number; end: number; }
export interface Statement { start: number; end: number; stop: number; }
export interface Target { text: string; start: number; end: number; }

export function lineCol(text: string, offset: number): { line: number; col: number };
export function offsetAt(text: string, line: number, col: number): number;
export function lineCount(text: string): number;
export function lineRange(text: string, start: number, end?: number): { from: number; to: number };
export function commentMarker(lang: Lang): '--' | '//';
export function commentLines(text: string, start: number, end: number, lang: Lang): Edit | null;
export function indentLines(text: string, start: number, end: number, outdent?: boolean): Edit | null;
export function newlineIndent(text: string, caret: number, lang: Lang): string;
export function statements(text: string, lang: Lang): Statement[];
export function statementAt(text: string, caret: number, lang: Lang): Target;
export function targetOf(text: string, start: number, end: number, lang: Lang): Target;
export function formatSql(sql: string): string;
export function completeTrigger(text: string, caret: number, typed: string | null, lang: Lang): { explicit: boolean } | null;
export function kindTile(kind: string, lang: Lang): { kind: string; letter: string };
export function placePopup(box: { x: number; y: number; lineH: number; w: number; h: number; viewW: number; viewH: number; margin?: number }):
  { left: number; top: number; above: boolean; maxHeight: number | null };

/** What the editor asks the host for schema: complete()'s schema now, and a way to load a table's columns. */
export interface SchemaProvider {
  forComplete(): Schema;
  columns?(dbSet: string): Promise<unknown>;
}
export interface EditorOptions {
  lang?: Lang;
  schema?: SchemaProvider | null;
  /** The host's SQL context, or a function returning it (asked at each keystroke). */
  context?: SqlContext | (() => SqlContext) | null;
  /** Translates every string the editor shows (default: the English). */
  t?: ((english: string) => string) | null;
  /** Where the completion list goes (default: the editor's <dialog>, else <body>). */
  popupParent?: HTMLElement | (() => HTMLElement | null) | null;
  onRun?: () => void;
  onCheck?: () => void;
  onFormat?: () => void;
  onChange?: (text: string) => void;
  onCursor?: (pos: { line: number; col: number; start: number; end: number }) => void;
}
export class Editor {
  constructor(host: HTMLElement, options?: EditorOptions);
  readonly host: HTMLElement;
  readonly input: HTMLTextAreaElement;
  schema: SchemaProvider | null;
  context: SqlContext | (() => SqlContext) | null;
  t: (english: string) => string;
  value: string;
  lang: Lang;
  readOnly: boolean;
  scroll: { top: number; left: number };
  focus(): void;
  selection(): { start: number; end: number };
  position(): { line: number; col: number };
  setCursor(pos: number): void;
  insert(text: string): void;
  target(): Target;
  toggleComment(): boolean;
  clear(): boolean;
  /** SQL only: formats the selection or the statement under the caret. */
  format(): boolean;
  /** Underlines a server error (1-based span in the text that was sent, which starts at base); null clears it. */
  markError(span: { line: number; col: number; length?: number } | null, base?: number): void;
  /** Re-colors, after the host's context changed. */
  refresh(): void;
  /** Removes the completion list and the document/window listeners. */
  destroy(): void;
  popupParent: HTMLElement | (() => HTMLElement | null) | null;
}
export type { Token };
