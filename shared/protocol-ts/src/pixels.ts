// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { lz4DecompressBlock } from './lz4';
import { FrameCompression, type FrameHeader, type FrameRect } from './frames';

/** Returns a rectangle's raw BGRA8 premultiplied pixels, decompressing them when the frame uses LZ4. */
export function rectPixels(header: FrameHeader, rect: FrameRect): Uint8Array {
  if (header.compression === FrameCompression.none) return rect.payload;
  const output = new Uint8Array(rect.width * rect.height * 4);
  lz4DecompressBlock(rect.payload, output);
  return output;
}

/**
 * Converts BGRA8 premultiplied pixels to RGBA8 with straight alpha, as canvas ImageData expects. Opaque pixels
 * only swap channels (exact); translucent ones are divided by alpha with rounding.
 */
export function bgraPremultipliedToRgba(source: Uint8Array, target: Uint8ClampedArray): void {
  if (target.length !== source.length) throw new Error('bgraPremultipliedToRgba: sizes differ');
  for (let i = 0; i < source.length; i += 4) {
    const b = source[i]!;
    const g = source[i + 1]!;
    const r = source[i + 2]!;
    const a = source[i + 3]!;
    if (a === 255) {
      target[i] = r;
      target[i + 1] = g;
      target[i + 2] = b;
      target[i + 3] = 255;
    } else if (a === 0) {
      target[i] = 0;
      target[i + 1] = 0;
      target[i + 2] = 0;
      target[i + 3] = 0;
    } else {
      target[i] = Math.min(255, Math.round((r * 255) / a));
      target[i + 1] = Math.min(255, Math.round((g * 255) / a));
      target[i + 2] = Math.min(255, Math.round((b * 255) / a));
      target[i + 3] = a;
    }
  }
}
