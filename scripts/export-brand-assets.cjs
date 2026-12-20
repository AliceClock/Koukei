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

// The master renders light by default. Alternate ink values live on the same
// SVG elements so the two editions cannot drift in alignment or shape.
function theme(source, dark = false) {
  return source.replace(/(stop-color|fill|stroke)="(#[\dA-F]{6})" data-dark="(#[\dA-F]{6})"/gi,
    (_, attribute, day, night) => `${attribute}="${dark ? night : day}"`);
}

// SVG paint servers use document-wide IDs. Scope the definitions and all local
// references together, including when the same artwork appears in a lockup.
function scope(source, name) {
  return source.replaceAll('id="', `id="koukei-${name}-`).replaceAll('url(#', `url(#koukei-${name}-`);
}

const standard = master("Koukei-icon.svg");
const compact = master("Koukei-icon-small.svg");
const micro = master("Koukei-icon-micro.svg");
const lettering = master("Koukei-wordmark.svg");
const editions = [false, true].map(dark => {
  const name = dark ? "dark" : "light";
  const suffix = dark ? "-dark" : "";
  const icon = scope(theme(standard, dark), name);
  const small = scope(theme(compact, dark), name);
  const tiny = scope(theme(micro, dark), name);
  const wordmark = theme(lettering, dark);
  output.set(`Koukei-icon${suffix}.svg`, icon);
  output.set(`Koukei-icon-small${suffix}.svg`, small);
  output.set(`Koukei-icon-micro${suffix}.svg`, tiny);
  output.set(`Koukei-wordmark${suffix}.svg`, wordmark);
  return { name, icon, small, tiny, wordmark };
});
const { icon, small, tiny, wordmark } = editions[0];
const mono = wordmark.replace("#A5002F", "#101014");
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

function lockup({ icon, wordmark }, name) {
  return svg(logoWidth, logoHeight,
    place(scope(icon, name), 0, 0, iconSize.width, iconSize.height) + "\n  " +
    place(wordmark, iconSize.width + gap, (logoHeight - markHeight) / 2, logoWidth - iconSize.width - gap, markHeight));
}
const horizontal = lockup(editions[0], "repo");

function png(source, width) {
  return new Resvg(source, { fitTo: { mode: "width", value: width }, font: { loadSystemFonts: false } }).render().asPng();
}

function tile(width, height, fraction) {
  const w = width * fraction;
  const h = w * logoHeight / logoWidth;
  return png(svg(width, height, `<rect width="${width}" height="${height}" fill="#F2F2F4"/>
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
  const frame = png(size <= 20 ? tiny : size <= 32 ? small : icon, size);
  frames.set(size, frame);
  output.set(`Square44x44Logo.targetsize-${size}_altform-unplated.png`, frame);
}
output.set("Koukei.ico", windowsIcon(frames));
output.set("Koukei-wordmark-mono.svg", mono);
output.set("LockScreenLogo.scale-200.png", frames.get(48));
output.set("StoreLogo.png", png(icon, 50));
output.set("Square44x44Logo.scale-200.png", png(icon, 88));
output.set("Square150x150Logo.scale-200.png", png(icon, 300));
output.set("Wide310x150Logo.scale-200.png", tile(620, 300, 0.78));
output.set("SplashScreen.scale-200.png", tile(1240, 600, 0.55));
output.set("../../koukei_logo.svg", horizontal);

// Optional standalone vectors. Every composition gets a separate SVG namespace
// so it can share an inline document with either standalone colorway.
function vectorKit() {
  const kit = new Map();
  let preview = "";
  const markH = 192 * typeSize.height / typeSize.width;
  for (const edition of editions) {
    const { name, icon, small, tiny, wordmark } = edition;
    kit.set(`Koukei-icon-${name}.svg`, icon);
    kit.set(`Koukei-icon-small-${name}.svg`, small);
    kit.set(`Koukei-icon-micro-${name}.svg`, tiny);
    kit.set(`Koukei-wordmark-${name}.svg`, wordmark);
    kit.set(`Koukei-horizontal-${name}.svg`, lockup(edition, "horizontal"));
    kit.set(`Koukei-logo-${name}.svg`, svg(320, 404,
      place(scope(icon, "vertical"), 0, 0, 320, 320) + "\n  " + place(wordmark, 64, 346, 192, markH)));

    const dark = name === "dark";
    const x = dark ? 520 : 0;
    const label = dark ? "GRAPHITE" : "PORCELAIN";
    // Outline the caption with the bundled font so the preview also travels without fonts.
    const text = svg(1040, 530, `<text x="${x + 260}" y="505" text-anchor="middle" font-family="Inter" font-size="12" font-weight="600" fill="${dark ? "#BBBAC5" : "#545461"}">${label}</text>`);
    const caption = new Resvg(text, {
      font: { loadSystemFonts: false, fontFiles: [path.join(assets, "Fonts", "Inter-VF.ttf")] }
    }).toString().match(/<path\b[^>]*\/>/g);
    if (!caption) throw new Error(`Cannot outline ${label}`);
    preview += `<rect x="${x}" width="520" height="530" fill="${dark ? "#0C0C0F" : "#F2F2F4"}"/>
  ${place(scope(icon, "preview"), x + 100, 42, 320, 320)}
  ${place(wordmark, x + 164, 388, 192, markH)}
  <rect x="${x + 194}" y="478" width="132" height="1" fill="${dark ? "#37373C" : "#D8D8E0"}"/>
  ${caption.join("\n  ")}\n`;
  }
  kit.set("Koukei-preview.svg", svg(1040, 530, preview));
  return kit;
}

function exportFiles(folder, files) {
  const ids = new Set();
  if (!check) fs.mkdirSync(folder, { recursive: true });
  for (const [name, data] of files) {
    if (name.endsWith(".svg")) {
      const local = new Set();
      for (const [, id] of data.matchAll(/\bid="([^"]+)"/g)) {
        if (ids.has(id)) throw new Error(`Duplicate SVG id in ${name}: ${id}`);
        ids.add(id);
        local.add(id);
      }
      for (const [, id] of data.matchAll(/url\(#([^)]+)\)/g)) {
        if (!local.has(id)) throw new Error(`Unresolved SVG reference in ${name}: ${id}`);
      }
    }
    const file = path.resolve(folder, name);
    if (!check) fs.writeFileSync(file, data);
    else {
      const same = typeof data === "string"
        ? fs.readFileSync(file, "utf8").replaceAll("\r\n", "\n") === data
        : fs.readFileSync(file).equals(data);
      if (!same) throw new Error("Outdated brand asset: " + name);
    }
  }
  console.log(`${check ? "Verified" : "Exported"} ${files.size} files in ${path.relative(root, folder)}.`);
}

exportFiles(assets, output);
if (process.argv.includes("--svg")) exportFiles(path.join(root, "artifacts", "logo-refresh", "svg"), vectorKit());
