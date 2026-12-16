/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';

// `npm run dev` proxies API calls to a locally running server (dotnet run, http://localhost:5180).
export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    // Dialog scroll locking without runtime <style> injection, which the server's CSP blocks.
    alias: { 'react-style-singleton': decodeURIComponent(new URL('./src/lib/cspStyleSingleton.ts', import.meta.url).pathname) },
  },
  build: {
    // The ASP.NET host serves this directory in production.
    outDir: '../server/src/LabMonitor.Server/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 800,
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5180',
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    css: false,
    restoreMocks: true,
  },
});
