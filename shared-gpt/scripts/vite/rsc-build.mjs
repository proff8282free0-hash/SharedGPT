import MagicString from "magic-string";
import { posix } from "node:path";

// @vitejs/plugin-rsc 0.5.41 omits maps for these two edits. Keep the upstream
// code, filter and environment, and verify our edit before attaching its map.
function supplyMap(plugin, key, edit) {
  const hook = plugin[key];
  const run = typeof hook === "function" ? hook : hook.handler;
  function handler(code, ...args) {
    const result = run.call(this, code, ...args);
    if (!result || result.map) return result;
    const output = typeof result === "string" ? { code: result } : result;
    if (!output.code || code === output.code) return result;
    const source = new MagicString(code);
    edit(source, output.code, args[0]);
    if (source.toString() !== output.code) throw new Error("Review RSC transform: " + plugin.name);
    return { ...output, map: source.generateMap({ hires: true }) };
  }
  plugin[key] = typeof hook === "function" ? handler : { ...hook, handler };
}

export function rscBuild() {
  return {
    name: "shared-gpt:rsc-build",
    apply: "build",
    enforce: "post",
    configResolved(config) {
      for (const plugin of config.plugins) {
        if (plugin.name === "rsc:inject-async-local-storage") {
          supplyMap(plugin, "transform", (s, out) => s.prepend(out.slice(0, -s.original.length)));
        } else if (plugin.name === "rsc:virtual:vite-rsc/assets-manifest") {
          supplyMap(plugin, "renderChunk", (s, _out, chunk) => {
            const path = posix.relative(posix.dirname(chunk.fileName), "__vite_rsc_assets_manifest.js");
            s.replaceAll("virtual:vite-rsc/assets-manifest", path.startsWith(".") ? path : "./" + path);
          });
        }
      }
    },
    outputOptions(options) {
      const groups = options.codeSplitting?.groups ?? [];
      groups.forEach((g, i) => {
        if (typeof g.name === "function") g.debugName ??= "vinext-group-" + i;
      });
    },
    transform(code, id) {
      const env = this.environment.name;
      const entry = env === "rsc" && id === "\0virtual:vinext-rsc-entry";
      const refs = env === "ssr" && id === "\0virtual:vite-rsc/client-references";
      if (!entry && !refs) return;

      // Vinext already imports these modules eagerly. Reuse their namespaces
      // while keeping the generated loaders asynchronous. Leave lazy pages alone.
      const bindings = new Map();
      const source = new MagicString(code);
      if (entry) {
        for (const [, name, path] of code.matchAll(/^import \* as (mod_\d+) from "([^"]+)";/gm)) {
          bindings.set(path, name);
        }
      }
      for (const match of code.matchAll(/\bimport\("([^"]+)"\)/g)) {
        const path = match[1];
        if (refs && /\/vinext\/dist\/shims\/(slot|default-global-error)\.js$/.test(path) && !bindings.has(path)) {
          const name = "__sharedStatic" + bindings.size;
          source.prepend("import * as " + name + " from " + JSON.stringify(path) + ";\n");
          bindings.set(path, name);
        }
        const name = bindings.get(path);
        if (name) source.overwrite(match.index, match.index + match[0].length, "Promise.resolve(" + name + ")");
      }
      if (source.hasChanged()) return { code: source.toString(), map: source.generateMap({ hires: true }) };
    },
  };
}
