// Copies Next.js static export (`web/out/`) into `../src/TimeNotch.Server/wwwroot/`
import fs from "node:fs";
import path from "node:path";

const outDir = path.resolve(process.cwd(), "out");
const targetDir = path.resolve(process.cwd(), "..", "src", "TimeNotch.Server", "wwwroot");

if (!fs.existsSync(outDir)) {
  console.error("Static export directory `out/` does not exist.");
  process.exit(1);
}

fs.rmSync(targetDir, { recursive: true, force: true });
fs.cpSync(outDir, targetDir, { recursive: true });
console.log(`Synced static export -> ${targetDir}`);
