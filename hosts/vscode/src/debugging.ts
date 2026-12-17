// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Running and debugging the application from VS Code: the requirements the extension cannot bring (the .NET SDK and a
// C# extension, checked at start with an install prompt), the debug targets in Run and Debug (debugtargets.ts), and F5
// in a designer. The targets launch with the C# extension's debugger ("coreclr"): Microsoft's in VS Code, the
// open-source one (netcoredbg) in the editors built on VS Code that use Open VSX.
import { execFile } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { createConnection, createServer } from 'node:net';
import { dirname, isAbsolute, join } from 'node:path';
import * as vscode from 'vscode';
import {
  availableTargets, contributesCoreclr, coreclrConfiguration, csharpExtensionFor, defaultTarget, desktopFramework, frameworkMajor, hasRequiredSdk,
  isApplicationProject, isTarget, links, parseProperties, parseWslProbe, product, requiredSdkMajor, sdkVersions, targetConfiguration,
  targetEnvironment, wslProbeScript, wslSetup, type Target, type TargetConfiguration,
} from './debugtargets';

/** What the debugging support needs from the extension. */
export interface DebuggingHost {
  /** The dotnet executable. */
  readonly dotnet: () => string;
  readonly log: (line: string) => void;
  /** The designer's custom editor view type (F5 in it starts the application). */
  readonly viewType: string;
  /** The prefix of the commands: winformsNT. */
  readonly commandPrefix: string;
  /** What the prompts call the extension: "WPF NT Designer". */
  readonly displayName: string;
}

/** Runs a program; resolves with its output, rejects with its output when it fails. */
function run(file: string, args: readonly string[], options: { cwd?: string; timeout?: number } = {}): Promise<string> {
  return new Promise((resolve, reject) => {
    execFile(file, args, { cwd: options.cwd, timeout: options.timeout ?? 120_000, maxBuffer: 16 * 1024 * 1024, windowsHide: true, env: { ...process.env, DOTNET_NOLOGO: '1', DOTNET_CLI_TELEMETRY_OPTOUT: process.env.DOTNET_CLI_TELEMETRY_OPTOUT ?? '1' } },
      (error, stdout, stderr) => error ? reject(new Error(`${stdout}${stderr}`.trim() || error.message)) : resolve(stdout));
  });
}

/** Whether a C# extension with a debugger is installed. */
export function hasCSharpDebugger(): boolean {
  return vscode.extensions.all.some((e) => contributesCoreclr(e.packageJSON));
}

/** Installs the C# extension that fits the editor; where it cannot (another marketplace), opens the Extensions view on C#. */
async function installCSharp(): Promise<void> {
  try {
    await vscode.commands.executeCommand('workbench.extensions.installExtension', csharpExtensionFor(vscode.env.uriScheme));
  } catch {
    await vscode.commands.executeCommand('workbench.extensions.search', 'C#');
  }
}

/** Offers the C# extension when none is installed; resolves with whether one is installed now. */
async function offerCSharp(host: DebuggingHost, why: string, dontShowKey?: { state: vscode.Memento; key: string }): Promise<boolean> {
  if (hasCSharpDebugger()) {
    return true;
  }

  const choices = ['Install C#', ...(dontShowKey ? ["Don't Show Again"] : [])];
  const choice = await vscode.window.showWarningMessage(`${host.displayName}: ${why}`, ...choices);
  if (choice === 'Install C#') {
    await installCSharp();
  } else if (choice === "Don't Show Again" && dontShowKey) {
    await dontShowKey.state.update(dontShowKey.key, true);
  }

  return hasCSharpDebugger();
}

/**
 * The requirements the extension cannot bring, checked once at start: a .NET SDK of the version the projects need
 * (building, running, the designer's server, dotnet new) and a C# extension (IntelliSense, debugging). Each is said
 * with a button that installs it, until Don't Show Again.
 */
export async function checkRequirements(context: vscode.ExtensionContext, host: DebuggingHost): Promise<void> {
  if (context.extensionMode === vscode.ExtensionMode.Test) {
    return;
  }

  const sdkKey = `${host.commandPrefix}.requirements.sdk.hidden`;
  if (!context.globalState.get<boolean>(sdkKey)) {
    let versions: string[] = [];
    try {
      versions = sdkVersions(await run(host.dotnet(), ['--list-sdks'], { timeout: 30_000 }));
    } catch {
      // No dotnet: said below.
    }

    host.log(`.NET SDKs: ${versions.length > 0 ? versions.join(', ') : 'none found'}`);
    if (!hasRequiredSdk(versions)) {
      const text = versions.length === 0
        ? `${host.displayName} needs the .NET SDK (${requiredSdkMajor} or later) to build, run and design projects. No .NET SDK was found.`
        : `${host.displayName} needs the .NET ${requiredSdkMajor} SDK or later. Installed: ${versions.join(', ')}.`;
      void vscode.window.showWarningMessage(text, 'Download .NET', "Don't Show Again").then(async (choice) => {
        if (choice === 'Download .NET') {
          await vscode.env.openExternal(vscode.Uri.parse(links.dotnet));
        } else if (choice === "Don't Show Again") {
          await context.globalState.update(sdkKey, true);
        }
      });
    }
  }

  const csharpKey = `${host.commandPrefix}.requirements.csharp.hidden`;
  if (!context.globalState.get<boolean>(csharpKey)) {
    void offerCSharp(host, 'install the C# extension for IntelliSense, code navigation and debugging.', { state: context.globalState, key: csharpKey });
  }
}

/** The application projects of the workspace (OutputType Exe or WinExe). */
async function applicationProjects(): Promise<string[]> {
  const files = await vscode.workspace.findFiles('**/*.{csproj,vbproj}', '**/{bin,obj,node_modules,.git}/**', 200);
  return files.map((f) => f.fsPath).filter((file) => {
    try {
      return isApplicationProject(readFileSync(file, 'utf8'));
    } catch {
      return false;
    }
  }).sort();
}

/** The nearest project of a file: the first folder up with a .csproj or .vbproj. */
function projectOf(file: string): string | undefined {
  for (let folder = dirname(file); ; folder = dirname(folder)) {
    for (const extension of ['.csproj', '.vbproj']) {
      try {
        const found = readdirSync(folder).find((f) => f.toLowerCase().endsWith(extension));
        if (found) {
          return join(folder, found);
        }
      } catch {
        // An unreadable folder: go on up.
      }
    }

    if (dirname(folder) === folder) {
      return undefined;
    }
  }
}

/** The file of the active designer (a custom editor of the view type), or undefined. */
function activeDesignerFile(viewType: string): vscode.Uri | undefined {
  const input = vscode.window.tabGroups.activeTabGroup.activeTab?.input;
  return input instanceof vscode.TabInputCustom && input.viewType === viewType ? input.uri : undefined;
}

/** The project a target runs: the configuration's, the active designer's or editor's when it is an application, else the workspace's (asked when several). */
async function chooseProject(configured: string | undefined, folder: vscode.WorkspaceFolder | undefined, host: DebuggingHost, state: vscode.Memento): Promise<string | undefined> {
  if (configured) {
    const path = configured.replace(/\$\{workspaceFolder\}/g, folder?.uri.fsPath ?? '');
    return isAbsolute(path) ? path : join(folder?.uri.fsPath ?? '', path);
  }

  const active = activeDesignerFile(host.viewType) ?? vscode.window.activeTextEditor?.document.uri;
  const near = active?.scheme === 'file' ? projectOf(active.fsPath) : undefined;
  const projects = await applicationProjects();
  if (near && projects.includes(near)) {
    return near;
  }

  if (projects.length <= 1) {
    return projects[0] ?? near;
  }

  const key = `${host.commandPrefix}.debug.project`;
  const last = state.get<string>(key);
  const items = projects.map((p) => ({ label: vscode.workspace.asRelativePath(p), path: p }));
  items.sort((a, b) => (a.path === last ? -1 : b.path === last ? 1 : 0));
  const picked = await vscode.window.showQuickPick(items, { placeHolder: 'The project to run' });
  if (picked) {
    await state.update(key, picked.path);
  }

  return picked?.path;
}

/** Builds a project in a task (its output in the terminal, its errors in Problems); resolves with whether it built. */
async function build(dotnet: string, project: string, framework: string | undefined, folder: vscode.WorkspaceFolder | undefined): Promise<boolean> {
  const args = ['build', project, '-c', 'Debug', '-nologo', ...(framework ? ['-f', framework] : [])];
  const task = new vscode.Task({ type: 'process' }, folder ?? vscode.TaskScope.Workspace, `build ${vscode.workspace.asRelativePath(project)}`, product.label,
    new vscode.ProcessExecution(dotnet, args, { cwd: dirname(project) }), '$msCompile');
  task.presentationOptions = { reveal: vscode.TaskRevealKind.Silent, clear: true };
  task.group = vscode.TaskGroup.Build;
  const execution = await vscode.tasks.executeTask(task);
  return new Promise((resolve) => {
    const done = vscode.tasks.onDidEndTaskProcess((e) => {
      if (e.execution === execution) {
        done.dispose();
        resolve(e.exitCode === 0);
      }
    });
  });
}

/** A free port on 127.0.0.1, from 8090 up. */
function freePort(from = 8090): Promise<number> {
  return new Promise((resolve) => {
    const server = createServer();
    server.once('error', () => resolve(from < 8190 ? freePort(from + 1) : 0));
    server.listen(from, '127.0.0.1', () => server.close(() => resolve(from)));
  });
}

/** Opens the page of the remote backend once the application listens (up to two minutes). */
function openWhenListening(port: number): void {
  const deadline = Date.now() + 120_000;
  const attempt = () => {
    const socket = createConnection({ port, host: '127.0.0.1' });
    socket.once('connect', () => {
      socket.destroy();
      void vscode.env.openExternal(vscode.Uri.parse(`http://127.0.0.1:${port}/`));
    });
    socket.once('error', () => {
      socket.destroy();
      if (Date.now() < deadline) {
        setTimeout(attempt, 500);
      }
    });
  };
  setTimeout(attempt, 1000);
}

/** Opens a terminal that runs a command (an installation the user watches). */
function runInTerminal(name: string, command: string): void {
  const terminal = vscode.window.createTerminal({ name });
  terminal.show();
  terminal.sendText(command);
}

/**
 * Checks WSL for Linux (WSL): WSL and a distribution, .NET in it, the debugger in it, WSLg. What is missing is said with
 * a button that installs it in a terminal. Resolves with the paths of dotnet and the debugger, or undefined.
 */
async function checkWsl(major: number, host: DebuggingHost): Promise<{ dotnet: string; debugger: string } | undefined> {
  let output: string;
  try {
    output = await run('wsl.exe', ['-e', 'bash', '-lc', wslProbeScript], { timeout: 60_000 });
  } catch (error) {
    host.log(`WSL: ${(error as Error).message}`);
    const choice = await vscode.window.showErrorMessage('Linux (WSL) needs WSL 2 with a Linux distribution. Install it, restart Windows, then try again.', 'Install WSL', 'Learn More');
    if (choice === 'Install WSL') {
      runInTerminal('Install WSL', wslSetup.wsl);
    } else if (choice === 'Learn More') {
      await vscode.env.openExternal(vscode.Uri.parse(links.wsl));
    }

    return undefined;
  }

  const state = parseWslProbe(output, major);
  host.log(`WSL: dotnet ${state.dotnet ?? 'missing'}, .NET ${major}+ runtime ${state.runtime ? 'found' : 'missing'}, debugger ${state.debugger ?? 'missing'}, WSLg ${state.display ? 'found' : 'missing'}`);
  if (!state.dotnet || !state.runtime) {
    if (await vscode.window.showErrorMessage(`Linux (WSL) needs the .NET ${major} runtime in WSL.`, 'Install in WSL') === 'Install in WSL') {
      runInTerminal('Install .NET in WSL', wslSetup.dotnet(major));
    }

    return undefined;
  }

  if (!state.debugger) {
    if (await vscode.window.showErrorMessage('Linux (WSL) needs the .NET debugger (vsdbg) in WSL.', 'Install in WSL') === 'Install in WSL') {
      runInTerminal('Install the debugger in WSL', wslSetup.debugger);
    }

    return undefined;
  }

  if (!state.display) {
    const choice = await vscode.window.showWarningMessage("WSL has no display (WSLg): the application's windows cannot show. Update WSL, then restart it.", 'Update WSL', 'Learn More', 'Run Anyway');
    if (choice === 'Update WSL') {
      runInTerminal('Update WSL', wslSetup.update);
      return undefined;
    } else if (choice === 'Learn More') {
      await vscode.env.openExternal(vscode.Uri.parse(links.wslg));
      return undefined;
    } else if (choice !== 'Run Anyway') {
      return undefined;
    }
  }

  return { dotnet: state.dotnet.replace(/^~/, '$HOME'), debugger: state.debugger };
}

/** A Windows path as WSL sees it (wslpath). */
async function wslPath(path: string): Promise<string> {
  return (await run('wsl.exe', ['-e', 'wslpath', '-a', path], { timeout: 30_000 })).trim();
}

/** The debug configurations of the targets on this system: in the Run and Debug list (dynamic) and for a new launch.json. */
function targetConfigurations(): vscode.DebugConfiguration[] {
  return availableTargets(process.platform).map((t) => targetConfiguration(t));
}

/** The targets for a new launch.json, and what each one launches. */
class TargetProvider implements vscode.DebugConfigurationProvider {
  constructor(private readonly host: DebuggingHost, private readonly state: vscode.Memento) {}

  provideDebugConfigurations(): vscode.DebugConfiguration[] {
    return targetConfigurations();
  }

  /** Resolves a target to the C# extension's "coreclr" configuration: the project chosen and built, the backend set. */
  async resolveDebugConfiguration(folder: vscode.WorkspaceFolder | undefined, debugConfiguration: vscode.DebugConfiguration): Promise<vscode.DebugConfiguration | undefined> {
    const config = debugConfiguration as Partial<TargetConfiguration> & vscode.DebugConfiguration;
    // F5 with no launch.json and this debugger chosen: the system's own desktop.
    const target: Target = isTarget(config.target) ? config.target : defaultTarget(process.platform);
    if (!availableTargets(process.platform).includes(target)) {
      void vscode.window.showErrorMessage(`${product.label}: the target ${target} does not run on this system.`);
      return undefined;
    }

    if (!await offerCSharp(this.host, 'running and debugging needs the C# extension (its debugger). Install it, then start again.')) {
      return undefined;
    }

    const project = await chooseProject(config.project, folder, this.host, this.state);
    if (!project || !existsSync(project)) {
      void vscode.window.showErrorMessage(project ? `${product.label}: the project ${project} does not exist.` : `${product.label}: no application project (OutputType Exe or WinExe) was found.`);
      return undefined;
    }

    const dotnet = this.host.dotnet();
    let framework: string | undefined;
    let program: string;
    try {
      const frameworks = parseProperties(await run(dotnet, ['msbuild', project, '-nologo', '-getProperty:TargetFramework', '-getProperty:TargetFrameworks']), ['TargetFramework', 'TargetFrameworks']);
      framework = desktopFramework(frameworks.TargetFramework, frameworks.TargetFrameworks);
      program = parseProperties(await run(dotnet, ['msbuild', project, '-nologo', '-getProperty:TargetPath', '-p:Configuration=Debug', ...(framework ? [`-p:TargetFramework=${framework}`] : [])]), ['TargetPath']).TargetPath;
    } catch (error) {
      this.host.log(`${product.label}: ${(error as Error).message}`);
      void vscode.window.showErrorMessage(`${product.label}: the project could not be read (is the .NET SDK installed?). See the output.`);
      return undefined;
    }

    // Linux (WSL): what WSL lacks is said before the build.
    const wsl = target === 'wsl' ? await checkWsl(frameworkMajor(framework) ?? requiredSdkMajor, this.host) : undefined;
    if (target === 'wsl' && !wsl) {
      return undefined;
    }

    if (!await build(dotnet, project, framework, folder)) {
      void vscode.window.showErrorMessage(`${product.label}: the build failed. See the terminal and the Problems view.`);
      return undefined;
    }

    const port = target === 'browser' ? await freePort() : 0;
    const env = targetEnvironment(target, { mcp: config.mcp, remote: port ? `127.0.0.1:${port}` : undefined, env: config.env });
    const resolved = coreclrConfiguration({
      target,
      name: config.name || targetConfiguration(target).name,
      program,
      project,
      env,
      args: config.args,
      noDebug: config.noDebug,
      wsl: wsl ? { program: await wslPath(program), cwd: await wslPath(dirname(project)), dotnet: wsl.dotnet, debugger: wsl.debugger } : undefined,
    });
    if (port) {
      openWhenListening(port);
    }

    this.host.log(`${product.label}: ${JSON.stringify(resolved)}`);
    return resolved as vscode.DebugConfiguration;
  }
}

/** F5 and Ctrl+F5 in a designer: launch.json's selected configuration when there is one, else the system's own desktop. */
async function startFromDesigner(host: DebuggingHost, noDebug: boolean): Promise<void> {
  const file = activeDesignerFile(host.viewType);
  const folder = file ? vscode.workspace.getWorkspaceFolder(file) : vscode.workspace.workspaceFolders?.[0];
  const configurations = vscode.workspace.getConfiguration('launch', folder?.uri).get<unknown[]>('configurations') ?? [];
  if (configurations.length > 0) {
    await vscode.commands.executeCommand(noDebug ? 'workbench.action.debug.run' : 'workbench.action.debug.start');
    return;
  }

  const project = file ? projectOf(file.fsPath) : undefined;
  const config: TargetConfiguration = { ...targetConfiguration(defaultTarget(process.platform)), ...(project ? { project } : {}), ...(noDebug ? { noDebug } : {}) };
  await vscode.debug.startDebugging(folder, config as vscode.DebugConfiguration, { noDebug });
}

/** Registers the debug targets and the F5 commands. */
export function registerDebugging(context: vscode.ExtensionContext, host: DebuggingHost): vscode.Disposable[] {
  const provider = new TargetProvider(host, context.workspaceState);
  return [
    // Two providers: the dynamic one only lists the targets (a resolver registered twice would run twice).
    vscode.debug.registerDebugConfigurationProvider(product.debugType, { provideDebugConfigurations: targetConfigurations }, vscode.DebugConfigurationProviderTriggerKind.Dynamic),
    vscode.debug.registerDebugConfigurationProvider(product.debugType, provider, vscode.DebugConfigurationProviderTriggerKind.Initial),
    vscode.commands.registerCommand(`${host.commandPrefix}.debug.start`, () => startFromDesigner(host, false)),
    vscode.commands.registerCommand(`${host.commandPrefix}.debug.run`, () => startFromDesigner(host, true)),
  ];
}
