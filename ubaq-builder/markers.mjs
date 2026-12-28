// The UBAQ Builder (ubaq-builder/markers.mjs): the names a built query carries, and how they are recognized.
//
// A query is built under one naming profile, chosen by its recipe and kept for good. A recipe without `naming` uses
// the legacy profile, the older marker format: regenerating such a query gives the same bytes as before (its directive
// names, group, comment header, generated C#, FileStore document name, Row column and document key). A recipe the
// builder makes now has `naming: 'ubaq-builder'`. Both profiles' markers are recognized forever. This is the one module
// that spells the older format's names.

/** The `naming` value of a recipe the builder makes now. */
export const NAMING = 'ubaq-builder';

const NOTES = '\nNotes you write above the block are kept.';

// `id` starts every local and helper the generated C# declares (`ubRow`, `ubStoreRead`…): generate.mjs writes it into
// each template, so both profiles' code comes from the same templates and nothing is renamed afterwards.

/** The names of a query the builder makes now. */
export const UBAQ_BUILDER = Object.freeze({
  naming: NAMING,
  id: 'ub',
  header: 'Built with the UBAQ Builder. Edit it in the builder; the block below is regenerated.' + NOTES,
  builtBy: 'the UBAQ Builder',
  directivePrefix: 'UBAQ Builder', group: 'UBAQ Builder',
  storePrefix: 'UbaqBuilder.store.v',
  rowColumn: 'BuilderRow',
  versionKey: 'ubaqBuilder',
  signatureQuery: 'UbaqBuilderSignature', signatureDescription: 'UBAQ Builder signature (not saved)',
  regenerating: '// UBAQ Builder: regenerating; the next Generate writes this directive again.\n',
  retired: '// UBAQ Builder: retired; the recipe no longer has this method. Generate enables it again if the recipe does.\n',
});

/** The older marker format: the names of a query built in it, kept as data so such queries are recognized and
 *  regenerated unchanged. Its C# identifiers start with this profile's `id`. */
export const LEGACY = Object.freeze({
  naming: 'jig',
  id: 'jig',
  header: 'Built with Jig. Edit it in the builder; the block below is regenerated.' + NOTES,
  builtBy: 'Jig',
  directivePrefix: 'Jig', group: 'Jig',
  storePrefix: 'Jig.store.v',
  rowColumn: 'JigRow',
  versionKey: 'jig',
  signatureQuery: 'JigSignature', signatureDescription: 'Jig signature (not saved)',
  regenerating: '// Jig: regenerating; the next Generate writes this directive again.\n',
  retired: '// Jig: retired; the recipe no longer has this method. Generate enables it again if the recipe does.\n',
});

/** Every profile, the current one first. */
export const PROFILES = Object.freeze([UBAQ_BUILDER, LEGACY]);

/** The profile a recipe is built under: the current one only when the recipe says so. */
export const profileOf = recipe => (recipe && recipe.naming === NAMING ? UBAQ_BUILDER : LEGACY);
/** A profile, or the profile of a recipe. */
const asProfile = x => (PROFILES.includes(x) ? x : profileOf(x));

/** The recipe under `profile` (or the profile of another recipe): `naming` set, or left out for the legacy profile. */
export function withNaming(recipe, profile) {
  const { naming, ...rest } = recipe || {};
  return asProfile(profile) === UBAQ_BUILDER ? { ...rest, naming: NAMING } : rest;
}

// ---- the comment ------------------------------------------------------------------------------

/** Every header the builder has written above the recipe block. */
export const HEADERS = Object.freeze(PROFILES.map(p => p.header));
/** `text` without the builder's header (either one, once each): the user's notes. */
export function stripHeaders(text) {
  let t = String(text ?? '');
  for (const h of HEADERS) { const k = t.indexOf(h); if (k >= 0) t = t.slice(0, k) + t.slice(k + h.length); }
  return t;
}
/** The recipe block: `<recipe v="N" hash="sha256:…">…</recipe>`, the same under every profile. */
export const RECIPE_BLOCK = /<recipe v="(\d+)" hash="([^"]*)">\r?\n?([\s\S]*?)\r?\n?<\/recipe>/;

// ---- the directives ---------------------------------------------------------------------------

/** A directive's name: "<prefix> <method>". */
export const directiveName = (method, of) => `${asProfile(of).directivePrefix} ${method}`;
/** The method a builder directive's name stands for ('' when the name isn't one), under either profile. */
export function directiveMethod(name) {
  const s = String(name ?? '');
  for (const p of PROFILES) if (s.startsWith(p.directivePrefix + ' ') && s.length > p.directivePrefix.length + 1) return s.slice(p.directivePrefix.length + 1);
  return '';
}
/** Whether a directive is one the builder wrote, under either profile. */
export const isBuilderDirective = name => directiveMethod(name) !== '';
/** Whether a directive group is the builder's, under either profile. */
export const isBuilderGroup = group => PROFILES.some(p => p.group === String(group ?? ''));
/** The "Built by …" line at the top of a directive's code or in its description: { profile, version }, or null. */
export function builtBy(text) {
  for (const p of PROFILES) {
    const m = new RegExp('Built by ' + p.builtBy.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + ' (\\d+)\\b').exec(String(text ?? ''));
    if (m) return { profile: p, version: Number(m[1]) };
  }
  return null;
}

// ---- the store ----------------------------------------------------------------------------------

/** A store's FileStore document name: "<prefix><version>.<company>.<queryId>.json". */
export const storeFileName = (version, company, queryId, of) => `${asProfile(of).storePrefix}${version}.${company}.${queryId}.json`;
/** What a FileStore name says, under either profile: { profile, version, company, queryId }, or null. The company and
 *  query ID can't hold a dot, so the name splits at them. */
export function readStoreName(name) {
  const s = String(name ?? '');
  for (const p of PROFILES) {
    if (!s.startsWith(p.storePrefix)) continue;
    const m = /^(\d+)\.([^.]+)\.([^.]+)\.json$/.exec(s.slice(p.storePrefix.length));
    if (m) return { profile: p, version: Number(m[1]), company: m[2], queryId: m[3] };
  }
  return null;
}
/** A store document's format version, from either profile's key (undefined when it has neither). */
export const documentVersion = doc => (doc && typeof doc === 'object' ? doc[UBAQ_BUILDER.versionKey] ?? doc[LEGACY.versionKey] : undefined);
/** Every Row column name: the read-only "<id>:<rev>" column of a store that shows one. */
export const ROW_COLUMNS = Object.freeze(PROFILES.map(p => p.rowColumn));

// ---- the host ----------------------------------------------------------------------------------

/** Whether the host's checkQueryId() answer says the query was built with the builder. `builder` is the field; a host
 *  written for the older marker format answers under that format's field, which is read the same way. */
export const builtWithBuilder = found => !!(found && (found.builder ?? found.jig));
