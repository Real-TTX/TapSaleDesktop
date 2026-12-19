// Renders every picture file of TapSale Desktop from the icon system (Matthix.Apps, entry "TapSale") – see branding/README.md.
//
//   node tools/icons/render.mjs        (Matthix.Apps is the sibling folder – or MATTHIX_APPS=<folder> –, npm install done in its tools/icon-system)
//
// The tile comes from Matthix.Apps tools/icon-system/render.mjs; drawn here are only logo-full (icon + word mark), the template image of the macOS
// menu bar (branding/logo-tray.svg) and the Windows tray icon. resvg renders: no browser is started.
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const matthixApps = process.env.MATTHIX_APPS || path.resolve(root, '..', 'Matthix.Apps');
const renderer = path.join(matthixApps, 'tools', 'icon-system', 'render.mjs');
const { Resvg } = createRequire(path.join(matthixApps, 'tools', 'icon-system', 'package.json'))('@resvg/resvg-js');
const at = (...p) => path.join(root, ...p);
const accent = '#167D6D';
const render = (...args) => execFileSync(process.execPath, [renderer, 'TapSale', ...args.map(String)], { stdio: 'ignore' });

fs.mkdirSync(at('branding', 'png'), { recursive: true });
fs.mkdirSync(at('src', 'TapSale', 'Assets'), { recursive: true });

render('--svg', 'tile', at('branding', 'icon.svg'));
render('--svg', 'bleed', at('branding', 'icon-bleed.svg'));
for (const size of [16, 20, 24, 32, 40, 48, 64, 128, 256, 512, 1024]) render('--png', 'tile', size, at('branding', 'png', `tapsale-${size}.png`));
for (const size of [16, 32, 64, 128, 256, 512, 1024]) render('--png', 'tile', size, at('branding', 'png', `tapsale-mac-${size}.png`), '--mac');
for (const size of [180, 192, 512]) render('--png', 'bleed', size, at('branding', 'png', `tapsale-cloud-${size}.png`), '--rgb');
render('--ico', '16,20,24,32,40,48,64,256', at('src', 'TapSale', 'Assets', 'tapsale.ico'));
render('--ico', '16,20,24,32,40,48', at('src', 'TapSale', 'Assets', 'tray-windows.ico'));
render('--png', 'tile', 256, at('src', 'TapSale', 'Assets', 'logo-256.png'));
render('--png', 'tile', 64, at('src', 'TapSale', 'Assets', 'logo-64.png'));

// the full logo: the tile 200 px high, the word mark in one word ("Tap" ink, "Sale" accent)
const tile = fs.readFileSync(at('branding', 'icon.svg'), 'utf8');
const inner = tile.replace(/^[\s\S]*?<svg[^>]*>\s*<!--[\s\S]*?-->\s*/, '').replace(/<\/svg>\s*$/, '').trimEnd();
const full = `<svg xmlns="http://www.w3.org/2000/svg" width="640" height="200" viewBox="0 0 640 200">
  <!-- TapSale full logo: the app icon of the icon system (Matthix.Apps tools/icon-system, TapSale) + word mark ("Tap" ink, "Sale" accent ${accent}). -->
  <g transform="scale(0.78125)">
  ${inner.split('\n').map(line => line.trim()).join('\n  ')}
  </g>
  <text x="228" y="134" font-family="'SF Pro Display', 'Segoe UI Variable Display', 'Segoe UI', Inter, 'Helvetica Neue', Arial, sans-serif" font-size="104" font-weight="650" letter-spacing="-2">
    <tspan fill="#111827">Tap</tspan><tspan fill="${accent}">Sale</tspan>
  </text>
</svg>
`;
fs.writeFileSync(at('branding', 'logo-full.svg'), full);
const forPng = full.replace(/font-family="[^"]*"/, `font-family="'Segoe UI', 'Helvetica Neue', Arial, sans-serif"`).replace('font-weight="650"', 'font-weight="700"');
fs.writeFileSync(at('branding', 'png', 'tapsale-full.png'), new Resvg(forPng, { font: { loadSystemFonts: true } }).render().asPng());

// the menu bar of macOS: black and transparent, 22 pt = 44 px
const tray = new Resvg(fs.readFileSync(at('branding', 'logo-tray.svg'), 'utf8'), { fitTo: { mode: 'width', value: 44 }, background: 'rgba(0,0,0,0)' }).render().asPng();
fs.writeFileSync(at('branding', 'png', 'tapsale-tray-44.png'), tray);
fs.writeFileSync(at('src', 'TapSale', 'Assets', 'tray-macos.png'), tray);
console.log(`icons of TapSale -> ${root}`);
