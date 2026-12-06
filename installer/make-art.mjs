// Renders every Sunrise brand bitmap from one vector scene (the launcher's sunrise, see Views/SunriseArt.cs):
//   ../Sunrise/Assets/icon.ico      app + installer icon, every size Windows asks for, each drawn from vectors
//   ../Sunrise/Assets/logo-512.png  for the README and the web
//   art/side-welcome-*.bmp          installer welcome page: the sun rising between the mountains
//   art/side-finish-*.bmp           installer finish page: the sun fully up
//   art/side-bye-*.bmp              uninstaller: the same valley at dusk
//   art/header-*.bmp                top right of the inner pages: WatuLab Digital
// NSIS stretches bitmaps with nearest-neighbour scaling, which looks pixelated on scaled displays, so every
// bitmap is rendered at each common Windows scale and sunrise.nsi loads the one matching the real control size.
//
//   npm install && npm run art          (add --preview to also write PNG previews to art/preview)
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { Resvg } from '@resvg/resvg-js'

const here = path.dirname(fileURLToPath(import.meta.url))
const artDir = path.join(here, 'art')
const assets = path.join(here, '..', 'Sunrise', 'Assets')
const watulab = `data:image/png;base64,${fs.readFileSync(path.join(here, 'watulab.png')).toString('base64')}`
const font = `font-family="Segoe UI"`

// Display scales: 100, 125, 150, 175, 200, 250 %. Keep in sync with sunrise.nsi.
const SCALES = [1, 1.25, 1.5, 1.75, 2, 2.5]

// ---- The scene: 1600 x 420, identical to the launcher ---------------------------------------------------
// Path data is copied from Views/SunriseArt.cs; change both together.
const SUN_X = 980
const FAR = 'M0,292 C160,250 260,236 380,256 C480,272 560,214 680,210 C800,206 860,262 980,262 C1100,262 1180,212 1300,214 C1420,216 1500,254 1600,246 L1600,420 L0,420 Z'
const MID = 'M0,330 C120,300 220,284 340,300 C460,316 540,270 660,272 C800,274 880,318 1010,314 C1140,310 1220,276 1350,282 C1460,288 1540,308 1600,304 L1600,420 L0,420 Z'
const NEAR = 'M0,366 C160,342 300,334 440,350 C580,366 700,338 840,340 C980,342 1080,364 1220,358 C1360,352 1480,340 1600,348 L1600,420 L0,420 Z'

const SKIES = {
  dawn: [['0', '#141B33'], ['0.45', '#3A3160'], ['0.72', '#C0606A'], ['0.9', '#F59A63']],
  day: [['0', '#25336A'], ['0.4', '#5B4E8E'], ['0.68', '#E07C6C'], ['0.9', '#FFB877']],
  dusk: [['0', '#0A0F22'], ['0.45', '#251E47'], ['0.74', '#713A5E'], ['0.92', '#A9594F']]
}

const stops = (list) => list.map(([o, c]) => `<stop offset="${o}" stop-color="${c}"/>`).join('')
const vertical = (id, a, b) =>
  `<linearGradient id="${id}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${a}"/><stop offset="1" stop-color="${b}"/></linearGradient>`

/** The scene's defs + shapes in its own 1600x420 coordinates. `p` keeps ids unique when nested. */
function scene({ p = 's', sky = 'dawn', sunY = 300, glow = 1, mid = true, shade = 0, skyTop = -600 }) {
  return `
  <defs>
    <linearGradient id="${p}sky" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="0" y2="420">${stops(SKIES[sky])}</linearGradient>
    <radialGradient id="${p}glow"><stop offset="0" stop-color="#FFD59A" stop-opacity="${0.4 * glow}"/><stop offset="0.45" stop-color="#FFB070" stop-opacity="${0.13 * glow}"/><stop offset="1" stop-color="#FF9060" stop-opacity="0"/></radialGradient>
    <radialGradient id="${p}sun"><stop offset="0" stop-color="#FFF6DC"/><stop offset="0.6" stop-color="#FFD88A"/><stop offset="1" stop-color="#FFB45A"/></radialGradient>
    ${vertical(p + 'far', '#4E8C7C', '#3A7063')}
    ${vertical(p + 'mid', '#259C6B', '#18684A')}
    ${vertical(p + 'near', '#146246', '#0E4130')}
  </defs>
  <rect x="-2000" y="${skyTop}" width="5600" height="${-skyTop}" fill="${SKIES[sky][0][1]}"/>
  <rect x="-2000" y="0" width="5600" height="420" fill="url(#${p}sky)"/>
  ${glow ? `<circle cx="${SUN_X}" cy="${sunY}" r="320" fill="url(#${p}glow)"/>` : ''}
  <circle cx="${SUN_X}" cy="${sunY}" r="75" fill="url(#${p}sun)"/>
  <path d="${FAR}" fill="url(#${p}far)"/>
  ${mid ? `<path d="${MID}" fill="url(#${p}mid)"/>` : ''}
  <path d="${NEAR}" fill="url(#${p}near)"/>
  <rect x="-2000" y="419" width="5600" height="2000" fill="#0E4130"/>
  ${shade ? `<rect x="-2000" y="-2000" width="5600" height="5000" fill="#070A18" fill-opacity="${shade}"/>` : ''}`
}

// ---- Logo / app icon: the launcher scene, zoomed in on the sun in its valley and cropped square --------------
// A square crop around the sun, wide enough that the valley's curves still read as mountains. The sun sits a
// little higher than in the launcher so more of the disc shows at 16 px. Corners are only slightly rounded,
// like the app's buttons. Sizes up to 32 px drop the middle range and most of the glow so they stay crisp.
function logo({ size = 256, small = false } = {}) {
  const crop = small ? 260 : 300
  const x0 = SUN_X - crop / 2
  const y0 = 420 - crop
  const k = 256 / crop
  const r = 40
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256" width="${size}" height="${size}">
  <defs><clipPath id="tile"><rect width="256" height="256" rx="${r}"/></clipPath></defs>
  <g clip-path="url(#tile)">
    <g transform="scale(${k}) translate(${-x0} ${-y0})">${scene({ p: 'l', sunY: 282, mid: !small, glow: small ? 0.6 : 1 })}</g>
    <rect x="1" y="1" width="254" height="254" rx="${r - 1}" fill="none" stroke="#fff" stroke-opacity="0.14" stroke-width="2"/>
  </g>
</svg>`
}

// ---- Installer sidebar (164 x 314) ------------------------------------------------------------------------------
function sidebar(opts) {
  const s = 0.62
  const tx = 82 - SUN_X * s
  const ty = 172 - 300 * s
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 164 314">
  <defs><clipPath id="c"><rect width="164" height="314"/></clipPath>
  <linearGradient id="foot" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#0E4130" stop-opacity="0"/><stop offset="1" stop-color="#08261C"/></linearGradient></defs>
  <g clip-path="url(#c)">
    <g transform="translate(${tx} ${ty}) scale(${s})">${scene({ p: 'b', ...opts })}</g>
    ${opts.stars ?? ''}
    <rect y="230" width="164" height="84" fill="url(#foot)"/>
    <path d="M18 262 H146" stroke="#fff" stroke-opacity="0.2" stroke-width="0.8"/>
  </g>
  <clipPath id="tile"><rect x="18" y="274" width="24" height="24" rx="4"/></clipPath>
  <g clip-path="url(#tile)"><image href="${watulab}" x="18" y="274" width="24" height="24"/></g>
  <g>
    <text x="49" y="284.5" ${font} font-size="6.4" letter-spacing="0.6" fill="#fff" fill-opacity="0.72">A PRODUCT OF</text>
    <text x="49" y="295" ${font} font-size="9.6" font-weight="700" fill="#fff">WatuLab Digital</text>
  </g>
</svg>`
}

const star = (x, y, r, o) => `<circle cx="${x}" cy="${y}" r="${r}" fill="#fff" fill-opacity="${o}"/>`
const sides = {
  welcome: sidebar({ sky: 'dawn', sunY: 300 }),
  finish: sidebar({ sky: 'day', sunY: 232, glow: 1.25 }),
  bye: sidebar({
    sky: 'dusk', sunY: 318, glow: 0.55, shade: 0.12,
    stars: star(30, 34, 0.9, 0.7) + star(124, 22, 0.7, 0.55) + star(146, 64, 0.8, 0.6) + star(58, 74, 0.6, 0.45) + star(98, 48, 0.5, 0.4)
  })
}

// ---- Header (150 x 57, on the white page header) ---------------------------------------------------------------
const header = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 150 57">
  <rect width="150" height="57" fill="#fff"/>
  <clipPath id="tile"><rect x="104" y="12.5" width="32" height="32" rx="5"/></clipPath>
  <image href="${watulab}" x="104" y="12.5" width="32" height="32" clip-path="url(#tile)"/>
  <text x="96" y="27" text-anchor="end" ${font} font-size="11" font-weight="700" fill="#16131f">WatuLab</text>
  <text x="96" y="38.5" text-anchor="end" ${font} font-size="6.6" letter-spacing="1.4" fill="#6b6680">DIGITAL</text>
</svg>`

// ---- Output helpers ---------------------------------------------------------------------------------------------
const renderPng = (svg, width) =>
  new Resvg(svg, { fitTo: { mode: 'width', value: width }, font: { loadSystemFonts: true, defaultFontFamily: 'Segoe UI' } }).render()

// 24-bit bottom-up BMP (the only format NSIS loads), flattened onto white.
function bmp(img) {
  const { width: w, height: h, pixels } = img
  const row = Math.ceil((w * 3) / 4) * 4
  const buf = Buffer.alloc(54 + row * h)
  buf.write('BM', 0)
  buf.writeUInt32LE(buf.length, 2)
  buf.writeUInt32LE(54, 10)
  buf.writeUInt32LE(40, 14)
  buf.writeInt32LE(w, 18)
  buf.writeInt32LE(h, 22)
  buf.writeUInt16LE(1, 26)
  buf.writeUInt16LE(24, 28)
  buf.writeUInt32LE(row * h, 34)
  buf.writeInt32LE(3780, 38)
  buf.writeInt32LE(3780, 42)
  for (let y = 0; y < h; y++) {
    const o = 54 + (h - 1 - y) * row
    for (let x = 0; x < w; x++) {
      const i = (y * w + x) * 4
      const a = pixels[i + 3] / 255
      const blend = (c) => Math.round(c * a + 255 * (1 - a))
      buf[o + x * 3] = blend(pixels[i + 2])
      buf[o + x * 3 + 1] = blend(pixels[i + 1])
      buf[o + x * 3 + 2] = blend(pixels[i])
    }
  }
  return buf
}

// ICO with PNG entries (Vista+). Small sizes use the simplified logo so they stay readable.
function ico(sizes) {
  const pngs = sizes.map((s) => renderPng(logo({ small: s <= 32 }), s).asPng())
  const head = Buffer.alloc(6 + 16 * sizes.length)
  head.writeUInt16LE(1, 2)
  head.writeUInt16LE(sizes.length, 4)
  let offset = head.length
  sizes.forEach((s, i) => {
    const e = 6 + 16 * i
    head[e] = s >= 256 ? 0 : s
    head[e + 1] = s >= 256 ? 0 : s
    head.writeUInt16LE(1, e + 4)
    head.writeUInt16LE(32, e + 6)
    head.writeUInt32LE(pngs[i].length, e + 8)
    head.writeUInt32LE(offset, e + 12)
    offset += pngs[i].length
  })
  return Buffer.concat([head, ...pngs])
}

fs.rmSync(artDir, { recursive: true, force: true })
fs.mkdirSync(artDir, { recursive: true })
fs.mkdirSync(assets, { recursive: true })

fs.writeFileSync(path.join(assets, 'icon.ico'), ico([16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256]))
fs.writeFileSync(path.join(assets, 'logo-512.png'), renderPng(logo(), 512).asPng())

const preview = process.argv.includes('--preview') ? path.join(artDir, 'preview') : null
if (preview) fs.mkdirSync(preview, { recursive: true })
const jobs = [...Object.entries(sides).map(([k, svg]) => [`side-${k}`, svg, 164]), ['header', header, 150]]
for (const [name, svg, base] of jobs) {
  for (const s of SCALES) {
    const w = Math.round(base * s)
    const img = renderPng(svg, w)
    fs.writeFileSync(path.join(artDir, `${name}-${w}.bmp`), bmp(img))
    if (preview && s === 2) fs.writeFileSync(path.join(preview, `${name}.png`), img.asPng())
  }
}
if (preview) for (const s of [16, 24, 32, 48, 256]) fs.writeFileSync(path.join(preview, `icon-${s}.png`), renderPng(logo({ small: s <= 32 }), s).asPng())
console.log('icon written to', assets, '\ninstaller art written to', artDir)
