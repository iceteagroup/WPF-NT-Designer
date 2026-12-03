// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

// Builds the web client into web-client/dist (served by the designer server in standalone mode).
import { build } from 'esbuild';
import { copyFileSync, mkdirSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const dist = join(here, 'dist');
rmSync(dist, { recursive: true, force: true });
mkdirSync(dist, { recursive: true });

await build({
  entryPoints: [join(here, 'src', 'main.ts')],
  outfile: join(dist, 'main.js'),
  bundle: true,
  format: 'esm',
  target: 'es2022',
  sourcemap: 'linked',
  legalComments: 'none',
  logLevel: 'warning',
});

// The frame decoding worker (Phase 16i): a self-contained classic script next to main.js, so it also starts from a
// blob: URL (VS Code's webview) where it may not be loaded from its own URL.
await build({
  entryPoints: [join(here, 'src', 'framedecoder.worker.ts')],
  outfile: join(dist, 'framedecoder.worker.js'),
  bundle: true,
  format: 'iife',
  target: 'es2022',
  sourcemap: 'linked',
  legalComments: 'none',
  logLevel: 'warning',
});

for (const file of ['index.html', 'styles.css']) {
  copyFileSync(join(here, file), join(dist, file));
}

console.log(`web client built in ${dist}`);
