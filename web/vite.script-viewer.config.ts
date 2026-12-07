import { defineConfig } from "vite";
import { viteSingleFile } from "vite-plugin-singlefile";

export default defineConfig({
    plugins: [viteSingleFile()],
    base: "./",
    build: {
        outDir: "dist",
        emptyOutDir: false,
        assetsInlineLimit: 100000000,
        cssCodeSplit: false,
        reportCompressedSize: false,
        rollupOptions: {
            input: "script-viewer.html",
        },
    },
});
