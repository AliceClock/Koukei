// Run npm ci --prefix scripts --ignore-scripts once. Normal WinUI builds consume the checked-in exports.
const fs = require("node:fs");
const path = require("node:path");
const { Resvg } = require("@resvg/resvg-js");

const root = path.resolve(__dirname, "..");
const assets = path.join(root, "Koukei.UI", "Assets");
const check = process.argv.includes("--check");
const output = new Map();

function master(name) {
  return fs.readFileSync(path.join(root, "design", name), "utf8").replaceAll("\r\n", "\n");
}

const icon = master("Koukei-icon.svg");
const small = master("Koukei-icon-small.svg");
const wordmark = master("Koukei-wordmark.svg");
const dark = wordmark.replace("#2B2420", "#F6F1EA").replace("#AE5364", "#F6B7AB");
const mono = wordmark.replace("#AE5364", "#2B2420");
const sizeOf = svg => new Resvg(svg, { font: { loadSystemFonts: false } });
const iconSize = sizeOf(icon);
const typeSize = sizeOf(wordmark);
const gap = iconSize.width * 0.15;
const markHeight = iconSize.height * 0.64;
const logoWidth = iconSize.width + gap + typeSize.width * markHeight / typeSize.height;
const logoHeight = iconSize.height;

function svg(width, height, body) {
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}" viewBox="0 0 ${width} ${height}">
  <title>Koukei · 光景</title>
  ${body}
</svg>\n`;
}

// Keep each master's viewBox intact. Scale both dimensions together without cropping.
function place(source, x, y, width, height) {
  return source.trim().replace(/<svg\b[^>]*>/, tag => tag
    .replace(/ width="[^"]+" height="[^"]+"/, "")
    .replace("<svg ", `<svg x="${x}" y="${y}" width="${width}" height="${height}" `));
}

const horizontal = svg(logoWidth, logoHeight,
  place(icon, 0, 0, iconSize.width, iconSize.height) + "\n  " +
  place(wordmark, iconSize.width + gap, (logoHeight - markHeight) / 2, logoWidth - iconSize.width - gap, markHeight));

function png(source, width) {
  return new Resvg(source, { fitTo: { mode: "width", value: width }, font: { loadSystemFonts: false } }).render().asPng();
}

function tile(width, height, fraction) {
  const w = width * fraction;
  const h = w * logoHeight / logoWidth;
  return png(svg(width, height, `<rect width="${width}" height="${height}" fill="#F8F5EF"/>
  ${place(horizontal, (width - w) / 2, (height - h) / 2, w, h)}`), width);
}

// ICO directory followed by one PNG frame per size. A zero dimension denotes 256 px.
function windowsIcon(frames) {
  const header = Buffer.alloc(6 + frames.size * 16);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(frames.size, 4);
  let offset = header.length;
  let entry = 6;
  for (const [size, data] of frames) {
    header[entry] = header[entry + 1] = size === 256 ? 0 : size;
    header.writeUInt16LE(1, entry + 4);
    header.writeUInt16LE(32, entry + 6);
    header.writeUInt32LE(data.length, entry + 8);
    header.writeUInt32LE(offset, entry + 12);
    offset += data.length;
    entry += 16;
  }
  return Buffer.concat([header, ...frames.values()]);
}

const frames = new Map();
for (const size of [16, 20, 24, 32, 48, 64, 128, 256]) {
  const frame = png(size <= 32 ? small : icon, size);
  frames.set(size, frame);
  output.set(`Square44x44Logo.targetsize-${size}_altform-unplated.png`, frame);
}
output.set("Koukei.ico", windowsIcon(frames));
output.set("Koukei-icon.svg", icon);
output.set("Koukei-icon-small.svg", small);
output.set("Koukei-wordmark.svg", wordmark);
output.set("Koukei-wordmark-dark.svg", dark);
output.set("Koukei-wordmark-mono.svg", mono);
output.set("LockScreenLogo.scale-200.png", frames.get(48));
output.set("StoreLogo.png", png(icon, 50));
output.set("Square44x44Logo.scale-200.png", png(icon, 88));
output.set("Square150x150Logo.scale-200.png", png(icon, 300));
output.set("Wide310x150Logo.scale-200.png", tile(620, 300, 0.78));
output.set("SplashScreen.scale-200.png", tile(1240, 600, 0.55));
output.set("../../koukei_logo.svg", horizontal);

for (const [name, data] of output) {
  const file = path.resolve(assets, name);
  if (!check) fs.writeFileSync(file, data);
  else {
    const same = typeof data === "string"
      ? fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n") === data
      : fs.readFileSync(file).equals(data);
    if (!same) throw new Error("Outdated brand asset: " + name);
  }
}
console.log(`${check ? "Verified" : "Exported"} ${output.size} Koukei assets.`);
