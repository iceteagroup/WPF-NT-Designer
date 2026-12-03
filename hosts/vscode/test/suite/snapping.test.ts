// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import * as assert from 'node:assert/strict';
import { SnapMirror, snapArguments, validGridSize, type ServerSnapOptions, type SnapOptions } from '../../src/snapping';

// Phase 16b: SnapMirror keeps the settings and every server's snapping options in step. These tests drive it
// with fake settings and fake servers, so the orders the review found (a late notification, two quick changes, several
// designers and servers) happen every time.

const DEFAULTS: SnapOptions = { snapToGrid: false, snapToSnapLines: true, showGrid: false, gridSize: 8 };

/** A fake server as `designer/options` behaves: sets the given values, adds one to the version when they change. */
class FakeServer {
  options: ServerSnapOptions = { ...DEFAULTS, version: 0 };
  readonly received: SnapOptions[] = [];
  failing = false;

  readonly send = async (o: SnapOptions): Promise<ServerSnapOptions> => {
    if (this.failing) throw new Error('connection lost');
    this.received.push(o);
    this.set(o);
    return this.options;
  };

  set(o: Partial<SnapOptions>): ServerSnapOptions {
    const next = { ...this.options, ...o };
    if (next.snapToGrid !== this.options.snapToGrid || next.snapToSnapLines !== this.options.snapToSnapLines || next.showGrid !== this.options.showGrid || next.gridSize !== this.options.gridSize) {
      next.version = this.options.version + 1;
    }

    this.options = next;
    return next;
  }
}

/** Fake settings: writes are counted; a write fires the reconcile its change event would. */
function fakeStore(initial: SnapOptions = DEFAULTS): { settings: SnapOptions; writes: Partial<SnapOptions>[]; mirror: SnapMirror } {
  const state = { settings: { ...initial }, writes: [] as Partial<SnapOptions>[], mirror: undefined as unknown as SnapMirror };
  state.mirror = new SnapMirror({
    read: () => ({ ...state.settings }),
    write: async changes => {
      state.writes.push(changes);
      // As VS Code does, one key at a time, each with its change event.
      for (const [k, v] of Object.entries(changes)) {
        (state.settings as unknown as Record<string, unknown>)[k] = v;
        state.mirror.reconcile();
        await Promise.resolve();
      }
    },
    log: () => {},
  });
  return state;
}

describe('SnapMirror (Phase 16b)', () => {
  it('ignores a late notification of an older change and keeps the user\'s newer setting', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, server.send);
    await store.mirror.idle();

    // A toolbar button turned grid snapping on (version 1); its notification is still on its way when the user sets
    // the grid size to 16.
    const stale = server.set({ snapToGrid: true });
    store.settings.gridSize = 16;
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.equal(server.options.gridSize, 16);
    store.mirror.notified(server, { ...stale, gridSize: 8 });
    await store.mirror.idle();
    assert.equal(store.settings.gridSize, 16); // not written back to 8
    assert.equal(server.options.gridSize, 16);
  });

  it('a notification writes only what changed on the server, not the settings changed meanwhile', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, server.send);
    await store.mirror.idle();

    const announced = server.set({ showGrid: true }); // the toolbar
    store.settings.gridSize = 16; // the user, before the notification is handled
    store.mirror.notified(server, announced);
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.deepEqual(store.writes, [{ showGrid: true }]);
    assert.deepEqual({ ...store.settings }, { ...DEFAULTS, showGrid: true, gridSize: 16 });
    assert.equal(server.options.gridSize, 16);
    assert.equal(server.options.showGrid, true);
  });

  it('two quick setting changes both reach the server, sent with every value written', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, server.send);
    await store.mirror.idle();
    server.received.length = 0;

    store.settings.snapToGrid = true;
    store.mirror.reconcile();
    store.settings.gridSize = 16;
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.deepEqual(server.received, [{ ...DEFAULTS, snapToGrid: true, gridSize: 16 }]); // once, the second has nothing left to send
    assert.equal(server.options.version, 1);
  });

  it('a write-back of several values never sends a half-written set back', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, server.send);
    await store.mirror.idle();
    server.received.length = 0;

    store.mirror.notified(server, server.set({ showGrid: true, snapToSnapLines: false }));
    await store.mirror.idle();
    assert.deepEqual(store.writes, [{ snapToSnapLines: false, showGrid: true }]);
    assert.deepEqual(server.received, []); // the server already has them
  });

  it('several designers on one server: one send, one write', async () => {
    const store = fakeStore({ ...DEFAULTS, gridSize: 12 });
    const server = new FakeServer();
    const sends: string[] = [];
    store.mirror.attach(server, o => (sends.push('a'), server.send(o)));
    store.mirror.attach(server, o => (sends.push('b'), server.send(o)));
    await store.mirror.idle();
    assert.deepEqual(sends, ['a']);

    const announced = server.set({ snapToGrid: true });
    store.mirror.notified(server, announced); // heard by the first designer's connection
    store.mirror.notified(server, announced); // and by the second's
    await store.mirror.idle();
    assert.deepEqual(store.writes, [{ snapToGrid: true }]);
    assert.deepEqual(sends, ['a']);
  });

  it('passes a toolbar change on to the other servers only, once', async () => {
    const store = fakeStore();
    const a = new FakeServer();
    const b = new FakeServer();
    const c = new FakeServer();
    for (const s of [a, b, c]) store.mirror.attach(s, s.send);
    await store.mirror.idle();
    for (const s of [a, b, c]) s.received.length = 0;

    store.mirror.notified(a, a.set({ snapToGrid: true }));
    await store.mirror.idle();
    assert.deepEqual(a.received, []); // not back to where it came from
    assert.deepEqual(b.received, [{ ...DEFAULTS, snapToGrid: true }]);
    assert.deepEqual(c.received, [{ ...DEFAULTS, snapToGrid: true }]);

    // B and C announce what they were sent: nothing more is forwarded or written.
    store.mirror.notified(b, b.options);
    store.mirror.notified(c, c.options);
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.equal(a.received.length + b.received.length + c.received.length, 2);
    assert.equal(store.writes.length, 1);
  });

  it('a server that cannot take the options does not stop the others', async () => {
    const store = fakeStore();
    const a = new FakeServer();
    const b = new FakeServer();
    store.mirror.attach(a, a.send);
    store.mirror.attach(b, b.send);
    await store.mirror.idle();
    a.failing = true;
    store.settings.showGrid = true;
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.equal(b.options.showGrid, true);
  });

  it('a failing designer connection does not keep the server\'s other designer from it, nor a hung one the mirror', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, () => Promise.reject(new Error('connection lost')));
    store.mirror.attach(server, server.send);
    await store.mirror.idle();
    store.settings.showGrid = true;
    store.mirror.reconcile();
    await store.mirror.idle();
    assert.equal(server.options.showGrid, true);

    const hung = new FakeServer();
    const mirror = new SnapMirror({ read: () => ({ ...DEFAULTS, snapToGrid: true }), write: async () => {}, log: () => {} }, 50);
    const other = new FakeServer();
    mirror.attach(hung, () => new Promise(() => {}));
    mirror.attach(other, other.send);
    await mirror.idle();
    assert.equal(other.options.snapToGrid, true);
  });

  it('a hung server is skipped after its first timeout: a toolbar change on a healthy one propagates at once', async () => {
    const store = fakeStore();
    const b = new FakeServer();
    const c = new FakeServer();
    // A mirror with a short timeout over the same fake settings.
    const quick = new SnapMirror({ read: () => ({ ...store.settings }), write: async ch => { Object.assign(store.settings, ch); store.writes.push(ch); }, log: () => {} }, 1000);
    let answer: ((o: ServerSnapOptions) => void) | undefined;
    const hung = new FakeServer();
    const hungSends: SnapOptions[] = [];
    // Three designers on the hung server: a timeout is waited for once, not once per designer.
    for (let i = 0; i < 3; i++) quick.attach(hung, o => (hungSends.push(o), new Promise(r => { answer = r; })));
    quick.attach(b, b.send);
    quick.attach(c, c.send);
    let started = Date.now();
    await quick.idle();
    assert.ok(Date.now() - started < 2500, `the first reconcile waited ${Date.now() - started} ms`); // parallel, one timeout
    // One send timed out (the others' reconciles found the server unresponsive and sent once more in the background).
    assert.equal(hungSends.length, 2);

    started = Date.now();
    quick.notified(b, b.set({ snapToGrid: true }));
    await quick.idle();
    assert.ok(Date.now() - started < 500, `the toolbar change took ${Date.now() - started} ms`);
    assert.equal(store.settings.snapToGrid, true);
    assert.equal(c.options.snapToGrid, true);
    assert.equal(hungSends.length, 2); // the background send is still out: nothing more is sent or waited for

    // The hung server answers at last: it is back, and is sent the settings that changed meanwhile.
    answer!(hung.set(hungSends[1]!));
    await new Promise(r => setTimeout(r, 0));
    await quick.idle();
    assert.equal(hungSends.length, 3);
    assert.equal(hungSends[2]!.snapToGrid, true);
  });

  it('a notification from a server whose options were never known writes nothing', async () => {
    const store = fakeStore({ ...DEFAULTS, gridSize: 16 });
    const server = new FakeServer();
    let fail = true;
    store.mirror.attach(server, o => (fail ? Promise.reject(new Error('not yet')) : server.send(o)));
    await store.mirror.idle();
    fail = false;
    // The server still has its own values (grid 8, snap lines off); a toolbar click turns the grid on.
    server.set({ snapToSnapLines: false });
    store.mirror.notified(server, server.set({ showGrid: true }));
    await store.mirror.idle();
    assert.deepEqual(store.writes, []); // none of the server's stale values reach the settings
    assert.deepEqual({ ...store.settings }, { ...DEFAULTS, gridSize: 16 });
    assert.equal(server.options.gridSize, 16); // the settings are what the server gets
  });

  it('a restarted server (a new one after forget) is heard from version 1 again', async () => {
    const store = fakeStore();
    const server = new FakeServer();
    store.mirror.attach(server, server.send);
    await store.mirror.idle();
    store.mirror.notified(server, server.set({ showGrid: true }));
    store.mirror.notified(server, server.set({ showGrid: false }));
    await store.mirror.idle();
    store.mirror.forget(server);

    const restarted = new FakeServer();
    store.mirror.attach(restarted, restarted.send);
    await store.mirror.idle();
    store.mirror.notified(restarted, restarted.set({ snapToGrid: true }));
    await store.mirror.idle();
    assert.equal(store.settings.snapToGrid, true);
  });

  it('never passes an invalid grid size', () => {
    for (const bad of [Number.NaN, Number.POSITIVE_INFINITY, 0, 1, 101, -8, '16' as unknown, undefined]) assert.equal(validGridSize(bad), 8);
    assert.equal(validGridSize(2), 2);
    assert.equal(validGridSize(12.5), 12.5);
    assert.deepEqual(snapArguments({ ...DEFAULTS, gridSize: Number.NaN }), []);
    assert.deepEqual(snapArguments({ ...DEFAULTS, gridSize: 16 }), ['--grid-size', '16']);
  });
});
