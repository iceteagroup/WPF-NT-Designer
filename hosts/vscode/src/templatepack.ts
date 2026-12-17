// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// The template pack the extension bundles (IceTeaGroup.WPF-NT.Templates, the dotnet new templates of WPF NT) and the arguments of
// dotnet new: no VS Code here, so the unit tests run on plain Node.
import { readdirSync } from 'node:fs';
import { join } from 'node:path';

/** A template of the pack: its short name for dotnet new, and what the pickers show. */
export interface TemplateInfo {
  readonly shortName: string;
  readonly label: string;
  readonly description: string;
}

/** The pack of this extension: its package id, the project and item templates, and the options of the app template. */
export const pack = {
  id: 'IceTeaGroup.WPF-NT.Templates',
  stack: 'WPF NT',
  app: 'wpf-nt',
  projects: [
    { shortName: 'wpf-nt', label: 'WPF NT App', description: 'A WPF application for WPF NT: one project for Windows, macOS and Linux, with optional Android, iOS and browser (WebAssembly) heads, a theme, MCP for AI agents and fluent markup.' },
    { shortName: 'wpf-nt-customcontrollib', label: 'WPF NT Custom Control Library', description: 'A library of WPF NT custom (lookless) controls, their default styles in Themes/Generic.xaml.' },
    { shortName: 'wpf-nt-lib', label: 'WPF NT Class Library', description: 'A class library that references WPF-NT: code shared by WPF NT apps.' },
    { shortName: 'wpf-nt-test', label: 'WPF NT UI Tests', description: 'An xUnit project that runs WPF NT windows on the headless platform (HeadlessApp): clicks, typing, assertions and screenshots, on any machine.' },
    { shortName: 'wpf-nt-usercontrollib', label: 'WPF NT User Control Library', description: 'A library of WPF NT user controls (XAML and code-behind), compiled by the markup compiler.' },
  ] as readonly TemplateInfo[],
  items: [
    { shortName: 'wpf-nt-customcontrol', label: 'WPF NT Custom Control', description: 'A lookless custom control (CustomControl1.cs) and its default style (Themes/CustomControl1.xaml, merge it into Themes/Generic.xaml).' },
    { shortName: 'wpf-nt-markupwindow', label: 'WPF NT Markup Window', description: 'A window written in fluent markup (System.Windows.Controls.Markup): layout, bindings and handlers in one C# expression, no XAML.' },
    { shortName: 'wpf-nt-page', label: 'WPF NT Page', description: 'A page (Page1.xaml, Page1.xaml.cs) for a Frame or NavigationWindow.' },
    { shortName: 'wpf-nt-pdfwindow', label: 'WPF NT PDF Viewer Window', description: 'A window with the WPF NT PDF viewer (view, annotate, fill and sign): adds the IceTeaGroup.WPF-NT.PdfViewer package.' },
    { shortName: 'wpf-nt-resourcedictionary', label: 'WPF NT Resource Dictionary', description: 'A resource dictionary (Dictionary1.xaml) for styles, brushes and templates.' },
    { shortName: 'wpf-nt-usercontrol', label: 'WPF NT User Control', description: 'A user control (UserControl1.xaml, UserControl1.xaml.cs) that opens in the WPF NT designer.' },
    { shortName: 'wpf-nt-window', label: 'WPF NT Window', description: 'A window (Window1.xaml, Window1.xaml.cs) that opens in the WPF NT designer.' },
  ] as readonly TemplateInfo[],
  /** The values of the app template option --ui, the first the default. */
  ui: [
    { value: 'designer', label: 'XAML: MainWindow.xaml with code-behind, edited in the WPF NT Designer' },
    { value: 'markup', label: 'Fluent markup: the window written in C#, no XAML' },
  ] as readonly { readonly value: string; readonly label: string }[],
  /** The platform heads the app template adds on request (each an on/off option). */
  platforms: [
    { value: 'android', label: 'Android' },
    { value: 'ios', label: 'iOS and iPadOS' },
    { value: 'browser', label: 'Browser (WebAssembly)' },
  ] as readonly { readonly value: string; readonly label: string }[],
};

/** The pack bundled in a folder (templates/ of the extension): its version and file, or undefined. */
export function bundledPack(folder: string, id: string = pack.id): { version: string; path: string } | undefined {
  let names: string[];
  try {
    names = readdirSync(folder);
  } catch {
    return undefined;
  }
  const prefix = `${id.toLowerCase()}.`;
  const found = names
    .filter(n => n.toLowerCase().startsWith(prefix) && n.toLowerCase().endsWith('.nupkg'))
    .map(n => ({ version: n.slice(prefix.length, -'.nupkg'.length), path: join(folder, n) }))
    .filter(p => /^\d/.test(p.version))
    .sort((a, b) => compareVersions(a.version, b.version));
  return found.at(-1);
}

/**
 * The version of a pack dotnet new has installed, from the output of `dotnet new uninstall` (no arguments), which lists
 * each installed package by its id with a Version line under it: the newest when it is listed more than once (installed
 * from nuget.org and from a file), undefined when it is not installed.
 */
export function installedVersion(output: string, id: string = pack.id): string | undefined {
  return installedVersions(output, id).sort(compareVersions).at(-1);
}

/** Every listed version of a pack (an entry without a Version line as an empty string). */
export function installedVersions(output: string, id: string = pack.id): string[] {
  const lines = output.split(/\r?\n/);
  const found: string[] = [];
  for (let i = 0; i < lines.length; i++) {
    if (lines[i].trim().toLowerCase() !== id.toLowerCase()) continue;
    let version = '';
    for (let j = i + 1; j < lines.length && j < i + 4; j++) {
      const match = /^\s*Version:\s*(\S+)/.exec(lines[j]);
      if (match) { version = match[1]; break; }
    }
    found.push(version);
  }
  return found;
}

/** Compares two NuGet versions (1.0.0-preview.8): negative when a is older, 0 when equal, positive when newer. */
export function compareVersions(a: string, b: string): number {
  const split = (v: string) => {
    const [release, ...pre] = v.split('+')[0].split('-');
    return { release: release.split('.').map(n => Number(n) || 0), pre: pre.join('-') };
  };
  const x = split(a);
  const y = split(b);
  for (let i = 0; i < Math.max(x.release.length, y.release.length, 3); i++) {
    const d = (x.release[i] ?? 0) - (y.release[i] ?? 0);
    if (d !== 0) return d;
  }
  if (x.pre === y.pre) return 0;
  if (x.pre === '') return 1;
  if (y.pre === '') return -1;
  const p = x.pre.split('.');
  const q = y.pre.split('.');
  for (let i = 0; i < Math.max(p.length, q.length); i++) {
    if (p[i] === undefined) return -1;
    if (q[i] === undefined) return 1;
    const numeric = /^\d+$/.test(p[i]) && /^\d+$/.test(q[i]);
    const d = numeric ? Number(p[i]) - Number(q[i]) : p[i].localeCompare(q[i]);
    if (d !== 0) return d;
  }
  return 0;
}

/** Whether the bundled pack is to be installed: none is installed, or an older one. */
export function needsInstall(installed: string | undefined, bundled: string): boolean {
  return installed === undefined || installed === '' || compareVersions(installed, bundled) < 0;
}

/** Why a project or item name is refused (dotnet new makes it a namespace or a class name), or undefined. */
export function nameProblem(name: string): string | undefined {
  if (name.trim() === '') return 'Enter a name.';
  if (!/^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$/.test(name)) {
    return 'Use letters, digits, underscores and dots, starting with a letter (it becomes a namespace or a class name).';
  }
  return undefined;
}

/** The dotnet new arguments of a project: the template, its name, its folder and, for the app, the chosen options. */
export function projectArguments(shortName: string, name: string, folder: string, options: { ui?: string; platforms?: readonly string[] } = {}): string[] {
  const args = ['new', shortName, '--name', name, '--output', folder];
  if (shortName === pack.app) {
    if (options.ui && options.ui !== pack.ui[0]?.value) args.push('--ui', options.ui);
    for (const platform of options.platforms ?? []) {
      if (pack.platforms.some(p => p.value === platform)) args.push(`--${platform}`);
    }
  }
  return args;
}

/** The dotnet new arguments of an item, created in a folder of a project (whose root namespace it takes). */
export function itemArguments(shortName: string, name: string, folder: string): string[] {
  return ['new', shortName, '--name', name, '--output', folder];
}
