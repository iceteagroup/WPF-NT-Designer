// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { decodeFrame, FrameCompression } from '../src/frames';
import { lz4DecompressBlock } from '../src/lz4';
import { bgraPremultipliedToRgba, rectPixels } from '../src/pixels';

const fixture = (name: string) => new Uint8Array(readFileSync(join(__dirname, '..', 'fixtures', 'frames', name)));

describe('lz4', () => {
  it('decodes the LZ4 frame written by the server to the exact pixels', () => {
    const frame = decodeFrame(fixture('lz4-two-rects.bin'));
    expect(frame.header.compression).toBe(FrameCompression.lz4);
    const raw = fixture('lz4-two-rects.raw');
    let offset = 0;
    for (const rect of frame.rects) {
      const pixels = rectPixels(frame.header, rect);
      expect(pixels.length).toBe(rect.width * rect.height * 4);
      expect(Buffer.from(pixels).equals(Buffer.from(raw.subarray(offset, offset + pixels.length)))).toBe(true);
      offset += pixels.length;
    }

    expect(offset).toBe(raw.length);
  });

  it('handles literal-only blocks and overlapping matches', () => {
    // Token 0x50: 5 literals, no match (last sequence).
    const out = new Uint8Array(5);
    lz4DecompressBlock(new Uint8Array([0x50, 1, 2, 3, 4, 5]), out);
    expect(Array.from(out)).toEqual([1, 2, 3, 4, 5]);

    // 1 literal 'A', then a match of length 4+3 at offset 1 (repeat), then 1 final literal 'B'.
    const repeated = new Uint8Array(9);
    lz4DecompressBlock(new Uint8Array([0x13, 65, 1, 0, 0x10, 66]), repeated);
    expect(String.fromCharCode(...repeated)).toBe('AAAAAAAAB');
  });

  it('rejects malformed blocks instead of overrunning', () => {
    expect(() => lz4DecompressBlock(new Uint8Array([0x50, 1, 2]), new Uint8Array(5))).toThrow(/literals run past/);
    expect(() => lz4DecompressBlock(new Uint8Array([0x13, 65, 5, 0, 0x10, 66]), new Uint8Array(9))).toThrow(/offset/);
    expect(() => lz4DecompressBlock(new Uint8Array([0x50, 1, 2, 3, 4, 5]), new Uint8Array(6))).toThrow(/expected 6/);
    expect(() => lz4DecompressBlock(new Uint8Array([0x1f, 65, 1, 0, 255]), new Uint8Array(400))).toThrow(/truncated/);
  });
});

describe('bgraPremultipliedToRgba', () => {
  it('swaps opaque pixels exactly and un-premultiplies translucent ones', () => {
    const source = new Uint8Array([10, 20, 30, 255, 0, 0, 0, 0, 50, 64, 100, 128]);
    const target = new Uint8ClampedArray(source.length);
    bgraPremultipliedToRgba(source, target);
    expect(Array.from(target)).toEqual([30, 20, 10, 255, 0, 0, 0, 0, 199, 128, 100, 128]);
  });
});
