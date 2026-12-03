// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { decodeFrame, encodeFrame, FrameCompression, FrameFlags, FrameFormatError, type FrameHeader } from '../src/frames';

// Same values as FrameCodecTests.SampleHeader / SampleRects on the .NET side.
const header: FrameHeader = {
  flags: FrameFlags.fullFrame | FrameFlags.preview,
  documentId: 3,
  frameSeq: 0x01020304,
  scale: 1.5,
  viewportX: -10,
  viewportY: 20,
  viewportWidth: 1920,
  viewportHeight: 1080,
  compression: FrameCompression.none,
};
const rects = [
  { x: 5, y: 6, width: 2, height: 1, payload: new Uint8Array([1, 2, 3, 255, 4, 5, 6, 128]) },
  { x: -1, y: 0, width: 1, height: 2, payload: new Uint8Array([9, 8, 7, 255, 0, 0, 0, 0]) },
];
const golden = new Uint8Array(readFileSync(join(__dirname, '..', 'fixtures', 'frames', 'two-rects.bin')));

describe('frames', () => {
  it('decodes the frame written by the server', () => {
    const frame = decodeFrame(golden);
    expect(frame.header).toEqual(header);
    expect(frame.rects.map(r => ({ ...r, payload: Array.from(r.payload) })))
      .toEqual(rects.map(r => ({ ...r, payload: Array.from(r.payload) })));
  });

  it('encodes the same bytes as the server', () => {
    expect(Array.from(encodeFrame(header, rects))).toEqual(Array.from(golden));
  });

  it('decodes a frame inside a larger buffer without copying', () => {
    const buffer = new Uint8Array(golden.length + 8);
    buffer.set(golden, 4);
    const frame = decodeFrame(buffer.subarray(4, 4 + golden.length));
    expect(frame.rects[0]!.payload.buffer).toBe(buffer.buffer);
  });

  it('rejects bad frames', () => {
    expect(() => decodeFrame(golden.subarray(0, 10))).toThrow(FrameFormatError);
    const badMagic = golden.slice();
    badMagic[0] = 0x58;
    expect(() => decodeFrame(badMagic)).toThrow(FrameFormatError);
    const badVersion = golden.slice();
    badVersion[4] = 9;
    expect(() => decodeFrame(badVersion)).toThrow(FrameFormatError);
    expect(() => decodeFrame(golden.subarray(0, golden.length - 1))).toThrow(FrameFormatError);
    const extra = new Uint8Array(golden.length + 1);
    extra.set(golden);
    expect(() => decodeFrame(extra)).toThrow(FrameFormatError);
    expect(() => encodeFrame(header, [{ x: 0, y: 0, width: 2, height: 2, payload: new Uint8Array(3) }])).toThrow(FrameFormatError);
  });
});
