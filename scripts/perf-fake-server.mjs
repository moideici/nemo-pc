// Faux serveur Nemo pour scripts/perf.ps1 : répond vite et sans donnée personnelle, compte les requêtes par jeton.
// Usage : node perf-fake-server.mjs <port> <fichier-compteur.json>
import http from 'node:http';
import fs from 'node:fs';

const [port, counterFile] = [Number(process.argv[2] || 58801), process.argv[3] || 'perf-requests.json'];
const counts = {}; // jeton -> chemin -> n
const started = Date.now();

const json = (res, body, status = 200) => { res.writeHead(status, { 'content-type': 'application/json' }); res.end(JSON.stringify(body)); };
const now = () => new Date().toISOString();

http.createServer((req, res) => {
  const token = (req.headers.authorization || '').replace(/^Bearer\s+/i, '') || 'sans-jeton';
  const path = new URL(req.url, 'http://x').pathname;
  ((counts[token] ??= {})[path] ??= []).push(Date.now() - started);
  req.resume();
  req.on('end', () => {
    if (path === '/api/plan') return json(res, { reliable: true, generatedAt: now(), timetable: { used: true, available: true }, days: [] });
    if (path === '/api/version' || path === '/api/app/pc/latest') return json(res, { version: '0.1.0', required: '0.0.0' });
    if (path === '/api/me/overview') return json(res, {});
    if (path === '/api/me/sources') return json(res, null);
    if (path === '/api/generation/jobs') return json(res, { job: null });
    return json(res, {});
  });
}).listen(port, '127.0.0.1');

const save = () => fs.writeFileSync(counterFile, JSON.stringify(counts));
setInterval(save, 1000).unref?.();
process.on('SIGTERM', () => { save(); process.exit(0); });
process.on('SIGINT', () => { save(); process.exit(0); });
