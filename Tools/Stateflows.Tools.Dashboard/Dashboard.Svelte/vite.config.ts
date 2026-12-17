import { fileURLToPath } from 'node:url';
import { defineConfig, searchForWorkspaceRoot } from 'vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';
import tailwindcss from '@tailwindcss/vite';

const mount = '/stateflows/inspection/';

export default defineConfig(({ command }) => ({
  base: command === 'serve' ? mount : './',
  server: {
    host: '127.0.0.1',
    port: 5190,
    strictPort: true,
    fs: {
      allow: [
        searchForWorkspaceRoot(fileURLToPath(new URL('.', import.meta.url))),
        fileURLToPath(new URL('../Dashboard/src/assets', import.meta.url))
      ]
    },
    proxy: Object.fromEntries([`${mount}api/`, '/stateflows-dashboard/'].map(path => [
      path, {
        target: process.env.STATEFLOWS_INSPECTION_BACKEND_URL ?? 'http://127.0.0.1:5189',
        changeOrigin: true
      }
    ]))
  },
  optimizeDeps: {
    entries: ['index.html', 'src/visualizer/layout.worker.ts']
  },
  plugins: [tailwindcss(), svelte()],
  resolve: { dedupe: ['svelte'] }
}));
