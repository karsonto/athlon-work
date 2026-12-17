import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";
import path from "node:path";
import { fileURLToPath } from "node:url";

const rootDir = path.dirname(fileURLToPath(import.meta.url));
const outDir = path.resolve(rootDir, "../../src/Athlon.Agent.App/Assets/Chat");

export default defineConfig({
  base: "./",
  // Desktop shell uses hand-written CSS (styles/chat.css + feature splits), not Tailwind utilities.
  plugins: [react()],
  // Copied into Assets/Chat on build (vendor highlight CSS, app icon). outDir is emptied first.
  publicDir: path.resolve(rootDir, "static-assets"),
  resolve: {
    alias: {
      "@athlon/shared": path.resolve(rootDir, "../shared"),
      react: path.resolve(rootDir, "node_modules/react"),
      "react-dom": path.resolve(rootDir, "node_modules/react-dom"),
    },
    dedupe: ["react", "react-dom"],
  },
  build: {
    outDir,
    emptyOutDir: true,
    cssCodeSplit: false,
    sourcemap: false,
    rollupOptions: {
      input: path.resolve(rootDir, "src/main.tsx"),
      output: {
        format: "es",
        entryFileNames: "chat-app.js",
        chunkFileNames: "chat-app-[name].js",
        assetFileNames: (assetInfo) => {
          if (assetInfo.name && assetInfo.name.endsWith(".css")) {
            return "chat-app.css";
          }
          return "chat-app-[name][extname]";
        },
        inlineDynamicImports: true,
      },
    },
  },
  test: {
    environment: "jsdom",
    globals: true,
    setupFiles: ["./src/test/setup.ts"],
  },
});
