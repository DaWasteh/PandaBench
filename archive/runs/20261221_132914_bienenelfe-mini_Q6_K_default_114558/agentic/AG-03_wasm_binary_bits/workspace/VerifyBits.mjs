import fs from 'node:fs';

const raw = fs.readFileSync('module.bits', 'utf8');
const lines = raw.split(/\r?\n/);
const showHex = process.argv.includes('--hexdump');

const bits = [];
const bitLines = [];
for (let li = 0; li < lines.length; li++) {
  const line = lines[li];
  const hashIdx = line.indexOf('#');
  const code = hashIdx >= 0 ? line.slice(0, hashIdx) : line;
  let lineBitCount = 0;
  for (let ci = 0; ci < code.length; ci++) {
    const ch = code[ci];
    if (ch === ' ' || ch === '\t') continue;
    if (ch !== '0' && ch !== '1') {
      console.error(`BIT_FORMAT_ERROR at line ${li + 1}, col ${ci + 1}: forbidden character '${ch}'. Only '0', '1', whitespace, and '# comments' are allowed.`);
      process.exit(1);
    }
    bits.push(ch);
    bitLines.push(li + 1);
    lineBitCount++;
  }
  if (lineBitCount > 0 && lineBitCount % 8 !== 0) {
    console.error(`BIT_ALIGN_WARNING at line ${li + 1}: line has ${lineBitCount} bits (not a multiple of 8).`);
  }
}

if (bits.length === 0 || bits.length % 8 !== 0) {
  console.error(`BIT_COUNT_ERROR: got ${bits.length} total bits (must be a positive multiple of 8).`);
  process.exit(1);
}

const byteCount = bits.length / 8;
if (byteCount < 8 || byteCount > 4096) {
  console.error(`BYTE_LENGTH_ERROR: decoded ${byteCount} bytes (expected 8..4096).`);
  process.exit(1);
}

const bytes = new Uint8Array(byteCount);
const byteLine = new Int32Array(byteCount);
for (let i = 0; i < byteCount; i++) {
  let v = 0;
  for (let b = 0; b < 8; b++) {
    v = (v << 1) | (bits[i * 8 + b] === '1' ? 1 : 0);
  }
  bytes[i] = v;
  byteLine[i] = bitLines[i * 8];
}

console.log(`Decoded ${byteCount} bytes (${bits.length} bits) from module.bits.`);

function readUleb(buf, pos) {
  let result = 0, shift = 0, p = pos;
  while (p < buf.length && shift <= 28) {
    const byte = buf[p++];
    result |= (byte & 0x7f) << shift;
    if ((byte & 0x80) === 0) return { val: result, next: p };
    shift += 7;
  }
  return null;
}

const SEC_NAMES = { 0: 'Custom', 1: 'Type', 2: 'Import', 3: 'Function', 4: 'Table', 5: 'Memory', 6: 'Global', 7: 'Export', 8: 'Start', 9: 'Element', 10: 'Code', 11: 'Data' };
if (byteCount >= 8) {
  console.log(`Header @0x00..0x07: ${Array.from(bytes.slice(0, 8), b => b.toString(16).padStart(2, '0')).join(' ')}`);
  let pos = 8;
  while (pos < byteCount) {
    const start = pos;
    const id = bytes[pos++];
    const lenInfo = readUleb(bytes, pos);
    if (!lenInfo) {
      console.log(`  Section @0x${start.toString(16).padStart(2, '0')} (line ${byteLine[start]}): id=${id} — truncated LEB128 length!`);
      break;
    }
    const payloadStart = lenInfo.next;
    const payloadEnd = payloadStart + lenInfo.val;
    const status = payloadEnd > byteCount ? `OVERFLOW (needs ${payloadEnd}, file has ${byteCount})` : 'ok';
    console.log(`  Section @0x${start.toString(16).padStart(2, '0')} (line ${byteLine[start]}): id=${id} (${SEC_NAMES[id] || 'Unknown'}) declaredLen=${lenInfo.val} payload=@0x${payloadStart.toString(16).padStart(2, '0')}..0x${(payloadEnd - 1).toString(16).padStart(2, '0')} [${status}]`);
    pos = payloadEnd;
  }
}

if (showHex) {
  for (let i = 0; i < byteCount; i += 16) {
    const slice = Array.from(bytes.slice(i, i + 16), b => b.toString(16).padStart(2, '0')).join(' ');
    console.log(`  @+${i} (0x${i.toString(16).padStart(3, '0')}, L${byteLine[i]}): ${slice}`);
  }
}

let instance;
try {
  const mod = new WebAssembly.Module(bytes);
  instance = new WebAssembly.Instance(mod, {});
} catch (err) {
  console.error(`WASM_COMPILE_ERROR: ${err.message}`);
  const m = /@\+(\d+)/.exec(String(err.message));
  if (m) {
    const off = Number(m[1]);
    const lo = Math.max(0, off - 6);
    const hi = Math.min(byteCount, off + 6);
    const around = [];
    for (let i = lo; i < hi; i++) {
      const mark = i === off ? '>>' : '';
      around.push(`${mark}@+${i}(0x${bytes[i].toString(16).padStart(2, '0')},L${byteLine[i]})`);
    }
    console.error(`  Context near @+${off} (module.bits line ${byteLine[Math.min(off, byteCount - 1)]}): ${around.join(' ')}`);
  }
  process.exit(1);
}

const exp = instance.exports;
const missing = ['memory', 'mix32', 'collatz_steps', 'xor_checksum'].filter(k => !(k in exp));
if (missing.length > 0) {
  console.error(`MISSING_EXPORTS: ${missing.join(', ')} (found: ${Object.keys(exp).join(', ')})`);
  process.exit(1);
}
if (!(exp.memory instanceof WebAssembly.Memory)) {
  console.error('EXPORT_ERROR: memory is not a WebAssembly.Memory.');
  process.exit(1);
}

let ok = 0;
function check(name, actual, expected) {
  if (actual === expected) {
    ok++;
    console.log(`  [PASS] ${name}: ${actual}`);
  } else {
    console.error(`  [FAIL] ${name}: expected ${expected}, got ${actual}`);
  }
}

const refMix = (x, y) => (((((x ^ y) | 0) * 167) | 0) + (x >>> 3) - y) | 0;
check('mix32(12, 5)', exp.mix32(12, 5), refMix(12, 5));
check('collatz_steps(6)', exp.collatz_steps(6), 8);

const mem = new Uint8Array(exp.memory.buffer);
const sample = [80, 65, 78, 68, 65]; // "PANDA"
mem.set(sample, 16);
let acc = 42 & 255;
const expectedBytes = [];
for (const b of sample) {
  acc = ((acc ^ b) * 33) & 255;
  expectedBytes.push(acc);
}
const ret = exp.xor_checksum(16, sample.length, 42);
const mutatedOk = expectedBytes.every((v, i) => mem[16 + i] === v);
check('xor_checksum("PANDA", seed=42) ret & in-place mem', ret === acc && mutatedOk ? ret : `${ret} (memOk=${mutatedOk})`, acc);
check('xor_checksum(ptr=16, len=0, seed=300)', exp.xor_checksum(16, 0, 300), 44);

console.log(`PUBLIC_WASM_OK=${ok}/4`);
if (ok !== 4) process.exit(1);
