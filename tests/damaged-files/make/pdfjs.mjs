// The first page of a PDF by pdf.js, for measure.py: node pdfjs.mjs FOLDER-WITH-node_modules FILE OUT.png
import fs from 'fs'; import path from 'path'; import { createRequire } from 'module'; import { pathToFileURL } from 'url';
const [folder, file, out] = process.argv.slice(2);
const load = createRequire(path.join(path.resolve(folder), 'x.js'));
const pdfjs = await import(pathToFileURL(load.resolve('pdfjs-dist/legacy/build/pdf.mjs')));
const { createCanvas } = load('@napi-rs/canvas');
const data = path.join(path.dirname(load.resolve('pdfjs-dist/package.json')), '/');
const document = await pdfjs.getDocument({ data: new Uint8Array(fs.readFileSync(file)), verbosity: 0,
  standardFontDataUrl: data + 'standard_fonts/', cMapUrl: data + 'cmaps/', cMapPacked: true }).promise;
const page = await document.getPage(1);
console.log((await page.getTextContent()).items.map(i => i.str + (i.hasEOL ? '\n' : ' ')).join(''));
const viewport = page.getViewport({ scale: 1 });
const canvas = createCanvas(Math.min(viewport.width, 4000), Math.min(viewport.height, 4000));
await page.render({ canvas, canvasContext: canvas.getContext('2d'), viewport }).promise;
fs.writeFileSync(out, canvas.toBuffer('image/png'));
process.exit(0);
