// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { join } from 'node:path';
import Mocha from 'mocha';

export function run(): Promise<void> {
  const mocha = new Mocha({ ui: 'bdd', timeout: 60_000, color: true });
  mocha.addFile(join(__dirname, 'decorations.test.js'));
  mocha.addFile(join(__dirname, 'snapping.test.js'));
  mocha.addFile(join(__dirname, 'templatepack.test.js'));
  mocha.addFile(join(__dirname, 'debugtargets.test.js'));
  mocha.addFile(join(__dirname, 'project.test.js'));
  mocha.addFile(join(__dirname, 'designer.test.js'));
  return new Promise((resolve, reject) => {
    mocha.run(failures => (failures > 0 ? reject(new Error(`${failures} test(s) failed.`)) : resolve()));
  });
}
