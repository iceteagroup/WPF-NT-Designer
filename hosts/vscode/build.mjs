// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Bundles the extension into dist/ and copies the shared web client (shared/web-client/dist, built first with
// `npm run build` in shared/) into media/client, which the webviews load; with --with-server also the server.
import { build } from 'esbuild';
import { cpSync, existsSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const client = join(here, '..', '..', 'shared', 'web-client', 'dist');
if (!existsSync(join(client, 'main.js'))) {
  console.error(`The web client is not built (${client}). Run "npm ci && npm run build" in shared/ first.`);
  process.exit(1);
}

rmSync(join(here, 'media', 'client'), { recursive: true, force: true });
cpSync(client, join(here, 'media', 'client'), { recursive: true });

// --with-server: bundle the published server (eng/publish-server.sh, folder in WPFNT_SERVER_PUBLISH) as server/,
// where the extension looks for it when no serverPath is configured.
rmSync(join(here, 'server'), { recursive: true, force: true });
if (process.argv.includes('--with-server')) {
  const published = process.env.WPFNT_SERVER_PUBLISH;
  if (!published || !existsSync(join(published, 'WpfNT.Designer.Server.dll'))) {
    console.error('Set WPFNT_SERVER_PUBLISH to the folder eng/publish-server.sh wrote.');
    process.exit(1);
  }
  cpSync(published, join(here, 'server'), { recursive: true });
}

await build({
  entryPoints: [join(here, 'src', 'extension.ts')],
  outfile: join(here, 'dist', 'extension.js'),
  bundle: true,
  platform: 'node',
  format: 'cjs',
  target: 'node20',
  sourcemap: 'linked',
  external: ['vscode', 'bufferutil', 'utf-8-validate'],
  logLevel: 'warning',
});

console.log('extension built in dist/, web client copied to media/client/');
