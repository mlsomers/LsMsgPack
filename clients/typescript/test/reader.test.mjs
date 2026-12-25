// The MsgPack reader against @msgpack/msgpack (every format), and data that ends early or nests too deep.
import assert from 'node:assert';
import { test } from 'node:test';
import { encode as reference, decode } from '@msgpack/msgpack';
import { Decoder, encode, MsgPackError, MsgPackExtension, MsgPackReader } from '../dist/index.js';

const read = (bytes) => new MsgPackReader(bytes).value();

test('every format reads as @msgpack/msgpack reads it', () => {
  const values = [
    0, 1, 127, 128, 255, 256, 65535, 65536, 4294967295, 4294967296, Number.MAX_SAFE_INTEGER,
    -1, -32, -33, -128, -129, -32768, -32769, -2147483648, -2147483649, Number.MIN_SAFE_INTEGER,
    0.5, -1.25, 1e300, true, false, null,
    '', 'a', 'x'.repeat(31), 'x'.repeat(32), 'x'.repeat(33), 'é'.repeat(16), 'x'.repeat(31) + 'é', 'x'.repeat(255), 'x'.repeat(256), 'x'.repeat(70000), 'héllo wörld €', '😀'.repeat(20),
    new Uint8Array([1, 2, 3]), new Uint8Array(300), new Uint8Array(70000),
    [], [1, [2, [3]]], new Array(20).fill(7), new Array(70000).fill(1),
    {}, { a: 1, b: { c: [true, null] } }, Object.fromEntries(Array.from({ length: 20 }, (_, t) => ['k' + t, t])),
  ];
  for (const value of values) {
    const bytes = reference(value);
    assert.deepStrictEqual(read(bytes), decode(bytes), `${JSON.stringify(value)?.slice(0, 40)}`);
  }
});

test('float32', () => {
  assert.strictEqual(read(new Uint8Array([0xca, 0x3f, 0xc0, 0x00, 0x00])), 1.5);
});

test('64 bit integers: a number when safe, otherwise a bigint', () => {
  assert.strictEqual(read(new Uint8Array([0xcf, 0, 0, 0, 0, 0, 0, 0, 5])), 5);
  assert.strictEqual(read(new Uint8Array([0xd3, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xfe])), -2);
  assert.strictEqual(read(new Uint8Array([0xcf, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff])), 18446744073709551615n);
  assert.strictEqual(read(new Uint8Array([0xd3, 0x80, 0, 0, 0, 0, 0, 0, 0])), -9223372036854775808n);
});

test('extensions: timestamps, big integers, unknown types', () => {
  assert.deepStrictEqual(read(reference(new Date(Date.UTC(2026, 9, 13, 12, 0, 0)))), new Date(Date.UTC(2026, 9, 13, 12, 0, 0)));
  assert.deepStrictEqual(read(reference(new Date(Date.UTC(2026, 9, 13, 12, 0, 0, 789)))), new Date(Date.UTC(2026, 9, 13, 12, 0, 0, 789)));
  assert.deepStrictEqual(read(reference(new Date(-62135596800000))), new Date(-62135596800000), 'DateTime.MinValue (timestamp 96)');
  assert.deepStrictEqual(read(reference(new Date(-1500))), new Date(-1500), 'before 1970: the seconds round down, the nanoseconds are added');
  assert.strictEqual(read(new Uint8Array([0xd4, 0xfe, 0xff])), -1n);
  assert.strictEqual(read(new Uint8Array([0xd5, 0xfe, 0x00, 0x80])), 128n);
  assert.strictEqual(read(new Uint8Array([0xd5, 0xfe, 0x80, 0x00])), -32768n);
  const unknown = read(new Uint8Array([0xc7, 3, 9, 1, 2, 3]));
  assert.ok(unknown instanceof MsgPackExtension);
  assert.strictEqual(unknown.type, 9);
  assert.deepStrictEqual(unknown.data, new Uint8Array([1, 2, 3]));
});

/** LsMsgPack's DateTime (extension type 6): .NET's DateTime.ToBinary(), the Kind in the top 2 bits and the ticks (100 ns since 0001-01-01), big-endian. */
function nativeDate(kind, ticks) {
  const bits = (BigInt(kind) << 62n) | BigInt(ticks);
  const bytes = new Uint8Array(10);
  bytes[0] = 0xd7;
  bytes[1] = 6;
  new DataView(bytes.buffer).setBigUint64(2, bits);
  return bytes;
}

const ticksOf = (ms) => (BigInt(ms) + 62135596800000n) * 10000n;

test('extension type 6: LsMsgPack\'s DateTime (DateTimeFormat.Native)', () => {
  const moment = Date.UTC(2026, 10, 17, 10, 0, 0, 123);
  assert.deepStrictEqual(read(nativeDate(1, ticksOf(moment) + 4567n)), new Date(moment), 'Utc: the moment, the ticks below a millisecond dropped');
  assert.deepStrictEqual(read(nativeDate(0, ticksOf(moment))), new Date(moment), 'Unspecified: the clock time as UTC');
  assert.deepStrictEqual(read(nativeDate(2, ticksOf(moment))), new Date(moment), 'Local: the ticks in UTC');
  assert.deepStrictEqual(read(nativeDate(3, ticksOf(moment))), new Date(moment), 'Local in the ambiguous hour of a DST change');
  assert.deepStrictEqual(read(nativeDate(0, 0n)), new Date(-62135596800000), 'DateTime.MinValue');
  assert.deepStrictEqual(read(nativeDate(1, 3155378975999999999n)), new Date(253402300799999), 'DateTime.MaxValue');
  assert.deepStrictEqual(read(nativeDate(2, (1n << 62n) - 36000000000n)), new Date(-62135596800000 - 3600000), 'Local just after MinValue east of Greenwich: the UTC ticks wrapped');
  for (let ms = -62135596800000; ms < 253402300799999; ms += 7919000000001) // exact to the millisecond over the range (the ticks do not fit in a double)
    assert.deepStrictEqual(read(nativeDate(1, ticksOf(ms) + 9999n)), new Date(ms));
});

test('data that ends early throws a MsgPackError (every prefix)', () => {
  const bytes = reference({ name: 'x'.repeat(40), list: [1, 300, 70000, 5000000000, -5, 1.5], bin: new Uint8Array(20), when: new Date(1000), nested: { a: [null, true] } });
  for (let length = 0; length < bytes.length; length++)
    assert.throws(() => read(bytes.subarray(0, length)), MsgPackError, `${length} of ${bytes.length} bytes`);
});

test('a length beyond the data is refused before anything is allocated', () => {
  assert.throws(() => read(new Uint8Array([0xdd, 0x7f, 0xff, 0xff, 0xff])), /Unexpected end of data/);
  assert.throws(() => read(new Uint8Array([0xdf, 0x7f, 0xff, 0xff, 0xff])), /Unexpected end of data/);
  assert.throws(() => read(new Uint8Array([0xc6, 0x7f, 0xff, 0xff, 0xff])), /Unexpected end of data/);
});

test('nesting deeper than maxDepth is refused', () => {
  const deep = new Uint8Array(300).fill(0x91);
  assert.throws(() => read(deep), /nested deeper than 256/);
  assert.throws(() => new MsgPackReader(new Uint8Array([0x91, 0x91, 0x91, 0xc0]), { maxDepth: 2 }).value(), /nested deeper than 2/);
  assert.deepStrictEqual(new MsgPackReader(new Uint8Array([0x91, 0x91, 0xc0]), { maxDepth: 2 }).value(), [[null]]);
});

test('a byte that is not a MsgPack type', () => {
  assert.throws(() => read(new Uint8Array([0xc1])), /not a MsgPack type/);
});

test('map keys: the same text for the same bytes, also for keys that share a slot of the key cache', () => {
  const keys = [];
  for (let t = 0; t < 3000; t++) keys.push((t % 7 === 0 ? 'é' : '') + t.toString(36).repeat(1 + (t % 9)).slice(0, 31));
  keys.push('constructor', 'x'.repeat(31), 'y'.repeat(31));
  const maps = [];
  for (let t = 0; t < keys.length; t += 10) maps.push(Object.fromEntries(keys.slice(t, t + 10).map((k, i) => [k, i])));
  const bytes = reference(maps);
  for (let round = 0; round < 2; round++) assert.deepStrictEqual(read(bytes), decode(bytes), `round ${round}`);
});

test('short strings: the same text for the same bytes through the string cache, also for strings of one length with the same hash', () => {
  const strings = ['k000z8j8', 'k001d562']; // the same hash in shortString: the cached one is compared before it is used
  for (let t = 0; t < 6000; t++) strings.push((t % 5 === 0 ? 'ü' : '') + t.toString(36).repeat(1 + (t % 11)).slice(0, 32)); // more than its slots, non-ASCII ones are not cached
  const bytes = reference([...strings, ...strings.slice().reverse(), 'k000z8j8', 'k001d562', 'k000z8j8']);
  for (let round = 0; round < 2; round++) assert.deepStrictEqual(read(bytes), decode(bytes), `round ${round}`);
});

// maps whose keys repeat are read by generated code after a number of them (rows.ts): the same objects as the loop makes
const rowsOf = (count, row) => encode(Array.from({ length: count }, (_, i) => row(i)));
const readBoth = (bytes) => {
  const generated = new Decoder().decodePlain(bytes), loop = new Decoder({ generateCode: false }).decodePlain(bytes);
  assert.strictEqual(JSON.stringify(generated), JSON.stringify(loop)); // also the order of the properties
  return generated;
};

test('a list of objects with the same keys', () => {
  const row = (i) => ({ RowId: i, LongerPropertyName: `text ${i}`, 'Größe': i / 4, Inner: { X: i, Y: -i } });
  assert.deepStrictEqual(readBoth(rowsOf(2000, row)), Array.from({ length: 2000 }, (_, i) => row(i)));
});

test('a list of objects whose keys change after the code was generated', () => {
  const shapes = [(i) => ({ MixId: i, A: 1, B: 2 }), (i) => ({ MixId: i, A: 1, C: 3 }), (i) => ({ MixId: i, A: 1 }), (i) => ({ MixId: i, Z: 1, B: { MixId: i, A: 1, B: i } }), (i) => ({ MixId: i, A: 1, BB: 2 })];
  const row = (i) => (i < 1000 ? shapes[0](i) : shapes[(i >> (i & 3)) % shapes.length](i));
  assert.deepStrictEqual(readBoth(rowsOf(4000, row)), Array.from({ length: 4000 }, (_, i) => row(i)));
});

test('repeated keys that are not a plain literal: __proto__, a key twice, a key that is not a string', () => {
  for (const key of [[0xa9, ...Buffer.from('__proto__')], [0xa2, 0x50, 0x69], [5]]) {
    const row = [0x82, 0xa2, 0x50, 0x69, 1, ...key, 2]; // { "Pi": 1, <key>: 2 }
    const values = readBoth(Uint8Array.from([0xdc, 1000 >> 8, 1000 & 0xff, ...Array.from({ length: 1000 }, () => row).flat()]));
    assert.strictEqual(Object.getPrototypeOf(values[999]), Object.prototype);
    assert.strictEqual(values[999].Pi, key[0] === 0xa2 ? 2 : 1);
    assert.strictEqual(Object.keys(values[999]).length, key[0] === 0xa2 ? 1 : 2);
  }
});

test('truncated data in generated code', () => {
  const bytes = rowsOf(1000, (i) => ({ CutId: i, Name: 'name', Value: 1.5 }));
  readBoth(bytes);
  for (let cut = 1; cut < 60; cut++)
    for (const generateCode of [true, false]) assert.throws(() => new Decoder({ generateCode }).decodePlain(bytes.subarray(0, bytes.length - cut)), /end|data/i);
});

test('short strings with other characters than ASCII, also invalid UTF-8, are what TextDecoder makes of them', () => {
  const read = (bytes) => new MsgPackReader(Uint8Array.from([0xa0 | bytes.length, ...bytes])).value();
  const decoder = new TextDecoder();
  for (const text of ['wörld', 'é', 'Ωμέγα', '日本語', '\u0800\u1000\uffff\ud7ff\ue000', '😀', 'a😀é', '\ufeffbom', 'a\ufeffb', '\u0080\u07ff']) {
    const bytes = new TextEncoder().encode(text);
    assert.strictEqual(read(bytes), decoder.decode(bytes));
  }
  for (let a = 0x80; a < 0x100; a++)
    for (const rest of [[], [0x80], [0xbf], [0x41], [0x80, 0x80], [0xbf, 0x41], [0xa0, 0x80], [0x80, 0x80, 0x80], [0xa0, 0x80, 0xc3]])
      for (const bytes of [[a, ...rest], [0x41, a, ...rest, 0x42]]) assert.strictEqual(read(bytes), decoder.decode(Uint8Array.from(bytes)), String(bytes));
});
