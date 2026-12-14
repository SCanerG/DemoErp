// Yük testi betiğinin testleri: hesaplar, seçenekler, istatistik ve sahte bir API'ye karşı tam bir koşu.
import test from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import { accounts, parseArgs, percentile, run, summarize } from '../load-test.mjs';

test('percentiles and error counts', () => {
  assert.equal(percentile([5, 1, 3, 2, 4], 50), 3);
  assert.equal(percentile([5, 1, 3, 2, 4], 95), 5);
  assert.equal(percentile([], 50), null);
  assert.deepEqual(summarize([{ ok: true, ms: 10 }, { ok: false, error: 'quota', ms: 1 }, { ok: false, error: 'quota', ms: 1 }]),
    { count: 3, ok: 1, errors: { quota: 2 }, mean: 10, p50: 10, p95: 10, max: 10 });
});

test('options refuse a remote API over plain HTTP and need credentials', () => {
  assert.throws(() => parseArgs(['--api', 'http://example.com/api']), /HTTPS/);
  assert.equal(parseArgs(['--api', 'https://example.com/api/', '--users', '20']).api, 'https://example.com/api');
  assert.throws(() => accounts({}), /LOAD_EMAIL/);
  assert.throws(() => accounts({ LOAD_PASSWORD: 'Sifre1' }, 3), /12 characters/);
  assert.deepEqual(accounts({ LOAD_PASSWORD: 'YukTesti-2026!' }, 2).map(a => a.email), ['test1@demo.com', 'test2@demo.com']);
  assert.deepEqual(accounts({ LOAD_ACCOUNTS: 'a@x.com:p:1,b@x.com:q' }), [{ email: 'a@x.com', password: 'p:1' }, { email: 'b@x.com', password: 'q' }]);
});

for (const cluster of [false, true]) test(`a run measures quick and data answers (cluster ${cluster})`, async () => {
  let polls = 0, registered = 0;
  const server = http.createServer(async (req, res) => {
    for await (const _ of req) { /* drain */ }
    const json = body => { res.setHeader('Content-Type', 'application/json'); res.end(JSON.stringify(body)); };
    if (req.url === '/api/auth/register') { registered++; res.statusCode = registered === 1 ? 201 : 409; return res.end(); }
    if (req.url === '/api/auth/login') return json({ accessToken: 'synthetic' });
    if (req.headers.authorization !== 'Bearer synthetic') { res.statusCode = 401; return res.end(); }
    if (req.url === '/api/ai/status') return json({ available: true, cluster });
    if (req.url === '/api/ai/quick') return json({ answer: 'Bu ay 1 USD.', spoken: 'Bu ay 1 dolar.' });
    if (req.url === '/api/ai/chat/stream') { res.setHeader('Content-Type', 'application/x-ndjson'); return res.end('{"answer":"ok","commentaryPending":true}\n{"answer":"ok","commentary":"Yorum."}\n'); }
    if (req.url === '/api/ai/jobs') return json({ id: 'j1', state: 'queued' });
    if (req.url === '/api/ai/jobs/j1') return json(++polls % 2 ? { id: 'j1', state: 'running' } : { id: 'j1', state: 'done', node: 'ev-gpu', response: { commentaryPending: polls % 4 === 2 } });
    res.statusCode = 404; res.end();
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  try {
    const lines = [];
    const report = await run({ ...parseArgs(['--api', `http://127.0.0.1:${server.address().port}/api`, '--users', '3', '--rounds', '2', '--commentary', '--test-accounts', '2']), thinkTime: 0 },
      { LOAD_PASSWORD: 'synthetic-password' }, line => lines.push(line));
    assert.equal(registered, 2);
    assert.match(lines.join('\n'), /1 test hesabı açıldı/);
    assert.equal(report.quick.ok, 6);
    assert.equal(report.data.ok, 6);
    assert.equal(report.comment.ok, 6);
    if (cluster) assert.match(lines.join('\n'), /ev-gpu/);
  } finally { server.close(); }
});
