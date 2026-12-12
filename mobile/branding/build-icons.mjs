/**
 * JM Download 图标生成器（单一来源）
 *
 * 一次生成 Web/PWA 与 Android 两套图标，几何完全一致：
 * 使用审核后的 Q 版角色原画生成启动器、圆形、自适应与网页图标。
 *
 *   node mobile/branding/build-icons.mjs
 *
 * 输出：
 *   mobile/frontend/icons     PWA / 网页图标
 *   mobile/android/Resources  Android 各密度图标
 */
import { deflateSync, inflateSync } from 'node:zlib';
import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const here = join(root, 'mobile/frontend/icons');
const androidRes = join(root, 'mobile/android/Resources');
const brandPath = join(root, 'output/android-brand/brand-avatar.png');
if (!existsSync(brandPath)) throw new Error('Run python mobile/branding/build-assets.py first.');
const brand = readRgbaPng(readFileSync(brandPath));

function readRgbaPng(bytes) {
  let offset = 8, width = 0, height = 0;
  const chunks = [];
  while (offset + 12 <= bytes.length) {
    const length = bytes.readUInt32BE(offset);
    const type = bytes.toString('ascii', offset + 4, offset + 8);
    const data = bytes.subarray(offset + 8, offset + 8 + length);
    if (type === 'IHDR') {
      width = data.readUInt32BE(0); height = data.readUInt32BE(4);
      if (data[8] !== 8 || data[9] !== 6 || data[12] !== 0) throw new Error('brand-avatar.png must be non-interlaced 8-bit RGBA. Run mobile/branding/build-assets.py.');
    }
    if (type === 'IDAT') chunks.push(data);
    offset += length + 12;
  }
  const decoded = inflateSync(Buffer.concat(chunks));
  const stride = width * 4, rgba = Buffer.alloc(stride * height);
  const paeth = (a,b,c) => { const p=a+b-c, pa=Math.abs(p-a), pb=Math.abs(p-b), pc=Math.abs(p-c); return pa<=pb&&pa<=pc?a:pb<=pc?b:c; };
  let source = 0;
  for (let y=0;y<height;y++) {
    const filter=decoded[source++];
    if (filter > 4) throw new Error('Unsupported PNG filter');
    for (let x=0;x<stride;x++) {
      const index=y*stride+x, left=x>=4?rgba[index-4]:0, up=y?rgba[index-stride]:0, upperLeft=y&&x>=4?rgba[index-stride-4]:0;
      const correction=filter===1?left:filter===2?up:filter===3?Math.floor((left+up)/2):filter===4?paeth(left,up,upperLeft):0;
      rgba[index]=(decoded[source++]+correction)&255;
    }
  }
  return {width,height,rgba};
}

function render(size, shape) {
  const rgba = Buffer.alloc(size * size * 4);
  const foreground = shape === 'foreground';
  const scale = foreground ? .82 : 1;
  for (let y=0;y<size;y++) for(let x=0;x<size;x++) {
    const index=(y*size+x)*4;
    let coverage=0;
    for(let sy=0;sy<SAMPLES;sy++) for(let sx=0;sx<SAMPLES;sx++) {
      const u=(x+(sx+.5)/SAMPLES)/size, v=(y+(sy+.5)/SAMPLES)/size;
      if(foreground||shape==='maskable'||(shape==='circle'?insideCircle(u,v):insideRoundedRect(u,v,.22)))coverage++;
    }
    const u=((x+.5)/size-.5)/scale+.5, v=((y+.5)/size-.5)/scale+.5;
    if(foreground&&(u<0||u>1||v<0||v>1))continue;
    const sourceX=Math.max(0,Math.min(brand.width-1,u*brand.width-.5));
    const sourceY=Math.max(0,Math.min(brand.height-1,v*brand.height-.5));
    const x0=Math.floor(sourceX), y0=Math.floor(sourceY), x1=Math.min(brand.width-1,x0+1), y1=Math.min(brand.height-1,y0+1), fx=sourceX-x0, fy=sourceY-y0;
    for(let channel=0;channel<4;channel++) {
      const p00=brand.rgba[(y0*brand.width+x0)*4+channel], p10=brand.rgba[(y0*brand.width+x1)*4+channel];
      const p01=brand.rgba[(y1*brand.width+x0)*4+channel], p11=brand.rgba[(y1*brand.width+x1)*4+channel];
      rgba[index+channel]=Math.round((p00*(1-fx)+p10*fx)*(1-fy)+(p01*(1-fx)+p11*fx)*fy);
    }
    rgba[index+3]=Math.round(rgba[index+3]*coverage/(SAMPLES*SAMPLES));
  }
  return encodePng(size,rgba);
}

/* ── PNG 编码 ── */

const CRC_TABLE = (() => {
  const table = new Int32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    table[n] = c;
  }
  return table;
})();

function crc32(buffer) {
  let c = 0xffffffff;
  for (const byte of buffer) c = CRC_TABLE[(c ^ byte) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

function chunk(type, data) {
  const length = Buffer.alloc(4);
  length.writeUInt32BE(data.length, 0);
  const body = Buffer.concat([Buffer.from(type, 'latin1'), data]);
  const crc = Buffer.alloc(4);
  crc.writeUInt32BE(crc32(body), 0);
  return Buffer.concat([length, body, crc]);
}

function encodePng(size, rgba) {
  const stride = size * 4 + 1;
  const raw = Buffer.alloc(stride * size);
  for (let y = 0; y < size; y++) {
    raw[y * stride] = 0;
    rgba.copy(raw, y * stride + 1, y * size * 4, (y + 1) * size * 4);
  }
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(size, 0);
  ihdr.writeUInt32BE(size, 4);
  ihdr[8] = 8;
  ihdr[9] = 6;
  return Buffer.concat([
    Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]),
    chunk('IHDR', ihdr),
    chunk('IDAT', deflateSync(raw, { level: 9 })),
    chunk('IEND', Buffer.alloc(0))
  ]);
}

/* ── 几何（归一化坐标，y 轴向下） ── */

const insideRoundedRect = (px, py, radius) => {
  const ax = Math.abs(px - 0.5), ay = Math.abs(py - 0.5);
  const dx = Math.max(ax - (0.5 - radius), 0);
  const dy = Math.max(ay - (0.5 - radius), 0);
  return Math.hypot(dx, dy) <= radius;
};

const insideCircle = (px, py) => Math.hypot(px - 0.5, py - 0.5) <= 0.5;

/* ── 渲染 ── */

const SAMPLES = 3;
/* ── 输出 ── */

mkdirSync(here, { recursive: true });
const web = [
  ['icon-192.png', 192, 'rounded'],
  ['icon-512.png', 512, 'rounded'],
  ['icon-maskable-512.png', 512, 'maskable'],
  ['apple-touch-icon.png', 180, 'maskable']
];
for (const [name, size, shape] of web) {
  writeFileSync(join(here, name), render(size, shape));
  console.log(`web      ${name} (${size}x${size}, ${shape})`);
}
if (existsSync(androidRes)) {
  const densities = [['mdpi', 1], ['hdpi', 1.5], ['xhdpi', 2], ['xxhdpi', 3], ['xxxhdpi', 4]];
  for (const [density, factor] of densities) {
    const dir = join(androidRes, `mipmap-${density}`);
    mkdirSync(dir, { recursive: true });
    writeFileSync(join(dir, 'ic_launcher.png'), render(Math.round(48 * factor), 'rounded'));
    writeFileSync(join(dir, 'ic_launcher_round.png'), render(Math.round(48 * factor), 'circle'));
    writeFileSync(join(dir, 'ic_launcher_foreground.png'), render(Math.round(108 * factor), 'foreground'));
  }
  console.log(`android  mipmap-*/ic_launcher[_round|_foreground] (${densities.length} 个密度)`);
}
