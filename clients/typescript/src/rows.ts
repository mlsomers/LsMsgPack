// Generated readers for maps read by name whose keys repeat (the objects of a list without the indexed schema): the keys are compared as constants and the object is made
// at once, as a literal, instead of a hash and a store by a variable name per property.

import type { Key, MsgPackReader } from './reader.js';

/** Reads the maps of n entries with these keys (the header and the first key are read). */
export interface Row {
  readonly count: number;
  readonly names: string[];
  readonly read: (r: MsgPackReader) => Record<string, unknown>;
}

/** Maps with the same keys before code is generated for them: generating and compiling it costs about what it saves on that many. */
export const RepeatsToGenerate = 256;
const MaxProperties = 64;
const MaxRowsPerKey = 4;
const MaxRows = 256; // of all keys: data with ever new keys does not fill the memory with code
let made = 0;
let codeAllowed = true; // false once new Function failed (Content-Security-Policy without 'unsafe-eval')

export function rowOf(rows: Row[], n: number): Row | undefined {
  for (let t = 0; t < rows.length; t++) if (rows[t].count === n) return rows[t];
  return undefined;
}

/** Generates the reader for the maps of n entries that start with the key, the others are the ones that followed. */
export function generateRow(first: Key, n: number): void {
  first.repeats = 0;
  if (!codeAllowed || n > MaxProperties || made >= MaxRows || (first.rows !== undefined && first.rows.length >= MaxRowsPerKey)) return;
  const keys = [first];
  while (keys.length < n) {
    const next = keys[keys.length - 1].next;
    if (next === undefined) return;
    keys.push(next);
  }
  const names = keys.map((k) => k.text);
  if (names.includes('__proto__') || new Set(names).size !== n) return; // a literal would set the prototype
  if (first.rows?.some((row) => row.count === n && row.names.every((name, t) => name === names[t]))) return; // it was not the one tried first
  let code = 'return function readRow(r) {\nconst b = r.bytes, view = r.view, v0 = r.value();\nlet p;\n';
  for (let t = 1; t < n; t++) {
    const bytes = keys[t].bytes, length = bytes.length, tests = [`p + ${length} > b.length`];
    let i = 0;
    for (; i + 4 <= length; i += 4) tests.push(`view.getInt32(p + ${i}) !== ${(bytes[i] << 24) | (bytes[i + 1] << 16) | (bytes[i + 2] << 8) | bytes[i + 3]}`);
    for (; i < length; i++) tests.push(`b[p + ${i}] !== ${bytes[i]}`);
    code += `p = r.pos;\nif (${tests.join(' || ')}) return other(r, [${names.slice(0, t).map((_, k) => `v${k}`).join(', ')}]);\nr.pos = p + ${length};\nconst v${t} = r.value();\n`;
  }
  code += `return { ${names.map((name, t) => `${JSON.stringify(name)}: v${t}`).join(', ')} };\n};`;
  const rows = first.rows ??= [];
  /** Another key than the last time: the object with the values read so far, the rest by the loop. */
  const other = (r: MsgPackReader, values: unknown[]): Record<string, unknown> => {
    const o: Record<string, unknown> = {};
    for (let t = 0; t < values.length; t++) o[names[t]] = values[t];
    rows.push(rows.splice(rows.indexOf(row), 1)[0]); // another row of as many entries is tried first the next time
    if (r.entries(o, values.length, n, keys[values.length - 1]) && ++first.repeats >= RepeatsToGenerate) generateRow(first, n);
    return o;
  };
  let row: Row;
  try {
    row = { count: n, names, read: (new Function('other', code) as (o: typeof other) => Row['read'])(other) };
  } catch {
    codeAllowed = false;
    return;
  }
  rows.push(row);
  made++;
}
