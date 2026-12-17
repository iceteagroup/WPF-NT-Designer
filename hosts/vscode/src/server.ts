// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { spawn, type ChildProcess } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { existsSync, readdirSync } from 'node:fs';
import { dirname, join, parse } from 'node:path';
import { createInterface } from 'node:readline';
import * as vscode from 'vscode';
import { RpcClient } from './rpc';
import { snapArguments, snapSettings } from './snapping';

/** A running designer server: one per project (or one for XAML files outside any project). */
export interface DesignerServer {
  readonly port: number;
  readonly token: string;
  /** Whether it serves the MCP endpoint (wpfNT.designer.mcp when it started). */
  readonly mcp: boolean;
  readonly project: string | undefined;
  readonly exited: Promise<number | null>;
  /** The server's process id. */
  readonly pid: number | undefined;
}

/** One entry of the server's log (`log/entry`, Phase 16r): names, paths, positions and codes, never file contents. */
export interface LogEntry {
  level: string;
  category: string;
  message: string;
  time: string;
}

/** The output channel's line for a log entry: `[warning] Category: message`. */
export function logLine(entry: LogEntry): string {
  return `[${entry.level}] ${entry.category}: ${entry.message}`;
}

/**
 * A setting of the `wpfNT.designer` section. serverPath, dotnetPath and logLevel were `wpfntDesigner.*` before: a value
 * the user set under the old name is still read when the new one is not set.
 */
export function designerSetting<T>(key: string, fallback: T): T {
  const inspected = vscode.workspace.getConfiguration('wpfNT.designer').inspect<T>(key);
  const set = inspected && (inspected.workspaceFolderValue ?? inspected.workspaceValue ?? inspected.globalValue);
  if (set !== undefined) return set;
  const old = vscode.workspace.getConfiguration('wpfntDesigner').inspect<T>(key);
  const oldSet = old && (old.workspaceFolderValue ?? old.workspaceValue ?? old.globalValue);
  return oldSet !== undefined ? oldSet : (inspected?.defaultValue ?? fallback);
}

/** The level `log/subscribe` takes for the `wpfNT.designer.logLevel` setting (Information, Warning, ...). */
export function subscribeLevel(setting: string): string {
  const level = setting.toLowerCase();
  return ['trace', 'debug', 'information', 'warning', 'error', 'critical'].includes(level) ? level : 'information';
}

/**
 * Starts designer servers with `dotnet` (`--host vscode --port 0 --parent-pid`), passes each a random session token in
 * `WPFNT_DESIGNER_TOKEN` and reads the port from the first stdout line. Until the server is up its stderr goes to the
 * output channel; then a connection of the extension's own subscribes to the server's log (`log/subscribe`, Phase 16r)
 * at the configured level and writes each `log/entry` there. Neither ever contains file contents.
 */
export class ServerManager implements vscode.Disposable {
  private readonly servers = new Map<string, Promise<DesignerServer>>();
  private readonly processes = new Set<ChildProcess>();
  // The connections that receive the servers' logs (Phase 16r).
  private readonly connections = new Set<RpcClient>();
  private readonly running = new Map<string, DesignerServer>();
  // Each server's process, so a server no designer uses any more, or every server (a setting changed), can be stopped.
  private readonly children = new Map<DesignerServer, ChildProcess>();
  private readonly changed = new vscode.EventEmitter<void>();
  private disposed = false;
  private readonly stopped = new WeakSet<DesignerServer>();

  /** Fires when a server starts or stops (the MCP server definitions change). */
  readonly onDidChange = this.changed.event;

  constructor(private readonly extensionPath: string, private readonly log: Pick<vscode.OutputChannel, 'appendLine'>) {}

  /** Whether the extension is shutting down: a server that exits then is not restarted. */
  get isDisposed(): boolean {
    return this.disposed;
  }

  /** Whether a server was stopped on purpose (stop, stopAll) rather than crashed. */
  wasStopped(server: DesignerServer): boolean {
    return this.stopped.has(server);
  }

  /** Stops a server (no designer uses it any more, or it is to start again with new settings). */
  stop(server: DesignerServer): void {
    const child = this.children.get(server);
    if (!child) return;
    this.stopped.add(server);
    this.forget(server);
    this.log.appendLine(`Stopping the designer server${server.project ? ` for ${server.project}` : ''}.`);
    child.kill();
  }

  /**
   * Forgets a server that stopped or is stopping, so the next designer of its project starts a new one rather than
   * get this one (its exit is noticed a little later).
   */
  forget(server: DesignerServer): void {
    const key = server.project ?? '';
    if (this.running.get(key) === server) {
      this.servers.delete(key);
      this.running.delete(key);
      this.changed.fire();
    }
  }

  /** Stops every running server; the designers that use one start a new one (the settings changed). */
  stopAll(): void {
    for (const server of [...this.children.keys()]) this.stop(server);
  }

  /** The servers that are running, by project ('' for files outside a project). */
  get all(): readonly DesignerServer[] {
    return [...this.running.values()];
  }

  /** The server for the project that contains a XAML file, started on first use. */
  async forFile(file: string): Promise<DesignerServer> {
    const project = findProject(file);
    const key = project ?? '';
    let server = this.servers.get(key);
    if (!server) {
      server = this.start(project);
      this.servers.set(key, server);
      void server.then(s => {
        this.running.set(key, s);
        this.changed.fire();
        return s.exited;
      }, () => undefined).finally(() => {
        if (this.servers.get(key) === server) this.servers.delete(key);
        if (this.running.delete(key)) this.changed.fire();
      });
    }

    return server;
  }

  dispose(): void {
    this.disposed = true;
    for (const c of this.connections) c.close();
    this.connections.clear();
    for (const p of this.processes) p.kill();
    this.processes.clear();
    this.servers.clear();
    this.running.clear();
    this.children.clear();
    this.changed.dispose();
  }

  private async start(project: string | undefined): Promise<DesignerServer> {
    const serverPath = resolveServerPath(designerSetting<string>('serverPath', ''), this.extensionPath);
    const dotnet = designerSetting<string>('dotnetPath', 'dotnet') || 'dotnet';
    const args = ['--host', 'vscode', '--port', '0', '--parent-pid', String(process.pid), '--log-level', designerSetting<string>('logLevel', 'Information')];
    if (project) args.push('--project', project);
    const mcp = vscode.workspace.getConfiguration('wpfNT.designer').get<boolean>('mcp', true);
    if (mcp) args.push('--mcp');
    args.push(...snapArguments(snapSettings()));
    // Tests keep the designer's settings (Choose Items) in a folder of their own, never the user's.
    const settingsDir = process.env.WPFNT_DESIGNER_SETTINGS_DIR;
    if (settingsDir) args.push('--settings-dir', settingsDir);
    const token = randomBytes(32).toString('base64url');
    const env = { ...process.env, WPFNT_DESIGNER_TOKEN: token };
    const child = serverPath.endsWith('.dll')
      ? spawn(dotnet, [serverPath, ...args], { env, stdio: ['ignore', 'pipe', 'pipe'] })
      : spawn(serverPath, args, { env, stdio: ['ignore', 'pipe', 'pipe'] });
    this.processes.add(child);
    this.log.appendLine(`Starting the designer server${project ? ` for ${project}` : ''}.`);
    let subscribed = false;
    // The last lines of stderr, shown when the server fails after its log moved to the subscription (a crash dump).
    const tail: string[] = [];
    createInterface({ input: child.stderr! }).on('line', line => {
      if (!subscribed) this.log.appendLine(line);
      tail.push(line);
      if (tail.length > 40) tail.shift();
    });
    const exited = new Promise<number | null>(resolve => {
      child.once('exit', code => {
        this.processes.delete(child);
        if (subscribed && code !== 0 && code !== null && tail.length > 0) {
          this.log.appendLine('The designer server\'s last output:');
          for (const line of tail) this.log.appendLine(line);
        }
        this.log.appendLine(`The designer server exited with code ${code}.`);
        resolve(code);
      });
      child.once('error', e => {
        this.processes.delete(child);
        this.log.appendLine(`The designer server could not start: ${e.message}`);
        resolve(null);
      });
    });

    const firstLine = await Promise.race([
      new Promise<string>(resolve => createInterface({ input: child.stdout! }).once('line', resolve)),
      exited.then(code => {
        throw new Error(`The designer server exited (code ${code}) before it started. See the "WPF NT Designer" output.`);
      }),
    ]);
    const { port } = JSON.parse(firstLine) as { port: number };
    try {
      const logs = await RpcClient.connect(port, token);
      logs.on('log/entry', entry => this.log.appendLine(logLine(entry as LogEntry)));
      logs.notify('log/subscribe', { level: subscribeLevel(designerSetting<string>('logLevel', 'Information')) });
      subscribed = true;
      this.connections.add(logs);
      void exited.then(() => {
        this.connections.delete(logs);
        logs.close();
      });
    } catch (e) {
      this.log.appendLine(`The designer server's log is not shown here: ${e instanceof Error ? e.message : String(e)}`);
    }

    const server: DesignerServer = { port, token, project, exited, mcp, pid: child.pid };
    this.children.set(server, child);
    void exited.then(() => this.children.delete(server));
    return server;
  }
}

/** The configured server, else WPFNT_DESIGNER_SERVER (tests, development), else the server bundled in `server/`. */
export function resolveServerPath(configured: string, extensionPath: string): string {
  const candidates = [configured, process.env.WPFNT_DESIGNER_SERVER ?? '', join(extensionPath, 'server', 'WpfNT.Designer.Server.dll')];
  const found = candidates.find(c => c && existsSync(c));
  if (!found) {
    throw new Error('The designer server was not found. Set "wpfNT.designer.serverPath" to WpfNT.Designer.Server.dll.');
  }

  return found;
}

/**
 * The nearest project file (`*.csproj`, or a Visual Basic `*.vbproj`) in the file's folder or above; the first
 * one when a folder has several, a .csproj before a .vbproj.
 */
export function findProject(file: string): string | undefined {
  let dir = dirname(file);
  for (;;) {
    let entries: string[] = [];
    try {
      entries = readdirSync(dir);
    } catch {
      // unreadable folder: keep looking above
    }

    const project = entries.filter(e => e.toLowerCase().endsWith('.csproj')).sort()[0]
      ?? entries.filter(e => e.toLowerCase().endsWith('.vbproj')).sort()[0];
    if (project) return join(dir, project);
    const parent = dirname(dir);
    if (parent === dir || dir === parse(dir).root) return undefined;
    dir = parent;
  }
}
