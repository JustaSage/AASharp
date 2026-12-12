import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';

const here = file => new URL(file, import.meta.url);
const read = (file, encoding = 'utf8') => readFile(here(file), encoding);
const release = 'v0.3.0-preview.6';
const guidePath = '/windows/preview.6';
const downloads = 'https://github.com/JustaSage/AASharp/releases/download/' + release + '/';
const script = (await read('../packaging/install.ps1')).replaceAll('\r\n', '\n');
const hashes = [...script.matchAll(/^    (?:x64|arm64) += '([0-9a-f]{64})'$/gm)].map(match => match[1]);
if (new Set(hashes).size !== 2 || /\+([0-9a-f])\1{39}'/.test(script) || hashes.some(hash => /^([0-9a-f])\1{63}$/.test(hash))) {
  throw new Error('Build the two release packages and pin the actual commit and SHA-256 values before deployment.');
}
const files = {
  release,
  guidePath,
  guideRevision: 'windows-bootstrap-1',
  html: await read('index.html'),
  css: await read('style.css'),
  js: await read('app.js'),
  webp: await read('keycap.webp', 'base64'),
  svg: await read('favicon.svg'),
  markdown: (await read('../INSTALL.md')).replaceAll('\r\n', '\n'),
  previous: (await read('versions/preview.5.md')).replaceAll('\r\n', '\n'),
  script,
  scriptHash: createHash('sha256').update(script).digest('hex'),
};

// Ship one reviewed, self-contained revision for the guide, script and homepage.
// A mutable GitHub response cannot silently change what a user runs.
const command = "([scriptblock]::Create((Invoke-RestMethod 'https://init.aasharp.io";
if (!files.markdown.startsWith('# 安装 AA# · Windows ' + release.slice(1)) ||
    !files.markdown.includes(command + guidePath + "/install.ps1'))) -Json") ||
    !files.previous.startsWith('# 安装 AA# · Windows 0.3.0-preview.5') ||
    !files.html.includes('id="prompt">请按照 https://init.aasharp.io 的说明安装 AA#</p>') ||
    !files.html.includes(command + "/install.ps1')))") ||
    !files.html.includes('/releases/tag/' + release + '"') ||
    !['x64.exe', 'arm64.exe'].every(arch => files.html.includes(downloads + 'AASharp-Setup-win-' + arch)) ||
    !files.html.includes(downloads + 'SHA256SUMS.txt') ||
    !script.includes("$version = '" + release.slice(1) + '+') ||
    !/^\$version = '[^']+\+[0-9a-f]{40}'$/m.test(script) ||
    !['x64','arm64'].every(arch => new RegExp('^    ' + arch + " += '[0-9a-f]{64}'$", 'm').test(script)) ||
    !/^[\x00-\x7f]+$/.test(script)) {
  throw new Error('The installation guide, Windows package pins and website must match ' + release);
}
const source = 'const files = ' + JSON.stringify(files) + ';\n' + await read('worker.mjs');
await mkdir(here('.build/'), { recursive: true });
await writeFile(here('.build/worker.mjs'), source);
