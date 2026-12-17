import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: { include: ['visualizer-lab/development/**/*.test.ts', 'src/**/*.test.ts'], maxWorkers: 1 }
});
