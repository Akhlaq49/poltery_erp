import { fileURLToPath, URL } from "node:url";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

const api = {
  "/api": "http://localhost:5180",
  "/health": "http://localhost:5180"
};

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) }
  },
  build: { chunkSizeWarningLimit: 4000 },
  server: { port: 5173, proxy: api },
  preview: { port: 4173, proxy: api }
});
