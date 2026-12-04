// Pixel-diffs orig-*.png vs next-*.png in a folder; writes diff-*.png.
import fs from "fs"; import path from "path"; import { PNG } from "pngjs"; import pixelmatch from "pixelmatch";
const dir = process.argv[2];
for (const f of fs.readdirSync(dir).filter(f => f.startsWith("orig-"))) {
  const n = path.join(dir, f.replace(/^orig-/, "next-"));
  if (!fs.existsSync(n)) continue;
  const a = PNG.sync.read(fs.readFileSync(path.join(dir, f))), b = PNG.sync.read(fs.readFileSync(n));
  if (a.width !== b.width || a.height !== b.height) { console.log(f, "size differs", a.width, a.height, b.width, b.height); continue; }
  const d = new PNG({ width: a.width, height: a.height });
  const px = pixelmatch(a.data, b.data, d.data, a.width, a.height, { threshold: 0.1 });
  fs.writeFileSync(path.join(dir, f.replace(/^orig-/, "diff-")), PNG.sync.write(d));
  console.log(f.padEnd(40), (px / (a.width * a.height) * 100).toFixed(2) + "%");
}
