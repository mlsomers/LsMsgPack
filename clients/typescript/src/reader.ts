// A MsgPack reader for all formats of the specification, with LsMsgPack's extensions (timestamps -1, DateTime 6, decimal 1, big integers -2).
// The schema-aware reader (decoder.ts) derives from it: array() and map() are the places it hooks into.

import { EndOfDataError, EscapeError, MsgPackError } from './errors.js';
import { generateRow, RepeatsToGenerate, rowOf } from './rows.js';
import type { Row } from './rows.js';
import { DecimalMode, decodeDecimal, nativeDate } from './values.js';

/** An extension type the reader does not know (as LsMsgPack's MsgPackExtension). */
export class MsgPackExtension {
  constructor(readonly type: number, readonly data: Uint8Array) {}
}

export interface ReaderOptions {
  /** Decimals (extension type 1): 'number' (default), 'string' (the text of decimal.ToString()), 'raw' (a MsgPackExtension) or a function of the text. */
  decimal?: DecimalMode;
  /** Arrays and maps nested deeper are refused (MsgPackOptions.MaxDepth), 256 by default. */
  maxDepth?: number;
}

const textDecoder = new TextDecoder('utf-8', { fatal: false });
const twoPow32 = 4294967296;

export class MsgPackReader {
  readonly bytes: Uint8Array;
  readonly view: DataView;
  pos: number;
  protected depth = 0;
  protected readonly maxDepth: number;
  protected readonly decimal: DecimalMode;
  /** Maps whose keys repeat are read by generated code (DecodeOptions.generateCode, set by the decoder). */
  protected generateCode = false;

  constructor(bytes: Uint8Array, options?: ReaderOptions, pos = 0) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.pos = pos;
    this.maxDepth = options?.maxDepth ?? 256;
    this.decimal = options?.decimal ?? 'number';
  }

  get remaining(): number {
    return this.bytes.length - this.pos;
  }

  /** The next byte, without reading it. */
  peek(): number {
    if (this.pos >= this.bytes.length) throw this.endOfData();
    return this.bytes[this.pos];
  }

  protected endOfData(): MsgPackError {
    return new EndOfDataError(this.pos);
  }

  /** Throws when fewer than count bytes are left (checked before anything is allocated for a length read from the data). */
  protected need(count: number): void {
    if (count > this.bytes.length - this.pos) throw this.endOfData();
  }

  protected u8(): number {
    if (this.pos >= this.bytes.length) throw this.endOfData();
    return this.bytes[this.pos++];
  }

  protected u16(): number {
    this.need(2);
    const v = this.view.getUint16(this.pos);
    this.pos += 2;
    return v;
  }

  protected u32(): number {
    this.need(4);
    const v = this.view.getUint32(this.pos);
    this.pos += 4;
    return v;
  }

  /** A 64 bit integer: a number when it is safe, otherwise a bigint (no precision is lost). */
  protected i64(signed: boolean): number | bigint {
    this.need(8);
    const hi = signed ? this.view.getInt32(this.pos) : this.view.getUint32(this.pos);
    const lo = this.view.getUint32(this.pos + 4);
    const pos = this.pos;
    this.pos += 8;
    const n = hi * twoPow32 + lo;
    if (Number.isSafeInteger(n)) return n;
    return signed ? this.view.getBigInt64(pos) : this.view.getBigUint64(pos);
  }

  /** A string of the given number of UTF-8 bytes. */
  str(length: number): string {
    this.need(length);
    const start = this.pos;
    this.pos += length;
    if (length <= 32) return shortString(this.bytes, start, length);
    return textDecoder.decode(this.bytes.subarray(start, start + length));
  }

  /** A copy, so the result does not keep the whole payload alive. */
  bin(length: number): Uint8Array {
    this.need(length);
    const result = this.bytes.slice(this.pos, this.pos + length);
    this.pos += length;
    return result;
  }

  /** Any value. */
  value(): unknown {
    const b = this.u8();
    if (b <= 0x7f) return b;
    if (b >= 0xe0) return b - 256;
    if (b >= 0xa0 && b <= 0xbf) return this.str(b & 0x1f);
    if (b >= 0x90 && b <= 0x9f) return this.array(b & 0x0f);
    if (b >= 0x80 && b <= 0x8f) return this.map(b & 0x0f);
    switch (b) {
      case 0xc0: return null;
      case 0xc2: return false;
      case 0xc3: return true;
      case 0xc4: return this.bin(this.u8());
      case 0xc5: return this.bin(this.u16());
      case 0xc6: return this.bin(this.u32());
      case 0xc7: { const n = this.u8(); return this.ext(this.i8(), n); }
      case 0xc8: { const n = this.u16(); return this.ext(this.i8(), n); }
      case 0xc9: { const n = this.u32(); return this.ext(this.i8(), n); }
      case 0xca: { this.need(4); const v = this.view.getFloat32(this.pos); this.pos += 4; return v; }
      case 0xcb: { this.need(8); const v = this.view.getFloat64(this.pos); this.pos += 8; return v; }
      case 0xcc: return this.u8();
      case 0xcd: return this.u16();
      case 0xce: return this.u32();
      case 0xcf: return this.i64(false);
      case 0xd0: return this.i8();
      case 0xd1: { this.need(2); const v = this.view.getInt16(this.pos); this.pos += 2; return v; }
      case 0xd2: { this.need(4); const v = this.view.getInt32(this.pos); this.pos += 4; return v; }
      case 0xd3: return this.i64(true);
      case 0xd4: return this.ext(this.i8(), 1);
      case 0xd5: return this.ext(this.i8(), 2);
      case 0xd6: return this.ext(this.i8(), 4);
      case 0xd7: return this.ext(this.i8(), 8);
      case 0xd8: return this.ext(this.i8(), 16);
      case 0xd9: return this.str(this.u8());
      case 0xda: return this.str(this.u16());
      case 0xdb: return this.str(this.u32());
      case 0xdc: return this.array(this.u16());
      case 0xdd: return this.array(this.u32());
      case 0xde: return this.map(this.u16());
      case 0xdf: return this.map(this.u32());
    }
    if (b === 0xc1) throw new EscapeError(this.pos - 1);
    throw new MsgPackError(`0x${b.toString(16)} is not a MsgPack type.`, this.pos - 1);
  }

  protected i8(): number {
    const v = this.u8();
    return v > 127 ? v - 256 : v;
  }

  /** The length of an array (its header is read), or -1 when the next value is not an array (nothing is read). */
  arrayLength(): number {
    const b = this.peek();
    if (b >= 0x90 && b <= 0x9f) { this.pos++; return this.count(b & 0x0f); }
    if (b === 0xdc) { this.pos++; return this.count(this.u16()); }
    if (b === 0xdd) { this.pos++; return this.count(this.u32()); }
    return -1;
  }

  /** The number of entries of a map (its header is read), or -1 when the next value is not a map (nothing is read). */
  mapLength(): number {
    const b = this.peek();
    if (b >= 0x80 && b <= 0x8f) { this.pos++; return this.count(b & 0x0f); }
    if (b === 0xde) { this.pos++; return this.count(this.u16()); }
    if (b === 0xdf) { this.pos++; return this.count(this.u32()); }
    return -1;
  }

  /** Every item takes at least a byte: a count beyond the rest of the data is refused before anything is allocated. */
  protected count(n: number): number {
    if (n > this.bytes.length - this.pos) throw this.endOfData();
    return n;
  }

  /** The next value is a map whose first key is "" (a type id: { "": typeId, ... }). Reads nothing. */
  startsWithTypeId(): boolean {
    const b = this.bytes[this.pos];
    let key: number;
    if (b >= 0x81 && b <= 0x8f) key = this.pos + 1;
    else if (b === 0xde) key = this.pos + 3;
    else if (b === 0xdf) key = this.pos + 5;
    else return false;
    const k = this.bytes[key];
    return k === 0xa0 || (k === 0xd9 && this.bytes[key + 1] === 0);
  }

  protected enter(): void {
    if (++this.depth > this.maxDepth) throw new MsgPackError(`The data is nested deeper than ${this.maxDepth} levels.`, this.pos);
  }

  protected array(n: number): unknown[] {
    this.count(n);
    this.enter();
    const result = new Array(n);
    for (let t = 0; t < n; t++) result[t] = this.value();
    this.depth--;
    return result;
  }

  /** A map with string keys becomes an object, other keys are converted to strings (as JSON does). */
  protected map(n: number): unknown {
    this.count(n);
    this.enter();
    let result: Record<string, unknown>;
    const first = this.generateCode && n > 1 ? this.keyOf() : undefined;
    if (first === undefined) this.entries((result = {}), 0, n, undefined);
    else {
      const row = first.rows === undefined ? undefined : rowOf(first.rows, n);
      if (row !== undefined) result = row.read(this);
      else {
        result = {};
        this.set(result, first.text);
        if (this.entries(result, 1, n, first) && ++first.repeats >= RepeatsToGenerate) generateRow(first, n);
      }
    }
    this.depth--;
    return result;
  }

  /** Reads the value of a key into the object. */
  private set(o: Record<string, unknown>, name: string): void {
    if (name === '__proto__') Object.defineProperty(o, name, { value: this.value(), writable: true, enumerable: true, configurable: true }); // an own property, as JSON.parse makes it
    else o[name] = this.value();
  }

  /**
   * Reads the entries from..n of a map into the object (internal: also what a generated row reader falls back to).
   * @param last the key before them
   * @returns whether every key was the one that followed the key before it the last time
   */
  entries(o: Record<string, unknown>, from: number, n: number, last: Key | undefined): boolean {
    let repeated = true;
    for (let t = from; t < n; t++) {
      const next = last === undefined ? undefined : last.next;
      if (next !== undefined && this.isNext(next)) { // the bytes are compared, not hashed
        last = next;
        this.set(o, next.text);
        continue;
      }
      repeated = false;
      const key = this.keyOf();
      if (last !== undefined) last.next = key;
      last = key;
      if (key !== undefined) this.set(o, key.text);
      else {
        const name = this.value();
        this.set(o, typeof name === 'string' ? name : String(name));
      }
    }
    return repeated;
  }

  /** A map key: a fixstr through the key cache, anything else as a value. */
  protected key(): unknown {
    const key = this.keyOf();
    return key === undefined ? this.value() : key.text;
  }

  /** The next value is this key (then it is read). */
  private isNext(key: Key): boolean {
    const bytes = this.bytes, p = this.pos, known = key.bytes, length = known.length;
    for (let t = 0; t < length; t++) if (known[t] !== bytes[p + t]) return false; // undefined beyond the end
    this.pos = p + length;
    return true;
  }

  /** A fixstr key of 1 to 31 bytes from the key cache, undefined for anything else (nothing is read). */
  private keyOf(): Key | undefined {
    const bytes = this.bytes, p = this.pos, b = bytes[p];
    if (b <= 0xa0 || b > 0xbf) return undefined;
    const end = p + 1 + (b & 0x1f);
    if (end > bytes.length) return undefined;
    let h = 0x811c9dc5; // FNV-1a
    for (let t = p; t < end; t++) h = Math.imul(h ^ bytes[t], 0x01000193);
    const slot = (h ^ (h >>> 16)) & (KeySlots - 1);
    let key = keys[slot];
    if (key !== undefined && key.bytes.length === end - p && this.isNext(key)) return key;
    this.pos = p + 1;
    key = { bytes: bytes.slice(p, end), text: this.str(end - p - 1), next: undefined, repeats: 0, rows: undefined };
    keys[slot] = key;
    return key;
  }

  protected ext(type: number, length: number): unknown {
    this.need(length);
    const start = this.pos;
    if (type === -1) return this.timestamp(length);
    this.pos += length;
    if (type === 6 && length === 8) return nativeDate(this.view, start); // LsMsgPack's DateTime (DateTimeFormat.Native)
    if (type === 1 && length === 16 && this.decimal !== 'raw') return decodeDecimal(this.bytes, start, this.decimal);
    if (type === -2) return bigIntOf(this.bytes, start, length);
    return new MsgPackExtension(type, this.bytes.slice(start, start + length));
  }

  /** The timestamp extension (type -1) as a Date (milliseconds: the nanoseconds below them are dropped). */
  protected timestamp(length: number): Date {
    const view = this.view;
    const p = this.pos;
    this.pos += length;
    switch (length) {
      case 4: return new Date(view.getUint32(p) * 1000);
      case 8: {
        const hi = view.getUint32(p);
        const lo = view.getUint32(p + 4);
        return new Date(((hi & 3) * twoPow32 + lo) * 1000 + Math.floor((hi >>> 2) / 1e6));
      }
      case 12: return new Date(Number(view.getBigInt64(p + 4)) * 1000 + Math.floor(view.getUint32(p) / 1e6));
    }
    throw new MsgPackError(`A timestamp of ${length} bytes is not valid.`, p);
  }

  /** Skips a value (its arrays and maps by their counts, nothing is made). */
  skip(): void {
    const bytes = this.bytes, view = this.view, end = bytes.length;
    let pos = this.pos, pending = 1;
    while (pending > 0) {
      if (pos >= end) throw new EndOfDataError(pos);
      const b = bytes[pos];
      pending--;
      if (b <= 0x7f || b >= 0xe0 || b === 0xc0 || b === 0xc2 || b === 0xc3) pos++;
      else if (b >= 0xa0 && b <= 0xbf) pos += 1 + (b & 0x1f);
      else if (b >= 0x90 && b <= 0x9f) { pos++; pending += b & 0x0f; }
      else if (b >= 0x80 && b <= 0x8f) { pos++; pending += 2 * (b & 0x0f); }
      else {
        const header = skipHeader[b];
        if (header === 0) {
          if (b === 0xc1) throw new EscapeError(pos);
          throw new MsgPackError(`0x${b.toString(16)} is not a MsgPack type.`, pos);
        }
        if (pos + header > end) throw new EndOfDataError(end);
        const n = header === 2 ? bytes[pos + 1] : header === 3 ? view.getUint16(pos + 1) : header === 5 ? view.getUint32(pos + 1) : 0;
        switch (b) {
          case 0xc4: case 0xc5: case 0xc6: case 0xd9: case 0xda: case 0xdb: pos += header + n; break; // bin, str
          case 0xc7: case 0xc8: case 0xc9: pos += header + 1 + n; break; // ext: the type byte after the length
          case 0xdc: case 0xdd: pos += header; pending += n; break;
          case 0xde: case 0xdf: pos += header; pending += 2 * n; break;
          default: pos += header; // numbers, fixext
        }
      }
    }
    if (pos > end) throw new EndOfDataError(end);
    this.pos = pos;
  }
}

/** The bytes of the header of each format that is not a fix type (0: not a MsgPack type); for bin, str and ext the payload follows. */
const skipHeader = new Uint8Array(256);
for (const [b, n] of [[0xc4, 2], [0xc5, 3], [0xc6, 5], [0xc7, 2], [0xc8, 3], [0xc9, 5], [0xca, 5], [0xcb, 9], [0xcc, 2], [0xcd, 3], [0xce, 5], [0xcf, 9], [0xd0, 2], [0xd1, 3], [0xd2, 5], [0xd3, 9],
  [0xd4, 3], [0xd5, 4], [0xd6, 6], [0xd7, 10], [0xd8, 18], [0xd9, 2], [0xda, 3], [0xdb, 5], [0xdc, 3], [0xdd, 5], [0xde, 3], [0xdf, 5]]) skipHeader[b] = n;

// The keys of maps read by name repeat (the property names of every object): the same bytes give the same string instance, which V8 has hashed and internalized
// when it was first used as a property name, so setting the property does not hash new text again (decodePlain of 100 invoices with names: 3.4 -> 1.6 ms).
const KeySlots = 1024; // a power of two
const keys: (Key | undefined)[] = new Array(KeySlots);

export interface Key {
  /** With the header. */
  readonly bytes: Uint8Array;
  readonly text: string;
  /** The key that followed it last: the maps of a list mostly have the same keys, then only the bytes are compared. */
  next: Key | undefined;
  /** As the first key of a map: how often the maps starting with it had the keys of the one before, since code was generated last. */
  repeats: number;
  /** As the first key of a map: the generated readers of such maps. */
  rows: Row[] | undefined;
}

// Short string values repeat within a payload and between payloads (descriptions, codes, names, cities): the same ASCII bytes give the same string instance.
// A hit costs a hash and a compare of the codes, less than making the string, and the repeats are one string in the heap (100 invoices: 4580 short strings, 1910 different).
const StringSlots = 4096; // a power of two
const stringHashes = new Int32Array(StringSlots);
const strings: string[] = new Array<string>(StringSlots).fill('');
/** An array of codes per length, reused: fromCharCode.apply takes the codes of one, so a miss allocates only the string. */
const codesOfLength: number[][] = [];
for (let n = 0; n <= 32; n++) codesOfLength.push(new Array<number>(n).fill(0));

/** A string of up to 32 bytes: ASCII through the cache, the codes in an array and one fromCharCode (+= per character was 25% slower, TextDecoder wins beyond 32). */
function shortString(bytes: Uint8Array, start: number, length: number): string {
  const end = start + length;
  let h = 0x811c9dc5 ^ length; // FNV-1a, with the length (4 bytes per multiply: no faster in a whole decode)
  for (let t = start; t < end; t++) h = Math.imul(h ^ bytes[t], 0x01000193);
  h ^= h >>> 15;
  const slot = h & (StringSlots - 1);
  const known = strings[slot];
  if (stringHashes[slot] === h && known.length === length) {
    let i = 0;
    while (i < length && known.charCodeAt(i) === bytes[start + i]) i++;
    if (i === length) return known;
  }
  const codes = codesOfLength[length];
  for (let i = 0; i < length; i++) {
    const c = bytes[start + i];
    if (c > 127) return shortText(bytes, start, end); // not cached: the compare is by codes
    codes[i] = c;
  }
  const s = String.fromCharCode.apply(null, codes);
  stringHashes[slot] = h;
  strings[slot] = s;
  return s;
}

/**
 * A string of up to 32 bytes with other characters than ASCII: sequences of 2 bytes, and of 3 without the ones that need more checks (E0, ED, EF: overlong forms, surrogates, a
 * byte order mark), in place; anything else, also what is not valid, by the TextDecoder (a call into the runtime and a view of the bytes, more than a short string costs).
 */
function shortText(bytes: Uint8Array, start: number, end: number): string {
  let units = 0;
  for (let t = start; t < end; t++) if ((bytes[t] & 0xc0) !== 0x80) units++;
  const codes = codesOfLength[units];
  let p = start;
  for (let i = 0; i < units; i++) {
    const c = p < end ? bytes[p] : 0xff;
    if (c < 0x80) {
      codes[i] = c;
      p++;
    } else if (c >= 0xc2 && c <= 0xdf && p + 1 < end && (bytes[p + 1] & 0xc0) === 0x80) {
      codes[i] = ((c & 0x1f) << 6) | (bytes[p + 1] & 0x3f);
      p += 2;
    } else if (c > 0xe0 && c < 0xef && c !== 0xed && p + 2 < end && (bytes[p + 1] & 0xc0) === 0x80 && (bytes[p + 2] & 0xc0) === 0x80) {
      codes[i] = ((c & 0x0f) << 12) | ((bytes[p + 1] & 0x3f) << 6) | (bytes[p + 2] & 0x3f);
      p += 3;
    } else return textDecoder.decode(bytes.subarray(start, end));
  }
  if (p !== end) return textDecoder.decode(bytes.subarray(start, end)); // more continuation bytes than the characters have
  return String.fromCharCode.apply(null, codes);
}

/** Extension type -2: a big-endian two's complement integer. */
export function bigIntOf(bytes: Uint8Array, start: number, length: number): bigint {
  let value = 0n;
  for (let t = start; t < start + length; t++) value = (value << 8n) | BigInt(bytes[t]);
  if (length > 0 && bytes[start] & 0x80) value -= 1n << BigInt(length * 8);
  return value;
}
