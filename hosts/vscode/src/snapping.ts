// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as vscode from 'vscode';

/**
 * The designer's snapping options (Phase 16b): the artboard toolbar's Snap to gridlines, Snap to snaplines and Show
 * snapping grid, and the grid size. The server keeps one value per server; these settings mirror it both ways: a server
 * starts with them, a change of the settings reaches the running servers, and a toolbar button's change is written
 * back here and passed on to the other servers (`SnapMirror`).
 */
export interface SnapOptions {
  snapToGrid: boolean;
  snapToSnapLines: boolean;
  showGrid: boolean;
  gridSize: number;
}

/** The options as a server sends them: with the version it adds one to on every change. */
export interface ServerSnapOptions extends SnapOptions {
  version: number;
}

const SECTION = 'wpfNT.designer';
const KEYS = ['snapToGrid', 'snapToSnapLines', 'showGrid', 'gridSize'] as const;

/** The default grid size, used for a size that is not a number from 2 to 100 (the server would refuse it). */
export const DEFAULT_GRID_SIZE = 8;

/** A grid size the server takes: a finite number from 2 to 100, else the default. */
export function validGridSize(value: unknown): number {
  return typeof value === 'number' && Number.isFinite(value) && value >= 2 && value <= 100 ? value : DEFAULT_GRID_SIZE;
}

/** The settings now (the user's, the workspace's or the defaults). */
export function snapSettings(): SnapOptions {
  const config = vscode.workspace.getConfiguration(SECTION);
  return {
    snapToGrid: config.get<boolean>('snapToGrid', false) === true,
    snapToSnapLines: config.get<boolean>('snapToSnapLines', true) !== false,
    showGrid: config.get<boolean>('showGrid', false) === true,
    gridSize: validGridSize(config.get<unknown>('gridSize', DEFAULT_GRID_SIZE)),
  };
}

/** The server's command-line switches for the settings; none for the defaults. */
export function snapArguments(options: SnapOptions): string[] {
  const args: string[] = [];
  if (options.snapToGrid) args.push('--snap-to-grid');
  if (!options.snapToSnapLines) args.push('--no-snaplines');
  if (options.showGrid) args.push('--show-grid');
  const size = validGridSize(options.gridSize);
  if (size !== DEFAULT_GRID_SIZE) args.push('--grid-size', String(size));
  return args;
}

/** Whether a configuration change touches the snapping settings. */
export function affectsSnapping(e: vscode.ConfigurationChangeEvent): boolean {
  return KEYS.some(k => e.affectsConfiguration(`${SECTION}.${k}`));
}

/** Writes the given settings to the user's settings (application-wide: one user, one machine, as the server keeps them). */
export async function writeSnapSettings(changes: Partial<SnapOptions>): Promise<void> {
  const config = vscode.workspace.getConfiguration(SECTION);
  for (const key of KEYS) {
    if (changes[key] !== undefined) await config.update(key, changes[key], vscode.ConfigurationTarget.Global);
  }
}

function same(a: SnapOptions, b: SnapOptions): boolean {
  return KEYS.every(k => a[k] === b[k]);
}

/** Sets a server's options (`designer/options`) and returns them as the server has them now; undefined when it cannot. */
export type SnapSender = (options: SnapOptions) => Promise<ServerSnapOptions | undefined>;

/** What `SnapMirror` reads, writes and logs (VS Code's settings; fakes in the tests). */
export interface SnapSettingsStore {
  read(): SnapOptions;
  write(changes: Partial<SnapOptions>): Promise<void>;
  log(message: string): void;
}

interface ServerState {
  readonly senders: SnapSender[];
  /** A send timed out: the server is skipped until it answers (a notification, or the answer to a background send). */
  unresponsive: boolean;
  probing: boolean;
  /** The server's options as last heard (a result or a notification), undefined before the first. */
  known: SnapOptions | undefined;
  version: number;
}

/**
 * Keeps the settings and every running server's snapping options in step. All of its work runs one step at a
 * time, in order:
 *
 * - `reconcile` (the settings changed, or a designer attached) sends the settings to each server whose options differ
 *   from them, once per server however many designers it has. A write of several settings one by one therefore never
 *   sends a half-written set: the reconcile its change events queue runs after the write, with every value written.
 * - `notified` (`designer/optionsChanged`, a toolbar button) drops options no newer than the ones the server already
 *   gave (a late notification of an older change, or the same notification heard by a second designer); otherwise it
 *   writes to the settings only what changed on that server, so a user's setting changed meanwhile is kept, and then
 *   reconciles, which passes the change on to the other servers and never back to the one it came from. When the
 *   server's options were never known (its first send failed), nothing tells what the button changed: the options are
 *   only taken as known, nothing is written, and the settings stay what the servers get.
 * - The servers are sent to in parallel. One that does not answer in time is marked unresponsive and skipped (no step
 *   waits for it again); a send to it still goes out in the background, and its answer, or a notification from it,
 *   brings it back.
 */
export class SnapMirror {
  private readonly servers = new Map<object, ServerState>();
  private queue: Promise<void> = Promise.resolve();

  constructor(private readonly store: SnapSettingsStore, private readonly timeoutMs = 10_000) {}

  /** A designer connected to a server: its sender can set the server's options. Returns what detaches it. */
  attach(server: object, send: SnapSender): () => void {
    let state = this.servers.get(server);
    if (!state) {
      state = { senders: [], known: undefined, version: -1, unresponsive: false, probing: false };
      this.servers.set(server, state);
    }

    state.senders.push(send);
    this.reconcile();
    return () => {
      const s = this.servers.get(server);
      if (!s) return;
      const i = s.senders.indexOf(send);
      if (i >= 0) s.senders.splice(i, 1);
      if (s.senders.length === 0) this.servers.delete(server);
    };
  }

  /** The server is gone (it exited): a new one starts its versions over. */
  forget(server: object): void {
    this.servers.delete(server);
  }

  /** Forgets the server when `exited` settles; once per server, however many designers attach to it. */
  forgetOnExit(server: object, exited: Promise<unknown>): void {
    if (this.watched.has(server)) return;
    this.watched.add(server);
    void exited.then(() => this.forget(server), () => this.forget(server));
  }

  private readonly watched = new WeakSet<object>();

  /** The settings changed: the servers take them. */
  reconcile(): void {
    this.enqueue(() => this.sendSettings());
  }

  /** A server announced its options (designer/optionsChanged). */
  notified(server: object, options: ServerSnapOptions): void {
    this.enqueue(async () => {
      const state = this.servers.get(server);
      if (!state || options.version <= state.version) return;
      state.unresponsive = false;
      const before = state.known;
      state.known = pick(options);
      state.version = options.version;
      if (!before) {
        // Never known (the first send failed): what changed cannot be told, so nothing is written.
        await this.sendSettings();
        return;
      }

      const settings = this.store.read();
      const changes: Partial<SnapOptions> = {};
      for (const key of KEYS) {
        if (options[key] !== before[key] && options[key] !== settings[key]) (changes as Record<string, unknown>)[key] = options[key];
      }

      if (Object.keys(changes).length > 0) await this.store.write(changes);
      await this.sendSettings();
    });
  }

  /** Resolves when everything queued is done, including the steps queued meanwhile (the tests wait for it). */
  async idle(): Promise<void> {
    let queue: Promise<void>;
    do {
      queue = this.queue;
      await queue;
    } while (queue !== this.queue);
  }

  private enqueue(step: () => Promise<void>): void {
    this.queue = this.queue.then(step).catch(e => this.store.log(`Could not mirror the snapping options: ${message(e)}`));
  }

  private async sendSettings(): Promise<void> {
    const settings = this.store.read();
    await Promise.all([...this.servers].map(async ([server, state]) => {
      if (state.known && same(state.known, settings)) return;
      if (state.unresponsive) {
        this.probe(server, state, settings);
        return;
      }

      try {
        this.adopt(server, state, await this.sendTo(state, settings));
      } catch (e) {
        if (e instanceof TimeoutError) state.unresponsive = true;
        // One server that cannot take them does not stop the others.
        this.store.log(`Could not set the snapping options: ${message(e)}`);
      }
    }));
  }

  // An unresponsive server: the settings go out in the background, outside the queue; when it answers, it is back.
  private probe(server: object, state: ServerState, settings: SnapOptions): void {
    const send = state.senders[0];
    if (state.probing || !send) return;
    state.probing = true;
    send(settings).then(
      result => this.enqueue(async () => {
        state.probing = false;
        if (!result || this.servers.get(server) !== state) return;
        state.unresponsive = false;
        this.adopt(server, state, result);
        await this.sendSettings(); // the settings may have changed since
      }),
      () => {
        state.probing = false;
      },
    );
  }

  private adopt(server: object, state: ServerState, result: ServerSnapOptions | undefined): void {
    if (result && result.version >= state.version && this.servers.get(server) === state) {
      state.known = pick(result);
      state.version = result.version;
    }
  }

  // Tries the server's designers one after the other until one delivers: one closed or failing connection does not
  // keep the server's other designers from it. A send that does not answer in time means the server itself does not
  // answer: its other designers are not tried (they would wait as long).
  private async sendTo(state: ServerState, settings: SnapOptions): Promise<ServerSnapOptions | undefined> {
    let failure: unknown;
    for (const send of [...state.senders]) {
      try {
        const result = await withTimeout(send(settings), this.timeoutMs);
        if (result) return result;
      } catch (e) {
        if (e instanceof TimeoutError) throw e;
        failure = e;
      }
    }

    if (failure !== undefined) throw failure;
    return undefined;
  }
}

class TimeoutError extends Error {}

function withTimeout<T>(promise: Promise<T>, ms: number): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new TimeoutError(`no answer in ${ms} ms`)), ms);
  });
  promise.catch(() => {}); // a late failure after the timeout is not an unhandled rejection
  return Promise.race([promise, timeout]).finally(() => clearTimeout(timer));
}

function pick(o: SnapOptions): SnapOptions {
  return { snapToGrid: o.snapToGrid, snapToSnapLines: o.snapToSnapLines, showGrid: o.showGrid, gridSize: o.gridSize };
}

function message(e: unknown): string {
  return e instanceof Error ? e.message : String(e);
}
