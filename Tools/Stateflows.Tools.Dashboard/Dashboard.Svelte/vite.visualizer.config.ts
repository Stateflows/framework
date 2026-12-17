import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';

export default defineConfig({
  root: fileURLToPath(new URL('./visualizer-lab', import.meta.url)),
  plugins: [svelte({ configFile: fileURLToPath(new URL('./svelte.config.js', import.meta.url)) })],
  server: {
    host: '127.0.0.1',
    fs: { allow: [fileURLToPath(new URL('.', import.meta.url))] },
    proxy: { '/api': 'http://127.0.0.1:5167' }
  },
  optimizeDeps: { entries: ['index.html', '../src/visualizer/layout.worker.ts'] },
  build: {
    outDir: '../../../Stateflows.Tools.Visualizer.DevHost/wwwroot',
    emptyOutDir: true
  }
});
