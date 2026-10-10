/** Export package artwork from the supplied icon and horizontal logo SVGs. */

const fs = require("fs");
const path = require("path");

const sharpModule = process.env.KOUKEI_SHARP_MODULE || "sharp";
const sharp = require(sharpModule);

const root = path.resolve(__dirname, "..");
const sourcePath = path.join(root, "koukei_logo.svg");
const iconSourcePath = path.join(root, "design", "Koukei-icon.svg");
const designDirectory = path.join(root, "design");
const assetsDirectory = path.join(root, "Koukei.UI", "Assets");
const transparent = { r: 0, g: 0, b: 0, alpha: 0 };

async function render(svg, width, height) {
  return sharp(Buffer.from(svg))
    .resize({ width, height, fit: "contain", background: transparent })
    .png({ compressionLevel: 9, adaptiveFiltering: true })
    .toBuffer();
}

async function centeredLogo(svg, width, height, logoWidth) {
  const logo = await render(svg, logoWidth, Math.round(logoWidth * 341 / 1075));
  const metadata = await sharp(logo).metadata();
  return sharp({ create: { width, height, channels: 4, background: transparent } })
    .composite([{ input: logo, left: Math.round((width - metadata.width) / 2), top: Math.round((height - metadata.height) / 2) }])
    .png({ compressionLevel: 9, adaptiveFiltering: true })
    .toBuffer();
}

async function write(name, buffer, directory = assetsDirectory) {
  await fs.promises.mkdir(directory, { recursive: true });
  await fs.promises.writeFile(path.join(directory, name), buffer);
}

async function main() {
  // Keep the supplied viewBoxes, xlink references, gradients and safe margins.
  // Contain adds transparent padding without stretching the layered cards.
  const iconSvg = await fs.promises.readFile(iconSourcePath, "utf8");
  const wordmarkSvg = await fs.promises.readFile(sourcePath, "utf8");

  // Direct2D (SvgImageSource) does not implement SVG blur filters.
  const nativeIconSvg = iconSvg
    .replace(/<filter\b[\s\S]*?<\/filter>/g, "")
    .replace(/\sfilter="[^"]*"/g, "");
  await write("Koukei-icon.svg", nativeIconSvg);
  const wordmark = wordmarkSvg.match(/<g id="wordmark"[\s\S]*?<\/g>/)[0];
  const gradients = [...wordmarkSvg.matchAll(/<linearGradient id="(?:word-color|dot-color)"[\s\S]*?<\/linearGradient>/g)]
    .map(match => match[0]).join("\n");
  const titleSvg = `<svg xmlns="http://www.w3.org/2000/svg" width="634.5" height="152.8" viewBox="509.5 534.2 634.5 152.8"><defs>${gradients}</defs>${wordmark}</svg>`;
  await write("Koukei-wordmark.svg", titleSvg);
  // Match KoukeiTextPrimaryBrush in the dark theme; preserve the colored i dot.
  await write("Koukei-wordmark-dark.svg", titleSvg.replace('fill="url(#word-color)"', 'fill="#FFFFFF"'));

  await write("koukei-app-icon-master.png", await render(iconSvg, 1024, 1024), designDirectory);
  await write("koukei-logo-master.png", await render(wordmarkSvg, 1075, 341), designDirectory);

  const squareExports = new Map([
    ["Square44x44Logo.targetsize-24_altform-unplated.png", 24],
    ["LockScreenLogo.scale-200.png", 48],
    ["StoreLogo.png", 50],
    ["Square44x44Logo.scale-200.png", 88],
    ["Square150x150Logo.scale-200.png", 300],
  ]);
  for (const [name, size] of squareExports) {
    await write(name, await render(iconSvg, size, size));
  }

  await write("Wide310x150Logo.scale-200.png", await centeredLogo(wordmarkSvg, 620, 300, 560));
  await write("SplashScreen.scale-200.png", await centeredLogo(wordmarkSvg, 1240, 600, 920));
}

main().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
