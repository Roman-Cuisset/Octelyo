import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../site-dist/', import.meta.url));
const port = Number(process.argv[2] || 8788);
if (!Number.isInteger(port) || port < 1024 || port > 65535) throw new Error('Invalid preview port.');
await stat(path.join(root, 'fr', 'index.html'));

const types = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.webp': 'image/webp',
  '.ico': 'image/x-icon',
  '.xml': 'application/xml; charset=utf-8',
  '.txt': 'text/plain; charset=utf-8',
};

const config = await readFile(path.join(root, '_headers'), 'utf8');
const headers = Object.fromEntries(
  [...config.split(/\r?\n\S/)[0].matchAll(/^\s+([^:\n]+): (.+)$/gm)]
    .map(([, name, value]) => [name, value.replace(/; upgrade-insecure-requests$/, '')]),
);

const langSet = new Set(['fr', 'en', 'ru', 'de', 'es', 'it', 'pt', 'pl', 'be', 'uk', 'nl', 'cs', 'zh-Hans', 'ja', 'tr']);

createServer(async (request, response) => {
  if (!['GET', 'HEAD'].includes(request.method)) {
    response.writeHead(405, { Allow: 'GET, HEAD' }).end();
    return;
  }
  const url = new URL(request.url, 'http://127.0.0.1');
  const route = decodeURIComponent(url.pathname);
  if (route.includes('..')) {
    response.writeHead(400).end();
    return;
  }

  let name = route.slice(1);
  if (route === '/' || route.endsWith('/')) name += 'index.html';
  else if (!path.posix.extname(name)) name += '.html';

  let bytes;
  if (!name.startsWith('_') && !name.startsWith('.')) {
    try {
      bytes = await readFile(path.join(root, name));
    } catch (error) {
      if (!['ENOENT', 'EISDIR'].includes(error.code)) {
        response.writeHead(500).end();
        return;
      }
    }
  }
  const status = bytes ? 200 : 404;
  if (!bytes) {
    const first = route.split('/')[1];
    name = langSet.has(first) ? `${first}/404.html` : '404.html';
    bytes = await readFile(path.join(root, name));
  }
  response.writeHead(status, {
    ...headers,
    'Cache-Control': 'no-store',
    'Content-Type': types[path.extname(name)] || 'application/octet-stream',
    'Content-Length': bytes.length,
  });
  response.end(request.method === 'HEAD' ? undefined : bytes);
}).listen(port, '127.0.0.1', () => {
  console.log(`Octelyo preview: http://127.0.0.1:${port}/fr/ (root auto-detect: http://127.0.0.1:${port}/)`);
});
