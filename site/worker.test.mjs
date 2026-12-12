import { createHash } from 'node:crypto';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import test from 'node:test';
import './build.mjs';

const { default: worker } = await import('./.build/worker.mjs');
const read = file => readFile(new URL(file, import.meta.url));
const request = (url, method = 'GET') => worker.fetch(new Request(new URL(url, 'https://aasharp.io'), { method }));
const original = (await read('../INSTALL.md')).toString();
const release = 'v0.3.0-preview.9';
const guide = 'https://init.aasharp.io/windows/preview.9';
const repo = 'https://github.com/JustaSage/AASharp';

test('both AI buttons use the requested single sentence and a separate Windows command', async () => {
  const html = await (await request('/')).text();
  assert.equal(html.match(/id="prompt">([^<]*)</)?.[1], '请按照 https://init.aasharp.io 的说明安装 AA#');
  assert.equal(html.match(/data-copy="prompt"/g)?.length, 2);
  assert.equal(html.match(/data-copy="shell-command"/g)?.length, 1);
  assert.match(html, /id="shell-command">&amp; \(\[scriptblock\]::Create\(\(Invoke-RestMethod 'https:\/\/init\.aasharp\.io\/install\.ps1'\)\)\)/);
  assert.ok(html.includes(repo + '/releases/tag/' + release));
  assert.doesNotMatch(html, /macOS|Linux|苹果电脑|preview\.[5678]|私有MAA|专用MAA/);
  for (const file of ['AASharp-Setup-win-x64.exe', 'AASharp-Setup-win-arm64.exe', 'SHA256SUMS.txt']) {
    assert.ok(html.includes(repo + '/releases/download/' + release + '/' + file));
  }
  assert.equal(html.match(/role="tab"/g)?.length, 3);
  for (const [,id] of html.matchAll(/aria-controls="([^"]+)"/g)) assert.ok(html.includes('id="'+id+'"'));
  for (const label of ['所需依赖（MAA）','不再显示','定时唤醒','第五个标签','复制接入配置','准备环境','设置向导','新手引导','游戏资源自动更新','自动下载更新包','Mirror 酱']) {
    assert.ok(html.includes(label),label);
  }
});

test('static routes serve exact asset bytes, including under workers.dev', async () => {
  for (const [path, file, type] of [
    ['/', 'index.html', 'text/html'],
    ['https://test.workers.dev/', 'index.html', 'text/html'],
    ['/style.css?v=1', 'style.css', 'text/css'],
    ['/app.js', 'app.js', 'text/javascript'],
    ['/keycap.webp', 'keycap.webp', 'image/webp'],
    ['/favicon.svg', 'favicon.svg', 'image/svg+xml'],
    ['/favicon.ico', 'favicon.svg', 'image/svg+xml'],
  ]) {
    const r = await request(path);
    assert.equal(r.status, 200);
    assert.equal(r.headers.get('content-type').split(';')[0], type);
    assert.match(r.headers.get('content-security-policy'), /script-src 'self'/);
    assert.deepEqual(Buffer.from(await r.arrayBuffer()), await read(file));
    const head = await request(path, 'HEAD');
    assert.equal(head.body, null);
    assert.equal(head.headers.get('content-type'), r.headers.get('content-type'));
  }
  assert.match(await (await request('/robots.txt')).text(), /Sitemap: https:\/\/aasharp\.io\/sitemap.xml/);
  assert.match((await request('/')).headers.get('cache-control'), /no-transform/);
  assert.match(await (await request('/sitemap.xml')).text(), /<loc>https:\/\/aasharp\.io\//);
});

test('canonical redirects keep a fixed authority and reject unsafe methods and paths', async () => {
  const www = await request('https://www.aasharp.io//example.org/?ref=1');
  assert.equal(www.status, 308);
  assert.equal(www.headers.get('location'), 'https://aasharp.io//example.org/?ref=1');
  assert.equal((await request('http://init.aasharp.io/')).headers.get('location'), 'https://init.aasharp.io/');
  assert.equal((await request('http://init.aasharp.io/windows/preview.9')).headers.get('location'), guide);
  assert.equal((await request('https://init.aasharp.io/windows/preview.999')).status, 404);
  assert.equal((await request('/windows/preview.9')).status, 404);
  assert.equal((await request('/install')).headers.get('location'), 'https://aasharp.io/#install');
  assert.equal((await request('/__proto__')).status, 404);
  assert.equal((await request('https://init.aasharp.io/unknown')).status, 404);
  const denied = await request('/INSTALL.md', 'POST');
  assert.equal(denied.status, 405);
  assert.equal(denied.headers.get('allow'), 'GET, HEAD');
});

test('guide and script serve one release with no runtime network access', async t => {
  const network = t.mock.method(globalThis,'fetch',()=>{throw new Error('unexpected runtime fetch');});
  for (const path of [guide,guide+'/',guide+'?url=https://example.org','https://init.aasharp.io/','https://init.aasharp.io/INSTALL.md','/INSTALL.md','/install.md']) {
    const r = await request(path);
    assert.equal(r.status,200);
    assert.equal(r.headers.get('content-location'),guide);
    assert.equal(r.headers.get('x-guide-release'),release);
    assert.match(r.headers.get('cache-control'),/no-store/);
    const text = await r.text();
    assert.equal(text,original.replaceAll('\r\n','\n'));
    assert.match(text.slice(0,400), /Invoke-RestMethod.*install\.ps1.*-Json/);
    assert.doesNotMatch(text,/git clone|dotnet (build|publish)|maa_skill_update\.py/);
    for (const key of ['MAA_AGREEMENT_REQUIRED','maa_confirm_agreement','maa_verify','ready=true','-Status','maa_desktop_status']) assert.ok(text.includes(key));
  }
  const expected = (await read('../packaging/install.ps1')).toString().replaceAll('\r\n','\n');
  for (const path of ['https://init.aasharp.io/install.ps1',guide+'/install.ps1',guide+'/install.ps1?arch=x86']) {
    const r = await request(path);
    assert.equal(r.status,200);
    assert.match(r.headers.get('content-type'),/^text\/plain; charset=utf-8/);
    assert.match(r.headers.get('cache-control'),/no-store/);
    assert.equal(r.headers.get('x-script-sha256'),createHash('sha256').update(expected).digest('hex'));
    assert.equal(await r.text(),expected);
    assert.equal((await request(path,'HEAD')).body,null);
    assert.equal((await request(path,'POST')).status,405);
  }
  assert.doesNotMatch(expected,/Get-FileHash -LiteralPath/);
  assert.match(expected,/SHA256\]::Create\(\)[\s\S]+--bundle-info[\s\S]+install --terminal --json/);
  assert.doesNotMatch(expected,/Set-ExecutionPolicy|ExecutionPolicy Bypass|-Verb RunAs|maa_confirm_agreement|accept=true/i);
  assert.equal(network.mock.callCount(),0);
});
test('pinned older guides are never retargeted to the new installer', async () => {
  for (const n of [6,7,8]) {
    const path = '/windows/preview.' + n;
    const base = 'https://init.aasharp.io' + path;
    const script = (await read('versions/preview.' + n + '.ps1')).toString().replaceAll('\r\n','\n');
    for (const suffix of ['', '/', '/install.ps1']) {
      const response = await request(base + suffix);
      assert.equal(response.status,200);
      assert.equal(response.headers.get('x-guide-release'),'v0.3.0-preview.' + n);
      assert.equal(response.headers.get('x-guide-revision'),'windows-bootstrap-' + (n-5));
      assert.equal(response.headers.get('x-script-sha256'),createHash('sha256').update(script).digest('hex'));
      assert.equal(response.headers.get('content-location'),base + (suffix === '/' ? '' : suffix));
      const ext = suffix.endsWith('.ps1') ? 'ps1' : 'md';
      assert.equal(await response.text(), (await read('versions/preview.' + n + '.' + ext)).toString().replaceAll('\r\n','\n'));
      assert.equal((await request(path + suffix)).status,404);
    }
  }
  const old = await request('https://init.aasharp.io/windows/preview.5');
  assert.equal(old.headers.get('x-guide-release'),'v0.3.0-preview.5');
  const contents = await old.text();
  assert.match(contents,/preview\.5/);
  assert.doesNotMatch(contents,/preview\.6/);
  assert.equal((await request('https://init.aasharp.io/windows/preview.5/install.ps1')).status,404);
  assert.equal((await request('/install.ps1')).status,404);
});
