// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Frame decoding (Phase 16i): LZ4 and BGRA premultiplied to canvas RGBA, one 32-bit write per pixel. The functions are
// used directly on the main thread for small partial frames; loaded as a Web Worker (dist/framedecoder.worker.js, a
// second esbuild entry point) this file decodes full and large frames off the main thread.

import { decodeFrame, FrameCompression, type Frame, type FrameHeader } from '../../protocol-ts/src/frames';
import { lz4DecompressBlock } from '../../protocol-ts/src/lz4';

/** A rectangle of a decoded frame: RGBA8 straight alpha in memory order (canvas ImageData), one u32 per pixel. */
export interface DecodedRect {
  x: number;
  y: number;
  width: number;
  height: number;
  pixels: Uint32Array;
}

export interface DecodedFrame {
  header: FrameHeader;
  rects: DecodedRect[];
}

/** A request to the worker: the whole binary frame as the WebSocket delivered it. */
export interface DecodeRequest {
  id: number;
  data: ArrayBuffer;
}

/** The worker's answer; the rectangles' pixel buffers are transferred. */
export type DecodeResponse =
  | { id: number; frame: DecodedFrame; decodeMs: number }
  | { id: number; error: string };

// Canvas ImageData is RGBA in memory; on a little-endian machine that is the u32 0xAABBGGRR. Every browser the
// designer runs in (Chromium in VS Code, WebView2, JCEF) is little-endian; big-endian would need the byte path.
const LITTLE_ENDIAN = new Uint8Array(new Uint32Array([1]).buffer)[0] === 1;

/**
 * Converts BGRA8 premultiplied pixels to canvas RGBA8 straight alpha, one u32 write per pixel. The same result as
 * `bgraPremultipliedToRgba` (protocol-ts/pixels.ts): opaque pixels only swap channels, translucent ones are divided by
 * alpha with rounding. `source` and `target` may share memory (in-place conversion).
 */
export function convertPixels(source: Uint8Array, target: Uint32Array): void {
  const count = target.length;
  if (source.length !== count * 4) throw new Error('convertPixels: sizes differ');
  if (!LITTLE_ENDIAN) throw new Error('convertPixels: big-endian platforms are not supported.');
  // Read whole pixels when the source is 4-byte aligned (always for LZ4 output and, by the frame layout, for raw
  // payloads); otherwise byte by byte.
  const words = source.byteOffset % 4 === 0 ? new Uint32Array(source.buffer, source.byteOffset, count) : undefined;
  for (let p = 0; p < count; p++) {
    let v: number;
    if (words !== undefined) {
      v = words[p]!;
    } else {
      const i = p * 4;
      v = (source[i]! | (source[i + 1]! << 8) | (source[i + 2]! << 16) | (source[i + 3]! << 24)) >>> 0;
    }

    const a = v >>> 24;
    if (a === 255) {
      // BGRA in memory is 0xAARRGGBB; RGBA is 0xAABBGGRR: swap the red and blue bytes.
      target[p] = ((v & 0xff00ff00) | ((v >>> 16) & 0xff) | ((v & 0xff) << 16)) >>> 0;
    } else if (a === 0) {
      target[p] = 0;
    } else {
      const b = v & 0xff;
      const g = (v >>> 8) & 0xff;
      const r = (v >>> 16) & 0xff;
      const sr = Math.min(255, Math.round((r * 255) / a));
      const sg = Math.min(255, Math.round((g * 255) / a));
      const sb = Math.min(255, Math.round((b * 255) / a));
      target[p] = (sr | (sg << 8) | (sb << 16) | (a << 24)) >>> 0;
    }
  }
}

/** Decodes a binary frame to canvas pixels: header, LZ4 (when used) and pixel conversion. Throws on invalid data. */
export function decodeFramePixels(data: Uint8Array): DecodedFrame {
  return decodeRects(decodeFrame(data));
}

/** Decodes the pixels of a frame whose header is parsed already (the main-thread path). */
export function decodeRects(frame: Frame): DecodedFrame {
  const rects: DecodedRect[] = [];
  for (const rect of frame.rects) {
    const pixels = new Uint32Array(rect.width * rect.height);
    if (frame.header.compression === FrameCompression.none) {
      convertPixels(rect.payload, pixels);
    } else {
      // Decompress straight into the output buffer and convert it in place.
      const bytes = new Uint8Array(pixels.buffer);
      lz4DecompressBlock(rect.payload, bytes);
      convertPixels(bytes, pixels);
    }

    rects.push({ x: rect.x, y: rect.y, width: rect.width, height: rect.height, pixels });
  }

  return { header: frame.header, rects };
}

/** The worker's message handler (exported for tests). */
export function handleRequest(request: DecodeRequest): { response: DecodeResponse; transfer: ArrayBuffer[] } {
  const started = performance.now();
  try {
    const frame = decodeFramePixels(new Uint8Array(request.data));
    return {
      response: { id: request.id, frame, decodeMs: performance.now() - started },
      transfer: frame.rects.map(r => r.pixels.buffer as ArrayBuffer),
    };
  } catch (e) {
    return { response: { id: request.id, error: e instanceof Error ? e.message : String(e) }, transfer: [] };
  }
}

// Only as a worker: the main-thread bundle and tests import the functions above without installing a handler.
interface WorkerScope {
  onmessage: ((e: MessageEvent<DecodeRequest>) => void) | null;
  postMessage(message: unknown, transfer: Transferable[]): void;
}

const workerScope = (globalThis as { WorkerGlobalScope?: abstract new () => unknown }).WorkerGlobalScope;
if (workerScope !== undefined && globalThis instanceof workerScope) {
  const scope = globalThis as unknown as WorkerScope;
  scope.onmessage = e => {
    const { response, transfer } = handleRequest(e.data);
    scope.postMessage(response, transfer);
  };
}
