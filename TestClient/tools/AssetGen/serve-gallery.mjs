// 브라우저 검수용 루프백 정적 서버. 외부 패키지와 게임 서버가 필요 없다.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { resolve, extname, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const types = { '.html': 'text/html; charset=utf-8', '.png': 'image/png', '.svg': 'image/svg+xml', '.json': 'application/json' };
const server = createServer(async (request, response) => {
  try {
    const path = resolve(root, '.' + decodeURIComponent(new URL(request.url, 'http://127.0.0.1').pathname));
    if (!path.startsWith(resolve(root) + sep) || !types[extname(path)]) {
      response.writeHead(403).end();
      return;
    }
    const content = await readFile(path);
    response.writeHead(200, { 'Content-Type': types[extname(path)] }).end(content);
  } catch { response.writeHead(404).end(); }
});
server.listen(8765, '127.0.0.1', () => console.log('http://127.0.0.1:8765/Assets/gallery.html'));
process.stdin.on('data', () => server.close(() => process.exit(0)));
