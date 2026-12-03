// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import WebSocket from 'ws';

/** A DevTools target of the VS Code window under test (the workbench page, or a webview's frame). */
interface Target {
  id: string;
  type: string;
  url: string;
  webSocketDebuggerUrl?: string;
}

/**
 * A minimal DevTools client for the tests (Phase 16f): the window under test is started with a remote debugging port
 * on 127.0.0.1 (runTest.ts), so a test can type and press keys in the designer's webview as a user does, through VS
 * Code's own key handling.
 */
export class DevTools {
  private next = 1;
  private readonly pending = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void }>();

  private constructor(private readonly socket: WebSocket) {
    socket.on('message', data => {
      const message = JSON.parse(String(data)) as { id?: number; result?: unknown; error?: { message: string } };
      const waiter = message.id === undefined ? undefined : this.pending.get(message.id);
      if (!waiter) return;
      this.pending.delete(message.id!);
      if (message.error) waiter.reject(new Error(message.error.message));
      else waiter.resolve(message.result);
    });
  }

  static async targets(port: number): Promise<Target[]> {
    const response = await fetch(`http://127.0.0.1:${port}/json/list`);
    return await response.json() as Target[];
  }

  static async connect(target: Target): Promise<DevTools> {
    const socket = new WebSocket(target.webSocketDebuggerUrl!);
    await new Promise<void>((resolve, reject) => {
      socket.once('open', () => resolve());
      socket.once('error', reject);
    });
    return new DevTools(socket);
  }

  send<T = unknown>(method: string, params: object = {}): Promise<T> {
    const id = this.next++;
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, { resolve: v => resolve(v as T), reject });
      this.socket.send(JSON.stringify({ id, method, params }));
    });
  }

  /** Evaluates an expression (awaiting a promise) and returns its value. */
  async evaluate<T>(expression: string): Promise<T> {
    const result = await this.send<{ result: { value: T }; exceptionDetails?: { text: string; exception?: { description?: string } } }>('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
    return result.result.value;
  }

  /**
   * Presses a key with the platform's command modifier, Ctrl (Cmd on macOS, where VS Code's undo is Cmd+Z), as a user
   * does: down and up, routed by the browser to the focused frame.
   */
  async ctrlKey(key: string, code: string, keyCode: number): Promise<void> {
    const modifiers = process.platform === 'darwin' ? 4 : 2;
    for (const type of ['rawKeyDown', 'keyUp']) {
      await this.send('Input.dispatchKeyEvent', { type, modifiers, key, code, windowsVirtualKeyCode: keyCode, nativeVirtualKeyCode: keyCode });
    }
  }

  /**
   * Presses a key (down and up, or one of them) with modifiers (1 Alt, 2 Ctrl, 4 Meta, 8 Shift), routed by the browser
   * to the focused frame as a user's key is (Phase 16l: Tab, F2, Space in the designer's webview).
   */
  async key(key: string, code: string, keyCode: number, options: { modifiers?: number; type?: 'down' | 'up'; text?: string } = {}): Promise<void> {
    const types = options.type === 'down' ? ['rawKeyDown'] : options.type === 'up' ? ['keyUp'] : ['rawKeyDown', 'keyUp'];
    for (const type of types) {
      await this.send('Input.dispatchKeyEvent', { type, modifiers: options.modifiers ?? 0, key, code, windowsVirtualKeyCode: keyCode, nativeVirtualKeyCode: keyCode });
      // A key that types a character (Space) also sends it, as a real key press does.
      if (type === 'rawKeyDown' && options.text) await this.send('Input.dispatchKeyEvent', { type: 'char', modifiers: options.modifiers ?? 0, text: options.text, key, code });
    }
  }

  /** Clicks (or with clickCount 2, double-clicks) at a point of this target's viewport, as a user's mouse does, with modifiers as for `key` (Phase 16l). */
  async click(x: number, y: number, clickCount = 1, modifiers = 0): Promise<void> {
    await this.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, modifiers });
    for (let i = 1; i <= clickCount; i++) {
      await this.send('Input.dispatchMouseEvent', { type: 'mousePressed', x, y, button: 'left', buttons: 1, clickCount: i, modifiers });
      await this.send('Input.dispatchMouseEvent', { type: 'mouseReleased', x, y, button: 'left', buttons: 0, clickCount: i, modifiers });
    }
  }

  close(): void {
    this.socket.close();
  }
}
