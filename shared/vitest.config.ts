// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    include: ['protocol-ts/test/**/*.test.ts', 'web-client/test/**/*.test.ts'],
  },
});
