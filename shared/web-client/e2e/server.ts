// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { spawn, type ChildProcess } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';

/** A designer server started for a test. */
export interface RunningServer {
  port: number;
  url: string;
  process: ChildProcess;
  stop(): Promise<void>;
}

/**
 * Starts the designer server in standalone mode. DESIGNER_SERVER is the path to the built server
 * (the .dll, run with `dotnet`, or the executable). Each repository's CI sets it.
 */
export async function startServer(extraArgs: string[] = []): Promise<RunningServer> {
  const server = process.env.DESIGNER_SERVER;
  if (!server) throw new Error('Set DESIGNER_SERVER to the built designer server (.dll or executable).');
  // The designer's settings (Choose Items, Phase 16o) in a folder of the test's own, never the user's.
  const settings = extraArgs.includes('--settings-dir') ? undefined : mkdtempSync(join(tmpdir(), 'designer-settings-'));
  const args = ['--host', 'standalone', '--port', '0', '--no-browser', ...(settings ? ['--settings-dir', settings] : []), ...extraArgs];
  const child = server.endsWith('.dll')
    ? spawn('dotnet', [server, ...args], { stdio: ['ignore', 'pipe', 'pipe'] })
    : spawn(server, args, { stdio: ['ignore', 'pipe', 'pipe'] });
  child.stderr!.on('data', (chunk: Buffer) => process.stderr.write(chunk));

  const firstLine = await new Promise<string>((resolve, reject) => {
    const lines = createInterface({ input: child.stdout! });
    lines.once('line', line => resolve(line));
    child.once('exit', code => reject(new Error(`The designer server exited with code ${code} before it started.`)));
  });

  const startup = JSON.parse(firstLine) as { port: number; url: string };
  return {
    port: startup.port,
    url: startup.url,
    process: child,
    stop: () => new Promise<void>(resolve => {
      const done = (): void => {
        if (settings) rmSync(settings, { recursive: true, force: true });
        resolve();
      };
      if (child.exitCode !== null) {
        done();
        return;
      }

      child.once('exit', done);
      child.kill();
    }),
  };
}

/** Runs the server once with --render-out and returns the rendered BGRA premultiplied pixels. */
export async function renderOnce(args: string[]): Promise<{ width: number; height: number; pixels: Uint8Array }> {
  const { mkdtempSync, readFileSync } = await import('node:fs');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const server = process.env.DESIGNER_SERVER;
  if (!server) throw new Error('Set DESIGNER_SERVER to the built designer server (.dll or executable).');
  const output = join(mkdtempSync(join(tmpdir(), 'designer-render-')), 'render.bgra');
  const all = [...args, '--render-out', output];
  const child = server.endsWith('.dll')
    ? spawn('dotnet', [server, ...all], { stdio: ['ignore', 'ignore', 'inherit'] })
    : spawn(server, all, { stdio: ['ignore', 'ignore', 'inherit'] });
  const code = await new Promise<number | null>(resolve => child.once('exit', resolve));
  if (code !== 0) throw new Error(`--render-out failed with exit code ${code}`);
  const data = new Uint8Array(readFileSync(output));
  const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
  if (String.fromCharCode(...data.subarray(0, 4)) !== 'BGRA') throw new Error('Not a BGRA render file.');
  return { width: view.getUint32(4, true), height: view.getUint32(8, true), pixels: data.subarray(12) };
}
