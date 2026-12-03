// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

/**
 * Decompresses one LZ4 block (the raw block format, no frame header) into `output`, whose length must be the
 * exact decompressed size (for frames: width * height * 4). Throws on malformed input instead of reading or
 * writing out of bounds.
 */
export function lz4DecompressBlock(input: Uint8Array, output: Uint8Array): void {
  let s = 0;
  let d = 0;
  const end = input.length;
  while (s < end) {
    const token = input[s++]!;

    let literals = token >>> 4;
    if (literals === 15) {
      let b: number;
      do {
        if (s >= end) throw new Error('lz4: truncated literal length');
        b = input[s++]!;
        literals += b;
      } while (b === 255);
    }

    if (s + literals > end || d + literals > output.length) throw new Error('lz4: literals run past the end');
    output.set(input.subarray(s, s + literals), d);
    s += literals;
    d += literals;
    if (s === end) break; // the last sequence has literals only

    if (s + 2 > end) throw new Error('lz4: truncated match offset');
    const offset = input[s]! | (input[s + 1]! << 8);
    s += 2;
    if (offset === 0 || offset > d) throw new Error('lz4: invalid match offset');

    let length = token & 15;
    if (length === 15) {
      let b: number;
      do {
        if (s >= end) throw new Error('lz4: truncated match length');
        b = input[s++]!;
        length += b;
      } while (b === 255);
    }

    length += 4;
    if (d + length > output.length) throw new Error('lz4: match runs past the end');
    let m = d - offset;
    if (offset >= length) {
      output.copyWithin(d, m, m + length);
      d += length;
    } else {
      // Overlapping match: copy byte by byte (repeats the last `offset` bytes).
      for (let i = 0; i < length; i++) output[d++] = output[m++]!;
    }
  }

  if (d !== output.length) throw new Error(`lz4: decompressed ${d} bytes, expected ${output.length}`);
}
