// Types for quill/highlight.mjs.
export type Lang = 'sql' | 'linq' | 'csharp';
export type TokenKind = 'keyword' | 'function' | 'string' | 'number' | 'comment' | 'quoted' | 'parameter' | 'type'
  | 'constant' | 'subquery' | 'alias' | 'field' | 'ident' | 'ws' | 'op';
export type Token = [kind: TokenKind, text: string];
export interface TokenOptions {
  /** SQL: Constants.Name is one constant token, {SubQuery} one subquery token. */
  baq?: boolean;
  /** SQL: the host's table aliases; alias.Field (or [Alias].[Field]) becomes alias and field tokens. */
  aliases?: string[];
  /** SQL: false to ignore the aliases the text declares (FROM Erp.Part p); by default they count too. */
  declared?: boolean;
}
export interface HighlightOptions extends TokenOptions {
  /** The class prefix (default 'tk-'): a keyword is <span class="tk-keyword">. */
  prefix?: string;
}
/** The text's tokens; joined, their texts are the text exactly. */
export function tokens(text: string, lang: Lang, options?: TokenOptions): Token[];
/** The text as escaped HTML, a span per colored token. */
export function highlight(text: string, lang: Lang, options?: HighlightOptions): string;
