// build.mjs supplies the constant `files`, including a local copy of INSTALL.md.
const home = 'https://aasharp.io';
const guideOrigin = 'https://init.aasharp.io';
const guide = guideOrigin + files.guidePath;
const guideHost = new URL(guideOrigin).hostname;
const policies = {
  'Content-Security-Policy': "default-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'; img-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'",
  'X-Content-Type-Options': 'nosniff',
  'Referrer-Policy': 'strict-origin-when-cross-origin',
};

export default {
  async fetch(request) {
    const url = new URL(request.url);
    const path = url.pathname;
    const head = request.method === 'HEAD';
    function send(body, type, ttl = 0, status = 200, extra = {}) {
      return new Response(head ? null : body, {
        status,
        headers: {
          ...policies,
          'Content-Type': type === 'image/webp' ? type : type + '; charset=utf-8',
          'Cache-Control': ttl ? 'public, max-age=' + ttl : 'no-store',
          ...extra,
        },
      });
    }
    if (!head && request.method !== 'GET') {
      return send('Method not allowed', 'text/plain', 0, 405, { Allow: 'GET, HEAD' });
    }
    if (url.hostname === 'www.aasharp.io') {
      return Response.redirect(home + path + url.search, 308);
    }
    if (url.protocol === 'http:' && [guideHost, 'aasharp.io'].includes(url.hostname)) {
      return Response.redirect((url.hostname === guideHost ? guideOrigin : home) + path + url.search, 308);
    }
    if (path === '/install') return Response.redirect(home + '/#install', 302);
    const installer = url.hostname === guideHost;
    const installHeaders = {
      'Cache-Control': 'no-store, no-transform',
      'X-Guide-Release': files.release,
      'X-Guide-Revision': files.guideRevision,
      'X-Robots-Tag': 'noindex',
      'X-Script-SHA256': files.scriptHash,
    };
    if (installer && (path === '/install.ps1' || path === files.guidePath + '/install.ps1')) {
      return send(files.script, 'text/plain', 0, 200, {
        ...installHeaders, 'Content-Location': guide + '/install.ps1',
      });
    }
    const archive = installer && files.archives.find(a =>
      path === a.path || path === a.path + '/' || path === a.path + '/install.ps1');
    if (archive) {
      const executable = path.endsWith('/install.ps1');
      return send(executable ? archive.installer : archive.guide, executable ? 'text/plain' : 'text/markdown', 0, 200, {
        ...installHeaders,
        'X-Guide-Release': archive.release,
        'X-Guide-Revision': archive.revision,
        'X-Script-SHA256': archive.sha256,
        'Content-Location': guideOrigin + archive.path + (executable ? '/install.ps1' : ''),
      });
    }
    if (installer && /^\/windows\/preview\.5\/?$/.test(path)) {
      return send(files.previous, 'text/markdown', 0, 200, {
        'Cache-Control': 'no-store, no-transform',
        'X-Guide-Release': 'v0.3.0-preview.5',
        'X-Robots-Tag': 'noindex',
        'Content-Location': guideOrigin + '/windows/preview.5',
      });
    }
    if ((installer && ['/',files.guidePath,files.guidePath+'/'].includes(path))
        || path === '/INSTALL.md' || path === '/install.md') {
      return send(files.markdown, 'text/markdown', 0, 200, {
        ...installHeaders, 'X-Guide-Source': 'bundled', 'Content-Location': guide,
      });
    }
    switch (path) {
      // Serve the reviewed HTML unchanged. The CSP allows only the bundled client.
      case '/': return send(files.html, 'text/html', 60, 200, {
        'Cache-Control': 'public, no-transform, max-age=60',
      });
      case '/style.css': return send(files.css, 'text/css', 300);
      case '/app.js': return send(files.js, 'text/javascript', 300);
      case '/keycap.webp': {
        if (head) return send(null, 'image/webp', 3600);
        if (Uint8Array.fromBase64) return send(Uint8Array.fromBase64(files.webp), 'image/webp', 3600);
        const binary = atob(files.webp);
        const image = new Uint8Array(binary.length);
        for (let i = 0; i < image.length; i++) image[i] = binary.charCodeAt(i);
        return send(image, 'image/webp', 3600);
      }
      case '/favicon.ico':
      case '/favicon.svg': return send(files.svg, 'image/svg+xml', 3600);
      case '/robots.txt': return send('User-agent: *\nAllow: /\nSitemap: ' + home + '/sitemap.xml\n', 'text/plain', 3600);
      case '/sitemap.xml':
        return send('<?xml version="1.0" encoding="UTF-8"?>\n' +
          '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9"><url><loc>' +
          home + '/</loc></url></urlset>\n', 'application/xml', 3600);
      default: return send('Not found', 'text/plain', 0, 404);
    }
  },
};
