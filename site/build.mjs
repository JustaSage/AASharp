import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';

const here = file => new URL(file, import.meta.url);
const read = (file, encoding = 'utf8') => readFile(here(file), encoding);
const release = 'v0.3.0-preview.9';
const guidePath = '/windows/preview.9';
const downloads = 'https://github.com/JustaSage/AASharp/releases/download/' + release + '/';
const script = (await read('../packaging/install.ps1')).replaceAll('\r\n', '\n');
// A versioned link in an older conversation must keep the exact installer pins
// and instructions that were published together, even when / has moved on.
const archives = [];
for (const [name, revision, sha256] of [
  ['preview.6', 'windows-bootstrap-1', 'b0914112937c33a6ca75c2b5e17a6ff5a06a9a37b5ce6a339f6effca29730b50'],
  ['preview.7', 'windows-bootstrap-2', 'ff2542e4e00c0000f5bf2ace563adedcf7b0afa7af4769037d0144642fd109c2'],
  ['preview.8', 'windows-bootstrap-3', '27d8dbaa64fd00f30e2febb9b5b26b2c08f9659aa57e1f50aec94ff9328e2ce6'],
]) {
  const version = '0.3.0-' + name;
  const path = '/windows/' + name;
  const guide = (await read('versions/' + name + '.md')).replaceAll('\r\n', '\n');
  const installer = (await read('versions/' + name + '.ps1')).replaceAll('\r\n', '\n');
  if (!guide.startsWith('# 安装 AA# · Windows ' + version) ||
      !guide.includes('https://init.aasharp.io' + path + '/install.ps1') ||
      !installer.includes("$version = '" + version + '+') ||
      createHash('sha256').update(installer).digest('hex') !== sha256) {
    throw new Error('Mismatched historical guide or installer for ' + version);
  }
  archives.push({ path, release: 'v' + version, revision, sha256, guide, installer });
}
const hashes = [...script.matchAll(/^    (?:x64|arm64) += '([0-9a-f]{64})'$/gm)].map(match => match[1]);
if (new Set(hashes).size !== 2 || /\+([0-9a-f])\1{39}'/.test(script) || hashes.some(hash => /^([0-9a-f])\1{63}$/.test(hash))) {
  throw new Error('Build the two release packages and pin the actual commit and SHA-256 values before deployment.');
}
const files = {
  release,
  guidePath,
  guideRevision: 'windows-bootstrap-4',
  html: await read('index.html'),
  css: await read('style.css'),
  js: await read('app.js'),
  webp: await read('keycap.webp', 'base64'),
  svg: await read('favicon.svg'),
  markdown: (await read('../INSTALL.md')).replaceAll('\r\n', '\n'),
  previous: (await read('versions/preview.5.md')).replaceAll('\r\n', '\n'),
  archives,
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
