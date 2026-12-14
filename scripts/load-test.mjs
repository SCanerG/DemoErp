// Hız ölçümü ve yük testi: aynı anda N kişinin canlı sohbete soru sorduğu durumu canlandırır.
// Her soru için iki süre ölçülür:
//   quick: hazır rakamdan anında cevap (/api/ai/quick)
//   data:  normal yol; küme açıksa iş sırası (/api/ai/jobs), kapalıysa akış (/api/ai/chat/stream), ilk rapor verisine kadar
// Sonuçta her yol için kaç soru, kaç hata ve süre dağılımı (orta değer, %95, en kötü) yazılır.
//
// Kullanım (PowerShell):
//   $env:LOAD_EMAIL="..."; $env:LOAD_PASSWORD="..."; node scripts/load-test.mjs --api https://demoproject.scgenco.com/api --users 20 --rounds 3
// Seçenekler: --mode quick|data|both (varsayılan both), --compute cpu|gpu (varsayılan cpu), --think-time 2000 (ms, kişi başı sorular arası bekleme)
// --commentary: yapay zekâ yorumu da istenir ve bitene kadar geçen süre ayrıca ölçülür (ekran kartını/modeli ölçen kısım budur).
// Test hesapları: --test-accounts 10 ile test1@demo.com ... test10@demo.com hesapları LOAD_PASSWORD şifresiyle kullanılır;
// yoksa önce kayıt sayfasındaki gibi açılır (en düşük yetki: Viewer, yalnız okur). Şifre en az 12 karakter olmalıdır.
// Hesaplar sonra Yönetim > Kullanıcılar ekranından pasifleştirilebilir veya silinebilir.
// Not: normal yol kullanıcı başına dakikada AiAssistant:RequestsPerMinute (varsayılan 10) soruyla sınırlıdır. Tek hesapla çok
// kişi canlandırılırsa 429 görülür; bunlar "quota" olarak ayrı sayılır. Gerçekçi ölçüm için LOAD_ACCOUNTS="e1:p1,e2:p2" ile
// birden fazla hesap verilebilir; sanal kişiler hesaplara sırayla dağıtılır.

export const questions = [
  'Bu ay ne kadar satış yaptık?',
  'Bugün ne kadar satış yaptık?',
  'Geçen ay satışlarımız ne kadar?',
  'Bu ay en çok satan ürünler hangileri?',
  'En iyi müşterimiz kim?',
  'Stokta olmayan ürünler hangileri?',
  'Hangi ürünlerin stoğu azalıyor?',
  'Onay bekleyen siparişler kaç tane?',
];

export function percentile(values, p) {
  if (!values.length) return null;
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.min(sorted.length - 1, Math.max(0, Math.ceil(p / 100 * sorted.length) - 1))];
}

export function summarize(samples) {
  const ok = samples.filter(s => s.ok).map(s => s.ms);
  const errors = {};
  for (const s of samples.filter(s => !s.ok)) errors[s.error] = (errors[s.error] ?? 0) + 1;
  return { count: samples.length, ok: ok.length, errors, mean: ok.length ? ok.reduce((a, b) => a + b, 0) / ok.length : null, p50: percentile(ok, 50), p95: percentile(ok, 95), max: ok.length ? Math.max(...ok) : null };
}

export function parseArgs(argv) {
  const options = { api: 'http://localhost:5080/api', users: 10, rounds: 3, mode: 'both', compute: 'cpu', thinkTime: 2000, testAccounts: 0, commentary: false };
  for (let i = 0; i < argv.length; i += 2) {
    const [key, value] = [argv[i], argv[i + 1]];
    if (key === '--commentary') { options.commentary = true; i--; continue; }
    if (key === '--api') options.api = value.replace(/\/$/, '');
    else if (key === '--users') options.users = Number(value);
    else if (key === '--rounds') options.rounds = Number(value);
    else if (key === '--mode') options.mode = value;
    else if (key === '--compute') options.compute = value;
    else if (key === '--think-time') options.thinkTime = Number(value);
    else if (key === '--test-accounts') options.testAccounts = Number(value);
    else throw new Error(`Unknown option ${key}`);
  }
  if (!(options.users >= 1 && options.users <= 200) || !(options.rounds >= 1 && options.rounds <= 50)) throw new Error('Use 1-200 users and 1-50 rounds.');
  if (!(options.testAccounts >= 0 && options.testAccounts <= 50)) throw new Error('Use 0-50 test accounts.');
  if (!['quick', 'data', 'both'].includes(options.mode) || !['cpu', 'gpu'].includes(options.compute)) throw new Error('Invalid --mode or --compute.');
  const url = new URL(options.api);
  if (url.protocol !== 'https:' && !['localhost', '127.0.0.1'].includes(url.hostname)) throw new Error('Use HTTPS for a remote API so the password is not sent in clear text.');
  return options;
}

export function accounts(env, testAccounts = 0) {
  if (testAccounts > 0) {
    if (!env.LOAD_PASSWORD || env.LOAD_PASSWORD.length < 12) throw new Error('Set LOAD_PASSWORD to a password of at least 12 characters for the test accounts.');
    return Array.from({ length: testAccounts }, (_, i) => ({ email: `test${i + 1}@demo.com`, password: env.LOAD_PASSWORD, create: true }));
  }
  const list = env.LOAD_ACCOUNTS ? env.LOAD_ACCOUNTS.split(',').map(pair => { const i = pair.indexOf(':'); return { email: pair.slice(0, i), password: pair.slice(i + 1) }; })
    : env.LOAD_EMAIL && env.LOAD_PASSWORD ? [{ email: env.LOAD_EMAIL, password: env.LOAD_PASSWORD }] : [];
  if (!list.length || list.some(a => !a.email || !a.password)) throw new Error('Set LOAD_EMAIL and LOAD_PASSWORD (or LOAD_ACCOUNTS="email:password,...").');
  return list;
}

const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

async function call(api, token, path, init = {}) {
  const response = await fetch(api + path, { ...init, headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}), ...init.headers } });
  return response;
}

// Giriş/kayıt dakikada 20 istekle sınırlıdır; sınıra takılınca bir dakika beklenip yeniden denenir.
async function auth(api, path, body, log) {
  for (let attempt = 0; ; attempt++) {
    const response = await call(api, null, path, { method: 'POST', body: JSON.stringify(body) });
    if (response.status !== 429 || attempt >= 3) return response;
    log('Giriş sınırına takıldı, 1 dakika bekleniyor…');
    await sleep(61_000);
  }
}

function failure(response) {
  return response.status === 429 ? 'quota' : `http ${response.status}`;
}

// Hazır rakam: 200 = anında cevap; 204 = hazır rakam yok (soru normal yoldan gider), hata sayılmaz ama ayrıca sayılır.
async function quick(api, token, question) {
  const started = performance.now();
  const response = await call(api, token, '/ai/quick', { method: 'POST', body: JSON.stringify({ message: question, language: 'tr' }) });
  const ms = performance.now() - started;
  if (response.status === 204) return { ok: false, error: 'no snapshot', ms };
  if (!response.ok) return { ok: false, error: failure(response), ms };
  await response.json();
  return { ok: true, ms };
}

// Normal yol: ilk rapor verisi gelene kadar geçen süre (yorum beklenmez).
async function data(api, token, question, cluster, compute, commentary = false) {
  const request = { message: question, language: 'tr', compute, think: false, commentary };
  const started = performance.now();
  if (!cluster) {
    const response = await call(api, token, '/ai/chat/stream', { method: 'POST', body: JSON.stringify(request) });
    if (!response.ok || !response.body) return { ok: false, error: failure(response), ms: performance.now() - started };
    const reader = response.body.getReader();
    const { value } = await reader.read();
    const ms = performance.now() - started;
    if (!commentary) { await reader.cancel().catch(() => { }); return value?.length ? { ok: true, ms } : { ok: false, error: 'empty', ms }; }
    while (!(await reader.read()).done) { /* yorum akışı bitene kadar oku */ }
    return value?.length ? { ok: true, ms, commentaryMs: performance.now() - started } : { ok: false, error: 'empty', ms };
  }
  const submitted = await call(api, token, '/ai/jobs', { method: 'POST', body: JSON.stringify({ clientRequestId: crypto.randomUUID(), request }) });
  if (!submitted.ok) return { ok: false, error: failure(submitted), ms: performance.now() - started };
  let job = await submitted.json();
  while (job.state === 'queued' || job.state === 'running') {
    if (performance.now() - started > 180_000) return { ok: false, error: 'timeout', ms: performance.now() - started };
    await sleep(300);
    const polled = await call(api, token, `/ai/jobs/${job.id}`);
    if (!polled.ok) return { ok: false, error: failure(polled), ms: performance.now() - started };
    job = await polled.json();
  }
  const ms = performance.now() - started;
  if (job.state !== 'done') return { ok: false, error: job.error ?? job.state, ms };
  // Yorum işten sonra, sıra dışında yazılır; işin satırı yorum bitene kadar okunur.
  while (commentary && job.response?.commentaryPending) {
    if (performance.now() - started > 300_000) return { ok: true, ms, node: job.node, commentaryMs: null };
    await sleep(500);
    const polled = await call(api, token, `/ai/jobs/${job.id}`);
    if (!polled.ok) break;
    job = await polled.json();
  }
  return { ok: true, ms, node: job.node, commentaryMs: commentary ? performance.now() - started : undefined };
}

export async function run(options, env, log = console.log) {
  const tokens = [];
  let created = 0;
  for (const account of accounts(env, options.testAccounts)) {
    if (account.create) {
      // 201: açıldı, 409: zaten var. Önce kayıt denenir ki var olan hesap için boşuna giriş hatası sayılmasın.
      const registered = await auth(options.api, '/auth/register', { name: `Yuk testi ${account.email.split('@')[0]}`, email: account.email, password: account.password }, log);
      if (registered.status === 201) created++;
      else if (registered.status !== 409) throw new Error(`Could not create ${account.email} (HTTP ${registered.status}).`);
    }
    const response = await auth(options.api, '/auth/login', { email: account.email, password: account.password }, log);
    if (!response.ok) throw new Error(`Login failed for ${account.email} (HTTP ${response.status}). If the account already existed, check its password.`);
    tokens.push((await response.json()).accessToken);
  }
  if (created) log(`${created} test hesabı açıldı.`);
  const status = await (await call(options.api, tokens[0], '/ai/status')).json();
  log(`API ${options.api} · küme: ${status.cluster ? 'açık' : 'kapalı'} · ${options.users} kişi × ${options.rounds} soru · hesap: ${tokens.length}`);
  const samples = { quick: [], data: [], comment: [] };
  const nodes = {};
  const started = performance.now();
  await Promise.all(Array.from({ length: options.users }, async (_, user) => {
    const token = tokens[user % tokens.length];
    await sleep(Math.random() * 1000); // Herkes aynı milisaniyede basmasın.
    for (let round = 0; round < options.rounds; round++) {
      const question = questions[(user + round) % questions.length];
      try {
        if (options.mode !== 'data') samples.quick.push(await quick(options.api, token, question));
        if (options.mode !== 'quick') {
          const result = await data(options.api, token, question, !!status.cluster, options.compute, options.commentary);
          if (result.node) nodes[result.node] = (nodes[result.node] ?? 0) + 1;
          samples.data.push(result);
          if (options.commentary && result.ok) samples.comment.push(result.commentaryMs ? { ok: true, ms: result.commentaryMs } : { ok: false, error: 'no commentary', ms: 0 });
        }
      } catch (error) {
        samples[options.mode === 'quick' ? 'quick' : 'data'].push({ ok: false, error: error instanceof Error ? error.message : String(error), ms: 0 });
      }
      await sleep(options.thinkTime);
    }
  }));
  const seconds = (performance.now() - started) / 1000;
  const report = {};
  for (const [name, list] of Object.entries(samples)) if (list.length) {
    const s = report[name] = summarize(list);
    const fmt = v => v === null ? '-' : `${(v / 1000).toFixed(2)} sn`;
    log(`${name.padEnd(6)} ${s.ok}/${s.count} başarılı · ortalama ${fmt(s.mean)} · medyan ${fmt(s.p50)} · %95 ${fmt(s.p95)} · en kötü ${fmt(s.max)}${Object.keys(s.errors).length ? ' · ' + JSON.stringify(s.errors) : ''}`);
  }
  if (Object.keys(nodes).length) log(`Cevaplayan bilgisayarlar: ${JSON.stringify(nodes)}`);
  log(`Toplam ${seconds.toFixed(1)} sn`);
  return report;
}

if (process.argv[1]?.endsWith('load-test.mjs')) {
  run(parseArgs(process.argv.slice(2)), process.env).catch(error => { console.error(error.message); process.exitCode = 1; });
}
