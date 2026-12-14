import { defineConfig } from 'vite';
import wasm from 'vite-plugin-wasm';

// The library's build (Iyu.VaultAI.csproj) runs this and embeds what it writes. The output is not committed: it goes under the
// project's `obj` folder, which is not a source folder.
//
// `base: './'` keeps every address relative. The host chooses where the viewer is mounted (VaultAI:BasePath), so the server writes a
// <base> element into the page and the files are found wherever that is. The diagram renderer is a WebAssembly module, which the
// plugin lets the bundler import; it is loaded only when a report has a diagram.
export default defineConfig({
  base: './',
  plugins: [wasm()],
  build: { outDir: '../obj/vaultai-web', emptyOutDir: true, target: 'es2022' },
});
