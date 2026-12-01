import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";
if (process.versions.node !== "24.22.3") throw Error("wrong Node");
for (const file of process.argv.slice(2)) {
 if (file === "compiler.ts") throw Error("TS.NET extension fixture is not a Node oracle input");
 const src = readFileSync(new URL(file, import.meta.url), "utf8").replaceAll(":any", "").replace("export function", "function");
 const rows = runInNewContext(src + "\ncases()", { getJson: JSON.parse });
 for (const [key, value] of Object.entries(rows)) {
  if (typeof value !== "boolean") throw Error(key);
  process.stdout.write(file + "\t" + key + "\t" + String(value) + "\n");
 }
}
