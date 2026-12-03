// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { decodeFrame, encodeFrame, FrameCompression, FrameFlags, type FrameHeader, type FrameRect } from '../../protocol-ts/src/frames';
import { bgraPremultipliedToRgba, rectPixels } from '../../protocol-ts/src/pixels';
import { convertPixels, decodeFramePixels, decodeRects, handleRequest, type DecodedFrame } from '../src/framedecoder.worker';

// Phase 16i: the worker's decode function, imported directly, gives the same pixels as the old main-thread path
// (rectPixels + bgraPremultipliedToRgba) for every kind of frame.

const fixture = (name: string) => new Uint8Array(readFileSync(join(__dirname, '..', '..', 'protocol-ts', 'fixtures', 'frames', name)));

/** The old path: what SurfaceView painted before Phase 16i, per rectangle. */
function oldPixels(data: Uint8Array): Uint8ClampedArray[] {
  const frame = decodeFrame(data);
  return frame.rects.map(rect => {
    const target = new Uint8ClampedArray(rect.width * rect.height * 4);
    bgraPremultipliedToRgba(rectPixels(frame.header, rect), target);
    return target;
  });
}

function newPixels(decoded: DecodedFrame): Uint8ClampedArray[] {
  return decoded.rects.map(r => new Uint8ClampedArray(r.pixels.buffer, r.pixels.byteOffset, r.width * r.height * 4));
}

function expectSame(data: Uint8Array): DecodedFrame {
  const decoded = decodeFramePixels(data);
  const expected = oldPixels(data);
  const actual = newPixels(decoded);
  expect(actual.length).toBe(expected.length);
  for (let i = 0; i < expected.length; i++) {
    expect(Buffer.from(actual[i]!).equals(Buffer.from(expected[i]!)), `rectangle ${i}`).toBe(true);
  }

  // The main-thread path (header already parsed) gives the same pixels too.
  const again = newPixels(decodeRects(decodeFrame(data)));
  for (let i = 0; i < expected.length; i++) expect(Buffer.from(again[i]!).equals(Buffer.from(expected[i]!))).toBe(true);
  return decoded;
}

/** A literal-only LZ4 block (valid LZ4: one last sequence of literals). */
function lz4Literals(bytes: Uint8Array): Uint8Array {
  const out: number[] = [];
  const n = bytes.length;
  if (n < 15) {
    out.push(n << 4);
  } else {
    out.push(0xf0);
    let rest = n - 15;
    while (rest >= 255) {
      out.push(255);
      rest -= 255;
    }
    out.push(rest);
  }

  return new Uint8Array([...out, ...bytes]);
}

/** Every kind of pixel: opaque, transparent and translucent premultiplied (all alphas, channels up to alpha). */
function pixelsOf(width: number, height: number, seed: number): Uint8Array {
  const bytes = new Uint8Array(width * height * 4);
  for (let p = 0; p < width * height; p++) {
    const a = (p * 37 + seed) % 4 === 0 ? 255 : (p * 13 + seed) % 256;
    const channel = (k: number) => (a === 0 ? 0 : (p * k + seed) % (a + 1));
    bytes[p * 4] = channel(7);
    bytes[p * 4 + 1] = channel(11);
    bytes[p * 4 + 2] = channel(17);
    bytes[p * 4 + 3] = a;
  }

  return bytes;
}

function header(flags: number, compression: number, width = 64, height = 48): FrameHeader {
  return { flags, documentId: 3, frameSeq: 9, scale: 1, viewportX: 0, viewportY: 0, viewportWidth: width, viewportHeight: height, compression };
}

function frame(flags: number, compression: number, rects: { x: number; y: number; width: number; height: number }[]): Uint8Array {
  const encoded: FrameRect[] = rects.map((r, i) => {
    const raw = pixelsOf(r.width, r.height, i + 1);
    return { ...r, payload: compression === FrameCompression.lz4 ? lz4Literals(raw) : raw };
  });
  return encodeFrame(header(flags, compression), encoded);
}

describe('frame decoding worker', () => {
  it('decodes the server\'s raw frame like the old path', () => {
    expectSame(fixture('two-rects.bin'));
  });

  it('decodes the server\'s LZ4 frame like the old path', () => {
    expectSame(fixture('lz4-two-rects.bin'));
  });

  for (const [name, compression] of [['raw', FrameCompression.none], ['LZ4', FrameCompression.lz4]] as const) {
    it(`decodes a full ${name} frame like the old path`, () => {
      const decoded = expectSame(frame(FrameFlags.fullFrame, compression, [{ x: 0, y: 0, width: 64, height: 48 }]));
      expect(decoded.header.flags).toBe(FrameFlags.fullFrame);
      expect(decoded.rects[0]!.pixels.length).toBe(64 * 48);
    });

    it(`decodes a partial ${name} frame of several rectangles like the old path`, () => {
      expectSame(frame(FrameFlags.none, compression, [{ x: 3, y: 4, width: 5, height: 7 }, { x: 20, y: 1, width: 33, height: 2 }, { x: 0, y: 0, width: 0, height: 0 }]));
    });

    it(`decodes a translucent glyph-layer ${name} frame like the old path`, () => {
      expectSame(frame(FrameFlags.glyphLayer | FrameFlags.fullFrame, compression, [{ x: 0, y: 0, width: 64, height: 48 }]));
    });

    it(`decodes a preview ${name} frame like the old path`, () => {
      expectSame(frame(FrameFlags.preview, compression, [{ x: 10, y: 10, width: 17, height: 13 }]));
    });
  }

  it('decodes an empty frame (no rectangles)', () => {
    expect(expectSame(frame(FrameFlags.fullFrame, FrameCompression.none, [])).rects).toEqual([]);
  });

  it('converts pixels from an unaligned source the same way', () => {
    const raw = pixelsOf(9, 5, 4);
    const unaligned = new Uint8Array(raw.length + 1).subarray(1);
    unaligned.set(raw);
    const expected = new Uint8ClampedArray(raw.length);
    bgraPremultipliedToRgba(raw, expected);
    const target = new Uint32Array(9 * 5);
    convertPixels(unaligned, target);
    expect(Buffer.from(new Uint8Array(target.buffer)).equals(Buffer.from(expected))).toBe(true);
  });

  it('answers a worker request with transferable pixels, and an invalid frame with an error', () => {
    const data = frame(FrameFlags.fullFrame, FrameCompression.lz4, [{ x: 0, y: 0, width: 8, height: 8 }]);
    const { response, transfer } = handleRequest({ id: 4, data: data.slice().buffer });
    expect(response.id).toBe(4);
    expect('frame' in response && response.frame.rects[0]!.pixels.buffer).toBe(transfer[0]);

    const bad = handleRequest({ id: 5, data: new Uint8Array([1, 2, 3]).buffer });
    expect(bad.response).toMatchObject({ id: 5, error: expect.stringMatching(/at least/) });
    expect(bad.transfer).toEqual([]);
  });
});

describe('SurfaceView with the worker', () => {
  type Put = { x: number; y: number; width: number };
  function fakeCanvas(puts: Put[]): HTMLCanvasElement {
    const context = { putImageData: (image: { width: number }, x: number, y: number) => puts.push({ x, y, width: image.width }) };
    return { width: 0, height: 0, style: {}, getContext: () => context } as unknown as HTMLCanvasElement;
  }

  function fakeWorker(unavailable = false) {
    const calls: { data: ArrayBuffer; resolve: () => void; reject: (e: Error) => void }[] = [];
    const worker = {
      unavailable,
      decode(data: ArrayBuffer) {
        let resolve!: () => void;
        let reject!: (e: Error) => void;
        const result = new Promise<{ frame: DecodedFrame; decodeMs: number }>((ok, fail) => {
          resolve = () => ok({ frame: decodeFramePixels(new Uint8Array(data)), decodeMs: 1 });
          reject = fail;
        });
        calls.push({ data, resolve, reject });
        return result;
      },
    };
    return { worker, calls };
  }

  const g = globalThis as unknown as { ImageData?: unknown };
  g.ImageData ??= class {
    constructor(readonly data: Uint8ClampedArray, readonly width: number, readonly height: number) {}
  };

  it('sends full and large frames to the worker, decodes small partial ones here, and paints them in order', async () => {
    const { SurfaceView, WORKER_MIN_PIXELS } = await import('../src/surface');
    const puts: Put[] = [];
    const { worker, calls } = fakeWorker();
    const view = new SurfaceView(fakeCanvas(puts), () => worker as never);
    const done: string[] = [];

    view.paint(decodeFrame(frame(FrameFlags.fullFrame, FrameCompression.none, [{ x: 0, y: 0, width: 64, height: 48 }])), 1, i => done.push(`full ${i.decoder}`));
    view.paint(decodeFrame(frame(FrameFlags.none, FrameCompression.none, [{ x: 1, y: 2, width: 3, height: 4 }])), 1, i => done.push(`small ${i.decoder}`));
    expect(calls.length).toBe(1);
    // The small frame is decoded but waits behind the full frame still in the worker.
    expect(done).toEqual([]);
    expect(puts).toEqual([]);

    calls[0]!.resolve();
    await Promise.resolve();
    await Promise.resolve();
    expect(done).toEqual(['full worker', 'small main']);
    expect(puts).toEqual([{ x: 0, y: 0, width: 64 }, { x: 1, y: 2, width: 3 }]);

    // A partial frame of WORKER_MIN_PIXELS goes to the worker too.
    const side = Math.sqrt(WORKER_MIN_PIXELS);
    view.paint(decodeFrame(encodeFrame(header(FrameFlags.none, FrameCompression.none, side, side), [{ x: 0, y: 0, width: side, height: side, payload: new Uint8Array(side * side * 4) }])), 1, i => done.push(`large ${i.decoder}`));
    expect(calls.length).toBe(2);
  });

  it('decodes on the main thread when the worker cannot start', async () => {
    const { SurfaceView } = await import('../src/surface');
    const puts: Put[] = [];
    const { worker, calls } = fakeWorker();
    const view = new SurfaceView(fakeCanvas(puts), () => worker as never);
    const done: string[] = [];
    view.paint(decodeFrame(frame(FrameFlags.fullFrame, FrameCompression.lz4, [{ x: 0, y: 0, width: 64, height: 48 }])), 1, i => done.push(i.decoder));
    calls[0]!.reject(new Error('blocked by the content security policy'));
    await Promise.resolve();
    await Promise.resolve();
    expect(done).toEqual(['main']);
    expect(puts).toEqual([{ x: 0, y: 0, width: 64 }]);

    // Once it is known not to work, frames do not go to it at all.
    worker.unavailable = true;
    view.paint(decodeFrame(frame(FrameFlags.fullFrame, FrameCompression.none, [{ x: 0, y: 0, width: 64, height: 48 }])), 1, i => done.push(i.decoder));
    expect(calls.length).toBe(1);
    expect(done).toEqual(['main', 'main']);
  });

  it('drops frames that come back from the worker after the surface is disposed', async () => {
    const { SurfaceView } = await import('../src/surface');
    const puts: Put[] = [];
    const { worker, calls } = fakeWorker();
    const view = new SurfaceView(fakeCanvas(puts), () => worker as never);
    let painted = false;
    view.paint(decodeFrame(frame(FrameFlags.fullFrame, FrameCompression.none, [{ x: 0, y: 0, width: 64, height: 48 }])), 1, () => { painted = true; });
    view.dispose();
    calls[0]!.resolve();
    await Promise.resolve();
    await Promise.resolve();
    expect(painted).toBe(false);
    expect(puts).toEqual([]);
  });
});

describe('FrameDecoderWorker timeouts and failures', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  /** A Worker stand-in: records posted requests; `answer` replies like the real worker. */
  function fakeWorker() {
    const posted: unknown[] = [];
    const worker = {
      onmessage: null as ((e: { data: unknown }) => void) | null,
      onerror: null as ((e: { message: string; preventDefault(): void }) => void) | null,
      terminated: false,
      postMessage(message: unknown) {
        posted.push(message);
      },
      terminate() {
        this.terminated = true;
      },
      answer(index: number) {
        const { response } = handleRequest(posted[index] as never);
        this.onmessage?.({ data: response });
      },
    };
    return { worker, posted };
  }

  async function settle(): Promise<void> {
    for (let i = 0; i < 5; i++) await Promise.resolve();
  }

  const fullFrame = () => frame(FrameFlags.fullFrame, FrameCompression.lz4, [{ x: 0, y: 0, width: 64, height: 48 }]);
  const partialFrame = () => frame(FrameFlags.none, FrameCompression.none, [{ x: 2, y: 3, width: 4, height: 5 }]);

  it('gives up on a worker that never answers, and the surface paints the frame from the main thread', async () => {
    vi.useFakeTimers();
    const { FrameDecoderWorker, WORKER_START_TIMEOUT_MS } = await import('../src/framedecoder');
    const { SurfaceView } = await import('../src/surface');
    const { worker, posted } = fakeWorker();
    let revoked = false;
    const decoder = new FrameDecoderWorker(() => new URL('http://127.0.0.1/w.js'), { create: async () => ({ worker: worker as never, started: () => { revoked = true; } }) });
    const puts: { x: number; y: number; width: number }[] = [];
    const context = { putImageData: (image: { width: number }, x: number, y: number) => puts.push({ x, y, width: image.width }) };
    const canvas = { width: 0, height: 0, style: {}, getContext: () => context } as unknown as HTMLCanvasElement;
    const view = new SurfaceView(canvas, () => decoder);
    const done: string[] = [];

    view.paint(decodeFrame(fullFrame()), 1, i => done.push(`full ${i.decoder}`));
    view.paint(decodeFrame(partialFrame()), 1, i => done.push(`partial ${i.decoder}`));
    await settle();
    expect(posted.length).toBe(1);
    expect(done).toEqual([]);

    // The worker never answers and never reports an error: after the start timeout the frames are painted here, in order.
    await vi.advanceTimersByTimeAsync(WORKER_START_TIMEOUT_MS);
    await settle();
    expect(done).toEqual(['full main', 'partial main']);
    expect(puts).toEqual([{ x: 0, y: 0, width: 64 }, { x: 2, y: 3, width: 4 }]);
    expect(worker.terminated).toBe(true);
    expect(decoder.unavailable).toBe(true);
    expect(revoked).toBe(false);

    // A late answer is ignored; later frames do not go to the worker.
    worker.answer(0);
    view.paint(decodeFrame(fullFrame()), 1, i => done.push(`next ${i.decoder}`));
    expect(done).toEqual(['full main', 'partial main', 'next main']);
    expect(posted.length).toBe(1);
  });

  it('counts a frame that takes too long in a running worker as a failure and paints it from the main thread', async () => {
    vi.useFakeTimers();
    const { FrameDecoderWorker, WORKER_FRAME_TIMEOUT_MS } = await import('../src/framedecoder');
    const { worker, posted } = fakeWorker();
    let revoked = false;
    const decoder = new FrameDecoderWorker(() => new URL('http://127.0.0.1/w.js'), { create: async () => ({ worker: worker as never, started: () => { revoked = true; } }) });

    const first = decoder.decode(fullFrame().buffer as ArrayBuffer);
    await settle();
    worker.answer(0);
    expect((await first).frame.rects[0]!.width).toBe(64);
    expect(decoder.isReady).toBe(true);
    // The blob: URL (VS Code) is revoked on the first answer.
    expect(revoked).toBe(true);

    // The worker dies silently: the next frame times out, the request is rejected and the frame data is still here.
    const data = fullFrame().buffer as ArrayBuffer;
    const second = decoder.decode(data);
    const rejected = expect(second).rejects.toThrow(/did not answer within/);
    expect(posted.length).toBe(2);
    await vi.advanceTimersByTimeAsync(WORKER_FRAME_TIMEOUT_MS);
    await rejected;
    expect(data.byteLength).toBeGreaterThan(0);
    expect(decodeFramePixels(new Uint8Array(data)).rects[0]!.width).toBe(64);
    expect(worker.terminated).toBe(true);
  });

  it('paints a frame the worker cannot decode from the main thread instead of skipping it', async () => {
    const { FrameDecoderWorker } = await import('../src/framedecoder');
    const { SurfaceView } = await import('../src/surface');
    const { worker } = fakeWorker();
    // A worker that answers every frame with an error (as for data it cannot decode), after it has started fine.
    worker.postMessage = function (message: unknown) {
      const { id } = message as { id: number };
      queueMicrotask(() => this.onmessage?.({ data: { id, error: 'lz4: invalid match offset' } }));
    };
    const decoder = new FrameDecoderWorker(() => new URL('http://127.0.0.1/w.js'), { create: async () => ({ worker: worker as never }) });
    const puts: { x: number; y: number; width: number }[] = [];
    const context = { putImageData: (image: { width: number }, x: number, y: number) => puts.push({ x, y, width: image.width }) };
    const canvas = { width: 0, height: 0, style: {}, getContext: () => context } as unknown as HTMLCanvasElement;
    const view = new SurfaceView(canvas, () => decoder);
    const done: string[] = [];
    for (let i = 0; i < 2; i++) view.paint(decodeFrame(fullFrame()), 1, info => done.push(info.decoder));
    await vi.waitFor(() => expect(done.length).toBe(2));
    // The frames' own data was kept (copied to the worker, never transferred), so both were painted.
    expect(done).toEqual(['main', 'main']);
    expect(puts).toEqual([{ x: 0, y: 0, width: 64 }, { x: 0, y: 0, width: 64 }]);
    expect(decoder.unavailable).toBe(false);
  });
});
