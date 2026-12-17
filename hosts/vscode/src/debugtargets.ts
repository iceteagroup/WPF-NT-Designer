// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// The debug targets the extension offers in Run and Debug (Windows, Linux, Linux through WSL, the browser, headless,
// macOS) and what each one launches: a "coreclr" configuration of the C# extension's debugger, with the variables that
// pick the platform backend. Nothing here imports vscode: debugging.ts is the adapter. npm run test:unit.
import { dirname } from 'node:path';

/** The product's names and the variables its applications read. */
export interface Product {
  /** The debugger type the extension contributes (package.json, debuggers). */
  readonly debugType: string;
  /** What the targets are called: "WPF NT: Windows". */
  readonly label: string;
  /** The variable that picks the platform backend. */
  readonly platformVariable: string;
  /** The variable with the remote backend's address. */
  readonly remoteVariable: string;
  /** The variable that turns the application's MCP server on. */
  readonly mcpVariable: string;
}

export const product: Product = {
  debugType: 'wpf-nt',
  label: 'WPF NT',
  platformVariable: 'WPFNT_PLATFORM',
  remoteVariable: 'WPFNT_REMOTE',
  mcpVariable: 'WPF_NT_MCP',
};

/** A debug target. */
export type Target = 'windows' | 'linux' | 'wsl' | 'browser' | 'headless' | 'macos';

export const targets: readonly Target[] = ['windows', 'linux', 'wsl', 'browser', 'headless', 'macos'];

const targetNames: Record<Target, string> = {
  windows: 'Windows',
  linux: 'Linux',
  wsl: 'Linux (WSL)',
  browser: 'Browser',
  headless: 'Headless',
  macos: 'macOS',
};

/** The platform backend of a target, or undefined where the system's own is chosen (Linux: X11 or Wayland, as the session has). */
const backends: Record<Target, string | undefined> = {
  windows: 'Windows',
  linux: undefined,
  wsl: undefined,
  browser: 'Remote',
  headless: 'Headless',
  macos: 'MacOS',
};

/** The targets that can run on a system: its own desktop, the browser and headless; on Windows also Linux through WSL. */
export function availableTargets(platform: NodeJS.Platform): Target[] {
  switch (platform) {
    case 'win32':
      return ['windows', 'wsl', 'browser', 'headless'];
    case 'darwin':
      return ['macos', 'browser', 'headless'];
    default:
      return ['linux', 'browser', 'headless'];
  }
}

/** The target F5 starts when nothing else is chosen: the system's own desktop. */
export function defaultTarget(platform: NodeJS.Platform): Target {
  return availableTargets(platform)[0];
}

/** Whether a value is a target. */
export function isTarget(value: unknown): value is Target {
  return typeof value === 'string' && (targets as readonly string[]).includes(value);
}

/** The name of a target's configuration: "WPF NT: Linux (WSL)". */
export function targetName(target: Target, p: Product = product): string {
  return `${p.label}: ${targetNames[target]}`;
}

/** The configuration of our debugger type for a target, as Run and Debug lists it and launch.json holds it. */
export interface TargetConfiguration {
  type: string;
  request: 'launch';
  name: string;
  target: Target;
  /** The project to run: a .csproj or .vbproj; none: the designer's, else the workspace's application. */
  project?: string;
  /** Whether the application's MCP server is on (headless: on unless false). */
  mcp?: boolean;
  /** More variables for the application. */
  env?: Record<string, string>;
  /** The arguments of the application. */
  args?: string[];
  noDebug?: boolean;
}

/** The configuration of a target. */
export function targetConfiguration(target: Target, p: Product = product): TargetConfiguration {
  return { type: p.debugType, request: 'launch', name: targetName(target, p), target };
}

/** The variables of the application for a target: the backend, the remote address, MCP. */
export function targetEnvironment(target: Target, options: { mcp?: boolean; remote?: string; env?: Record<string, string> }, p: Product = product): Record<string, string> {
  const env: Record<string, string> = {};
  const backend = backends[target];
  if (backend) {
    env[p.platformVariable] = backend;
  }

  if (target === 'browser') {
    env[p.remoteVariable] = options.remote ?? '127.0.0.1:8090';
  }

  if (options.mcp ?? target === 'headless') {
    env[p.mcpVariable] = '1';
  }

  return { ...env, ...options.env };
}

/** What the C# extension's debugger is given to launch a built application. */
export interface LaunchInput {
  readonly target: Target;
  readonly name: string;
  /** The built assembly (TargetPath). */
  readonly program: string;
  /** The project file. */
  readonly project: string;
  readonly env: Record<string, string>;
  readonly args?: readonly string[];
  readonly noDebug?: boolean;
  /** Linux through WSL: the paths inside WSL and its dotnet and debugger. */
  readonly wsl?: { readonly program: string; readonly cwd: string; readonly dotnet: string; readonly debugger: string };
}

/**
 * The "coreclr" configuration (the C# extension's debugger) of a target. Linux through WSL runs the assembly built on
 * Windows with WSL's dotnet, under the debugger installed in WSL, through a pipe (as Microsoft's "Debug .NET apps in
 * WSL" does); WSLg shows its windows on the Windows desktop.
 */
export function coreclrConfiguration(input: LaunchInput): Record<string, unknown> {
  const common = {
    type: 'coreclr',
    request: 'launch',
    name: input.name,
    env: input.env,
    console: 'internalConsole',
    stopAtEntry: false,
    ...(input.noDebug ? { noDebug: true } : {}),
  };
  if (input.target === 'wsl') {
    if (!input.wsl) {
      throw new Error('Linux (WSL) needs the paths inside WSL.');
    }

    return {
      ...common,
      program: input.wsl.dotnet,
      args: [input.wsl.program, ...(input.args ?? [])],
      cwd: input.wsl.cwd,
      pipeTransport: { pipeCwd: dirname(input.project), pipeProgram: 'wsl.exe', pipeArgs: ['-e', 'bash', '-c'], debuggerPath: input.wsl.debugger },
    };
  }

  return { ...common, program: input.program, args: [...(input.args ?? [])], cwd: dirname(input.project) };
}

/** The framework a desktop application is built for: TargetFramework, else the first of TargetFrameworks without a platform (net10.0 of net10.0;net10.0-android). */
export function desktopFramework(targetFramework: string | undefined, targetFrameworks: string | undefined): string | undefined {
  if (targetFramework?.trim()) {
    return targetFramework.trim();
  }

  const all = (targetFrameworks ?? '').split(';').map((f) => f.trim()).filter((f) => f.length > 0);
  return all.find((f) => !f.includes('-')) ?? all[0];
}

/** The properties of `dotnet msbuild -getProperty:A -getProperty:B`: JSON with Properties for more than one, the value alone for one. */
export function parseProperties(output: string, names: readonly string[]): Record<string, string> {
  const text = output.trim();
  if (names.length === 1) {
    return { [names[0]]: text };
  }

  const start = text.indexOf('{');
  const parsed = JSON.parse(start >= 0 ? text.slice(start) : text) as { Properties?: Record<string, string> };
  return parsed.Properties ?? {};
}

/** Whether a project file is an application: OutputType Exe or WinExe. */
export function isApplicationProject(text: string): boolean {
  return /<OutputType>\s*(Win)?Exe\s*<\/OutputType>/i.test(text);
}

/** The .NET SDK versions `dotnet --list-sdks` lists ("10.0.100 [C:\Program Files\dotnet\sdk]"). */
export function sdkVersions(output: string): string[] {
  return output.split(/\r?\n/).map((line) => /^\s*(\d+\.\d+\.\d+\S*)\s+\[/.exec(line)?.[1]).filter((v): v is string => v !== undefined);
}

/** The .NET SDK the applications need: 10 or later (they target net10.0). */
export const requiredSdkMajor = 10;

/** Whether one of the listed SDKs is the required major version or later. */
export function hasRequiredSdk(versions: readonly string[], major: number = requiredSdkMajor): boolean {
  return versions.some((v) => Number.parseInt(v, 10) >= major);
}

/** Whether `dotnet --list-runtimes` lists Microsoft.NETCore.App of a major version or later. */
export function hasRuntime(output: string, major: number = requiredSdkMajor): boolean {
  return output.split(/\r?\n/).some((line) => {
    const m = /^\s*Microsoft\.NETCore\.App\s+(\d+)\./.exec(line);
    return m !== null && Number.parseInt(m[1], 10) >= major;
  });
}

/** The major version of a framework (10 of net10.0), or undefined. */
export function frameworkMajor(framework: string | undefined): number | undefined {
  const m = /^net(\d+)\./.exec(framework ?? '');
  return m ? Number.parseInt(m[1], 10) : undefined;
}

/** The C# extensions: Microsoft's (VS Code's Marketplace) and the open-source build with netcoredbg (Open VSX). */
export const microsoftCSharp = 'ms-dotnettools.csharp';
export const openCSharp = 'muhammad-sammy.csharp';

/** The C# extension to install in an editor: Microsoft's in VS Code (its debugger is licensed for VS Code only), else the open-source one. */
export function csharpExtensionFor(uriScheme: string): string {
  return uriScheme === 'vscode' || uriScheme === 'vscode-insiders' ? microsoftCSharp : openCSharp;
}

/** Whether an extension's package.json contributes the "coreclr" debugger (any C# extension: Microsoft's, the open-source one, a fork's). */
export function contributesCoreclr(packageJson: unknown): boolean {
  const debuggers = (packageJson as { contributes?: { debuggers?: { type?: unknown }[] } } | undefined)?.contributes?.debuggers;
  return Array.isArray(debuggers) && debuggers.some((d) => d?.type === 'coreclr');
}

/** What is missing in WSL to run a target there, from the probe's lines (see wslProbeScript). */
export interface WslState {
  readonly dotnet?: string;
  readonly runtime: boolean;
  readonly debugger?: string;
  readonly display: boolean;
}

/** The shell script run in WSL that says where dotnet and the debugger are, whether .NET runs, and whether WSLg is there. */
export const wslProbeScript = [
  `d=$(command -v dotnet 2>/dev/null); [ -z "$d" ] && [ -x "$HOME/.dotnet/dotnet" ] && d="$HOME/.dotnet/dotnet"`,
  `echo "dotnet=$d"`,
  `[ -n "$d" ] && "$d" --list-runtimes 2>/dev/null | sed "s/^/runtime=/"`,
  `[ -x "$HOME/vsdbg/vsdbg" ] && echo "debugger=$HOME/vsdbg/vsdbg"`,
  `[ -n "$DISPLAY$WAYLAND_DISPLAY" ] && echo "display=1"`,
  `true`,
].join('; ');

/** Reads the probe's output. */
export function parseWslProbe(output: string, major: number = requiredSdkMajor): WslState {
  const lines = output.split(/\r?\n/).map((l) => l.trim());
  const value = (key: string) => lines.find((l) => l.startsWith(`${key}=`))?.slice(key.length + 1) || undefined;
  const runtimes = lines.filter((l) => l.startsWith('runtime=')).map((l) => l.slice('runtime='.length)).join('\n');
  return { dotnet: value('dotnet'), runtime: hasRuntime(runtimes, major), debugger: value('debugger'), display: value('display') === '1' };
}

/** The commands that install what WSL lacks, run in a terminal on Windows. */
export const wslSetup = {
  wsl: 'wsl --install',
  dotnet: (major: number) => `wsl -e bash -lc "curl -sSL https://dot.net/v1/dotnet-install.sh | bash /dev/stdin --channel ${major}.0 --runtime dotnet"`,
  debugger: `wsl -e bash -lc "curl -sSL https://aka.ms/getvsdbgsh | bash /dev/stdin -v latest -l ~/vsdbg"`,
  update: 'wsl --update',
};

export const links = {
  dotnet: 'https://dotnet.microsoft.com/download',
  wsl: 'https://learn.microsoft.com/windows/wsl/install',
  wslg: 'https://learn.microsoft.com/windows/wsl/tutorials/gui-apps',
};
