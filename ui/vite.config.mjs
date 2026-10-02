import { defineConfig } from "vite";
import { readFileSync } from "node:fs";
import { Agent } from "node:https";

export default defineConfig({
  root: "dist",
  server: {
    host: "127.0.0.1",
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": {
        target: "https://127.0.0.1:5443",
        changeOrigin: true,
        secure: true,
        agent: new Agent({
          ca: readFileSync(new URL("../.local/labmonitor/server.crt", import.meta.url)),
        }),
      },
    },
  },
});
