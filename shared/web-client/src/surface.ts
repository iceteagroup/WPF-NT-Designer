// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { FrameFlags, type Frame, type FrameHeader } from '../../protocol-ts/src/frames';
import { frameDecoderWorker, type FrameDecoderWorker } from './framedecoder';
import { decodeRects, type DecodedFrame } from './framedecoder.worker';

/**
 * Partial frames smaller than this (pixels in all rectangles) are decoded on the main thread: an edit's few small
 * rectangles cost less than the round trip to the worker (Phase 16i). Full frames always go to the worker.
 */
export const WORKER_MIN_PIXELS = 64 * 1024;

/** How a frame was painted, for stats and tests. */
export interface PaintInfo {
  decoder: 'worker' | 'main';
  /** Main-thread time spent on the frame: decoding (main path) or posting it, then putting its pixels. */
  mainThreadMs: number;
  /** Worker decode time (worker path). */
  decodeMs?: number;
}

interface Pending {
  header: FrameHeader;
  dpr: number;
  done: ((info: PaintInfo) => void) | undefined;
  decoded?: DecodedFrame | undefined;
  /** Set once the entry can be painted (decoded, or failed and to be skipped). */
  settled: boolean;
  info: PaintInfo;
}

/**
 * The frame canvas: paints streamed pixels exactly as the server rendered them. The canvas has the viewport's
 * device-pixel size and is shown at its CSS size, so one canvas pixel is one device pixel.
 *
 * Full frames and large partial ones are decoded in a Web Worker (Phase 16i) and painted when the worker answers; small
 * partial frames are decoded on the main thread. Frames are always painted in the order they arrived: a frame decoded
 * at once waits behind any still in the worker.
 */
export class SurfaceView {
  private readonly context: CanvasRenderingContext2D;
  private readonly queue: Pending[] = [];
  private disposed = false;

  constructor(private readonly canvas: HTMLCanvasElement, private readonly worker: () => FrameDecoderWorker = frameDecoderWorker) {
    const context = canvas.getContext('2d', { alpha: true });
    if (context === null) throw new Error('Canvas 2D is not available.');
    this.context = context;
  }

  /**
   * Paints a frame (a full frame first resizes, and so clears, the canvas) and then calls `done`, at once or when the
   * worker has decoded it (or, if the worker fails or times out, when it has been decoded here instead).
   */
  paint(frame: Frame, dpr: number, done?: (info: PaintInfo) => void): void {
    const started = performance.now();
    const entry: Pending = { header: frame.header, dpr, done, settled: false, info: { decoder: 'main', mainThreadMs: 0 } };
    this.queue.push(entry);

    const pixels = frame.rects.reduce((n, r) => n + r.width * r.height, 0);
    const full = (frame.header.flags & FrameFlags.fullFrame) !== 0;
    const worker = this.worker();
    const data = frame.rects[0]?.payload;
    if ((full || pixels >= WORKER_MIN_PIXELS) && !worker.unavailable && data !== undefined && data.buffer instanceof ArrayBuffer) {
      // The rectangles are views into the frame's own buffer (the WebSocket message): send the whole frame.
      const result = worker.decode(data.buffer);
      entry.info = { decoder: 'worker', mainThreadMs: performance.now() - started };
      result.then(
        r => {
          entry.decoded = r.frame;
          entry.info.decodeMs = r.decodeMs;
          this.settle(entry);
        },
        () => {
          // The worker failed, timed out or could not decode the frame: decode it here from the frame kept, so
          // no frame is ever skipped (a skipped one would leave its region stale under later partial frames).
          const fallback = performance.now();
          entry.info = { decoder: 'main', mainThreadMs: 0 };
          entry.decoded = this.decodeHere(frame);
          entry.info.mainThreadMs = performance.now() - fallback;
          this.settle(entry);
        },
      );
      return;
    }

    entry.decoded = this.decodeHere(frame);
    entry.info.mainThreadMs = performance.now() - started;
    this.settle(entry);
  }

  /** Stops painting (a closed editor surface): frames still in the worker are dropped when they come back. */
  dispose(): void {
    this.disposed = true;
    this.queue.length = 0;
  }

  private decodeHere(frame: Frame): DecodedFrame | undefined {
    try {
      return decodeRects(frame);
    } catch (e) {
      console.error('Invalid frame from the designer server:', e);
      return undefined;
    }
  }

  private settle(entry: Pending): void {
    entry.settled = true;
    if (this.disposed) return;
    while (this.queue.length > 0 && this.queue[0]!.settled) {
      const next = this.queue.shift()!;
      const started = performance.now();
      if (next.decoded !== undefined) this.put(next.header, next.decoded, next.dpr);
      next.info.mainThreadMs += performance.now() - started;
      next.done?.(next.info);
    }
  }

  private put(header: FrameHeader, decoded: DecodedFrame, dpr: number): void {
    if ((header.flags & FrameFlags.fullFrame) !== 0
      || this.canvas.width !== header.viewportWidth || this.canvas.height !== header.viewportHeight) {
      this.canvas.width = header.viewportWidth;
      this.canvas.height = header.viewportHeight;
      this.canvas.style.width = `${header.viewportWidth / dpr}px`;
      this.canvas.style.height = `${header.viewportHeight / dpr}px`;
    }

    for (const rect of decoded.rects) {
      if (rect.width === 0 || rect.height === 0) continue;
      const bytes = new Uint8ClampedArray(rect.pixels.buffer as ArrayBuffer, rect.pixels.byteOffset, rect.width * rect.height * 4);
      this.context.putImageData(new ImageData(bytes, rect.width, rect.height), rect.x, rect.y);
    }
  }
}
