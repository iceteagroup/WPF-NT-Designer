// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import type { DecodedFrame, DecodeRequest, DecodeResponse } from './framedecoder.worker';

/** The worker's file, next to main.js (dist/framedecoder.worker.js; built by build.mjs). */
export const WORKER_FILE = 'framedecoder.worker.js';

export interface WorkerResult {
  frame: DecodedFrame;
  /** Time the worker spent decoding. */
  decodeMs: number;
}

/** Options of the worker client; tests replace how the worker starts and the timeouts. */
export interface FrameDecoderWorkerOptions {
  /** Starts the worker; the default loads WORKER_FILE (from a blob: URL where the page may not load it directly). */
  create?: () => Promise<StartedWorker>;
  /** How long the first answer may take (the worker's start included) before frames go back to the main thread. */
  startTimeoutMs?: number;
  /** How long any later frame may take in the worker before it counts as broken. */
  frameTimeoutMs?: number;
}

/** A started worker and what to do once it has answered (revoke its blob: URL). */
export interface StartedWorker {
  worker: Worker;
  started?: () => void;
}

/** Defaults: a worker that has not answered after this long is taken as broken (decoding takes about 20 to 50 ms). */
export const WORKER_START_TIMEOUT_MS = 2_000;
export const WORKER_FRAME_TIMEOUT_MS = 5_000;

/**
 * The page's frame decoding worker (Phase 16i), started on first use and shared by every surface of the page.
 *
 * Frames are posted as copies (structured clone of the compressed frame) and the caller keeps its own, so a worker
 * that cannot start, stops answering or dies costs no frame: the request is rejected and the caller decodes its copy on
 * the main thread. A worker that has not answered within the start timeout, or takes longer than the frame
 * timeout for any frame, is terminated and not used again.
 */
export class FrameDecoderWorker {
  private worker: Promise<StartedWorker> | undefined;
  private running: StartedWorker | undefined;
  private failed: string | undefined;
  private ready = false;
  private nextId = 1;
  private readonly pending = new Map<number, { resolve: (r: WorkerResult) => void; reject: (e: Error) => void; timer: ReturnType<typeof setTimeout> }>();
  private readonly create: () => Promise<StartedWorker>;
  private readonly startTimeoutMs: number;
  private readonly frameTimeoutMs: number;

  constructor(scriptUrl: () => URL, options: FrameDecoderWorkerOptions = {}) {
    this.create = options.create ?? (() => createWorker(scriptUrl()));
    this.startTimeoutMs = options.startTimeoutMs ?? WORKER_START_TIMEOUT_MS;
    this.frameTimeoutMs = options.frameTimeoutMs ?? WORKER_FRAME_TIMEOUT_MS;
  }

  /** Whether the worker is known not to work; frames are then decoded on the main thread. */
  get unavailable(): boolean {
    return this.failed !== undefined;
  }

  /** Whether the worker has decoded a frame. */
  get isReady(): boolean {
    return this.ready;
  }

  /**
   * Decodes a binary frame in the worker. `data` is copied, not transferred: it stays usable for a main-thread decode
   * when the request is rejected (the worker failed, timed out, or the frame is invalid).
   */
  decode(data: ArrayBuffer): Promise<WorkerResult> {
    if (this.failed !== undefined) return Promise.reject(new Error(this.failed));
    const id = this.nextId++;
    const timeout = this.ready ? this.frameTimeoutMs : this.startTimeoutMs;
    const result = new Promise<WorkerResult>((resolve, reject) => {
      const timer = setTimeout(() => this.fail(`the frame decoding worker did not answer within ${timeout} ms`), timeout);
      this.pending.set(id, { resolve, reject, timer });
    });
    const request: DecodeRequest = { id, data };
    if (this.running !== undefined) {
      // Posted now, so the copy is counted in the caller's main-thread time.
      this.running.worker.postMessage(request);
    } else {
      this.start().then(
        started => {
          if (this.pending.has(id)) started.worker.postMessage(request);
        },
        e => this.fail(e instanceof Error ? e.message : String(e)),
      );
    }

    return result;
  }

  private start(): Promise<StartedWorker> {
    this.worker ??= this.create().then(started => {
      started.worker.onmessage = (e: MessageEvent<DecodeResponse>) => this.receive(e.data);
      started.worker.onerror = e => {
        e.preventDefault();
        this.fail(e.message || 'the frame decoding worker failed to load');
      };
      if (this.failed !== undefined) started.worker.terminate();
      else this.running = started;
      return started;
    });
    return this.worker;
  }

  private receive(response: DecodeResponse): void {
    if (!this.ready) {
      this.ready = true;
      this.running?.started?.();
    }

    const pending = this.pending.get(response.id);
    if (pending === undefined) return;
    this.pending.delete(response.id);
    clearTimeout(pending.timer);
    if ('error' in response) {
      // Invalid frame data: this frame fails, the worker keeps working.
      pending.reject(new Error(response.error));
      return;
    }

    pending.resolve({ frame: response.frame, decodeMs: response.decodeMs });
  }

  private fail(reason: string): void {
    if (this.failed !== undefined) return;
    this.failed = reason;
    console.warn(`Frames are decoded on the main thread: ${reason}`);
    this.running?.worker.terminate();
    this.running = undefined;
    for (const p of this.pending.values()) {
      clearTimeout(p.timer);
      p.reject(new Error(reason));
    }

    this.pending.clear();
  }
}

/**
 * Starts the worker from its URL when the page may (same origin: standalone, Visual Studio's WebView2 and Rider's JCEF
 * load the page from the designer server). An IDE webview that serves the page's files from another origin (VS Code's
 * webview resources) may only start workers from blob: URLs, so the script is fetched and started from a blob there.
 */
async function createWorker(url: URL): Promise<StartedWorker> {
  if (typeof Worker === 'undefined') throw new Error('Web Workers are not available');
  if (url.origin === location.origin) return { worker: new Worker(url) };
  const response = await fetch(url);
  if (!response.ok) throw new Error(`the frame decoding worker could not be loaded (${response.status})`);
  const blob = new Blob([await response.text()], { type: 'text/javascript' });
  const blobUrl = URL.createObjectURL(blob);
  // The URL is revoked once the worker has answered (it has loaded its script by then).
  return { worker: new Worker(blobUrl), started: () => URL.revokeObjectURL(blobUrl) };
}

let shared: FrameDecoderWorker | undefined;

/** The page's worker (created on first use, so panel pages never start one). */
export function frameDecoderWorker(): FrameDecoderWorker {
  shared ??= new FrameDecoderWorker(() => new URL(WORKER_FILE, import.meta.url));
  return shared;
}
