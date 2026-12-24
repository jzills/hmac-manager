import path from "path";
import { defineConfig } from "vite";
import dts from "vite-plugin-dts";

export default defineConfig({
    plugins: [
        dts({
            // Each format writes the extension into its relative imports. Without one they do not
            // resolve under `nodenext`, and every type behind them silently becomes `any`. A
            // CommonJS consumer needs declarations of its own, or its types are read as ESM.
            outDirs: [
                { dir: "dist", moduleFormat: "esm" },
                { dir: "dist/cjs", moduleFormat: "cjs" }
            ]
        }),
    ],
    build: {
        lib: {
            entry: path.resolve(__dirname, "src/index.ts"),
            name: "HmacManager",
            fileName: "index", 
        },
        rollupOptions: {
            output: [{
                entryFileNames: "index.js",
                format: "esm", 
            },
            {
                entryFileNames: "index.cjs",  
                format: "cjs",
            }],
            external: ["tslib", "node_modules"], 
            treeshake: false
        },
        target: "esnext"
    }
});