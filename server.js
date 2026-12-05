'use strict';
// PhoneLink — điều khiển máy tính Windows từ điện thoại qua Wi-Fi.
// Không cần cài thư viện: chỉ cần Node.js. Chạy: node server.js
const http = require('http');
const fs = require('fs');
const path = require('path');
const os = require('os');
const crypto = require('crypto');
const readline = require('readline');
const { spawn } = require('child_process');

const PORT = Number(process.env.PORT) || 8765;
const ROOT = __dirname;
const CONFIG_FILE = path.join(ROOT, 'config.json');
const UPLOAD_DIR = path.join(os.homedir(), 'Downloads', 'PhoneLink');

// ---------- Cấu hình & mã PIN (lưu lại để link trên điện thoại dùng được lâu dài) ----------
let config = {};
try { config = JSON.parse(fs.readFileSync(CONFIG_FILE, 'utf8')); } catch { /* lần đầu chạy */ }
if (!config.pin) {
  config.pin = String(crypto.randomInt(100000, 1000000));
  fs.writeFileSync(CONFIG_FILE, JSON.stringify(config, null, 2));
}
const PIN = String(config.pin);

// ---------- Chống dò PIN ----------
const failures = new Map(); // ip -> { n, until }
function pinOk(ip, given) {
  const f = failures.get(ip);
  if (f && f.until > Date.now()) return false;
  const a = Buffer.from(String(given || ''));
  const b = Buffer.from(PIN);
  const ok = a.length === b.length && crypto.timingSafeEqual(a, b);
  if (ok) { failures.delete(ip); return true; }
  const n = (f && f.until <= Date.now() && f.n >= 8 ? 0 : (f ? f.n : 0)) + 1;
  failures.set(ip, { n, until: n >= 8 ? Date.now() + 10 * 60 * 1000 : 0 });
  if (n >= 8) console.warn(`  ! Chặn ${ip} 10 phút vì nhập sai PIN quá nhiều lần.`);
  return false;
}
const isLocal = ip => ip === '127.0.0.1' || ip === '::1' || ip === '::ffff:127.0.0.1';

// ---------- Tiến trình điều khiển chuột/phím (PowerShell + C#) ----------
let helper = null;
let helperReady = false;
const clipWaiters = [];

function startHelper() {
  helperReady = false;
  helper = spawn('powershell.exe', [
    '-NoProfile', '-NoLogo', '-STA', '-ExecutionPolicy', 'Bypass',
    '-File', path.join(ROOT, 'helper.ps1'),
  ], { stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true });

  readline.createInterface({ input: helper.stdout }).on('line', line => {
    if (line === 'READY') { helperReady = true; console.log('  ✓ Bộ điều khiển chuột/bàn phím đã sẵn sàng.'); return; }
    if (line.startsWith('CLIP\t')) {
      const w = clipWaiters.shift();
      if (w) w(Buffer.from(line.slice(5), 'base64').toString('utf8'));
      return;
    }
    if (line.trim()) console.log('[helper]', line);
  });
  helper.stderr.on('data', d => console.error('[helper]', d.toString().trim()));
  helper.stdin.on('error', () => {});
  helper.on('exit', code => {
    helperReady = false;
    while (clipWaiters.length) clipWaiters.shift()('');
    console.error(`[helper] đã dừng (mã ${code}), khởi động lại...`);
    setTimeout(startHelper, 1000);
  });
}

function cmd(...parts) {
  if (helper && helperReady) helper.stdin.write(parts.join('\t') + '\n');
}
const b64 = s => Buffer.from(String(s), 'utf8').toString('base64');
const int = (v, lim) => Math.max(-lim, Math.min(lim, Math.trunc(Number(v) || 0)));

function clipGet() {
  return new Promise(resolve => {
    if (!helperReady) return resolve('');
    let done = false;
    const w = s => { if (!done) { done = true; resolve(s); } };
    clipWaiters.push(w);
    cmd('clipget');
    setTimeout(() => {
      const i = clipWaiters.indexOf(w);
      if (i >= 0) clipWaiters.splice(i, 1);
      w('');
    }, 3000);
  });
}

// ---------- Kết nối WebSocket (tự cài đặt, không cần thư viện) ----------
const clients = new Set();

function wsFrame(op, payload) {
  const len = payload.length;
  let head;
  if (len < 126) { head = Buffer.alloc(2); head[1] = len; }
  else if (len < 65536) { head = Buffer.alloc(4); head[1] = 126; head.writeUInt16BE(len, 2); }
  else { head = Buffer.alloc(10); head[1] = 127; head.writeBigUInt64BE(BigInt(len), 2); }
  head[0] = 0x80 | op;
  return Buffer.concat([head, payload]);
}

function broadcast(obj) { for (const c of clients) c.send(obj); }
function broadcastPeers() { broadcast({ t: 'peers', n: clients.size }); }

function handleUpgrade(req, socket) {
  const url = new URL(req.url, 'http://x');
  const ip = req.socket.remoteAddress;
  if (url.pathname !== '/ws' || !req.headers['sec-websocket-key'] || !pinOk(ip, url.searchParams.get('pin'))) {
    socket.end('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
    return;
  }
  const accept = crypto.createHash('sha1')
    .update(req.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
  socket.write('HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n' +
    `Sec-WebSocket-Accept: ${accept}\r\n\r\n`);
  socket.setNoDelay(true);

  const ua = req.headers['user-agent'] || '';
  const client = {
    name: /Android|iPhone|iPad|Mobile/i.test(ua) ? 'Điện thoại' : (isLocal(ip) ? 'Máy tính' : 'Thiết bị khác'),
    send(obj) { if (!socket.destroyed) socket.write(wsFrame(1, Buffer.from(JSON.stringify(obj)))); },
  };
  clients.add(client);
  console.log(`  → ${client.name} đã kết nối (${ip}).`);
  client.send({ t: 'hello', host: os.hostname(), me: client.name });
  broadcastPeers();

  let buf = Buffer.alloc(0);
  socket.on('data', chunk => {
    buf = Buffer.concat([buf, chunk]);
    while (buf.length >= 2) {
      const op = buf[0] & 0x0f;
      const masked = buf[1] & 0x80;
      let len = buf[1] & 0x7f;
      let off = 2;
      if (len === 126) { if (buf.length < 4) return; len = buf.readUInt16BE(2); off = 4; }
      else if (len === 127) { if (buf.length < 10) return; len = Number(buf.readBigUInt64BE(2)); off = 10; }
      if (len > 2 * 1024 * 1024) { socket.destroy(); return; }
      const maskAt = off;
      if (masked) off += 4;
      if (buf.length < off + len) return;
      let payload = Buffer.from(buf.subarray(off, off + len));
      if (masked) for (let i = 0; i < payload.length; i++) payload[i] ^= buf[maskAt + (i & 3)];
      buf = buf.subarray(off + len);

      if (op === 8) { socket.end(wsFrame(8, Buffer.alloc(0))); return; }
      if (op === 9) { socket.write(wsFrame(10, payload)); continue; }
      if (op === 1) {
        let msg;
        try { msg = JSON.parse(payload.toString('utf8')); } catch { continue; }
        try { handleMessage(client, msg); } catch (e) { console.error('Lỗi xử lý:', e.message); }
      }
    }
  });
  const bye = () => {
    if (!clients.delete(client)) return;
    console.log(`  ← ${client.name} đã ngắt kết nối.`);
    broadcastPeers();
  };
  socket.on('close', bye);
  socket.on('error', bye);
}

// ---------- Xử lý lệnh từ điện thoại ----------
const BUTTONS = ['left', 'right', 'middle'];
const ACTIONS = ['click', 'dbl', 'down', 'up'];

function handleMessage(client, m) {
  switch (m.t) {
    case 'move': cmd('move', int(m.dx, 3000), int(m.dy, 3000)); break;
    case 'btn':
      if (BUTTONS.includes(m.b) && ACTIONS.includes(m.a)) cmd('btn', m.b, m.a);
      break;
    case 'scroll': cmd('scroll', int(m.dy, 6000), int(m.dx, 6000)); break;
    case 'keys': {
      const vks = (Array.isArray(m.vks) ? m.vks : []).map(Number).filter(v => Number.isInteger(v) && v > 0 && v < 255).slice(0, 5);
      if (vks.length) cmd('keys', vks.join(','));
      break;
    }
    case 'text':
      if (typeof m.s === 'string' && m.s.length <= 20000) cmd('text', b64(m.s));
      break;
    case 'clip_set':
      if (typeof m.s === 'string' && m.s.length <= 500000) {
        cmd('clipset', b64(m.s));
        client.send({ t: 'toast', s: 'Đã chép vào clipboard máy tính' });
      }
      break;
    case 'clip_get':
      clipGet().then(s => client.send({ t: 'clip', s }));
      break;
    case 'open':
      if (typeof m.url === 'string' && /^https?:\/\/\S+$/i.test(m.url) && m.url.length < 4000) {
        cmd('open', b64(m.url));
        client.send({ t: 'toast', s: 'Đã mở link trên máy tính' });
      } else client.send({ t: 'toast', s: 'Link phải bắt đầu bằng http:// hoặc https://' });
      break;
    case 'sys':
      if (m.a === 'lock') { cmd('lock'); client.send({ t: 'toast', s: 'Đã khoá máy tính' }); }
      else if (m.a === 'shutdown') {
        spawn('shutdown', ['/s', '/t', '60'], { windowsHide: true });
        broadcast({ t: 'toast', s: 'Máy tính sẽ tắt sau 60 giây' });
      } else if (m.a === 'cancel') {
        spawn('shutdown', ['/a'], { windowsHide: true });
        broadcast({ t: 'toast', s: 'Đã huỷ lệnh tắt máy' });
      }
      break;
    case 'chat':
      if (typeof m.s === 'string' && m.s.trim() && m.s.length <= 5000) {
        broadcast({ t: 'chat', s: m.s, from: client.name, time: Date.now() });
        console.log(`  💬 ${client.name}: ${m.s}`);
      }
      break;
  }
}

// ---------- Nhận file từ điện thoại ----------
function safeName(name) {
  let n = path.basename(String(name || 'file')).replace(/[<>:"/\\|?*\x00-\x1f]/g, '_').replace(/^[.\s]+|[.\s]+$/g, '').slice(0, 150);
  if (!n) n = 'file';
  if (/^(con|prn|aux|nul|com\d|lpt\d)(\.|$)/i.test(n)) n = '_' + n;
  return n;
}
function uniquePath(dir, name) {
  const ext = path.extname(name);
  const base = name.slice(0, name.length - ext.length);
  let p = path.join(dir, name);
  for (let i = 1; fs.existsSync(p); i++) p = path.join(dir, `${base} (${i})${ext}`);
  return p;
}

function lanUrls() {
  const out = [];
  for (const [ifname, addrs] of Object.entries(os.networkInterfaces())) {
    for (const a of addrs || []) {
      if (a.family === 'IPv4' && !a.internal && !a.address.startsWith('169.254.')) {
        out.push({ ifname, url: `http://${a.address}:${PORT}/?pin=${PIN}` });
      }
    }
  }
  // Ưu tiên mạng Wi-Fi / LAN thường gặp
  const score = u => (/Wi-?Fi|WLAN|Wireless/i.test(u.ifname) ? 0 : /vEthernet|VMware|VirtualBox|Hyper-V|WSL|Loopback/i.test(u.ifname) ? 2 : 1);
  return out.sort((a, b) => score(a) - score(b));
}

// ---------- HTTP server ----------
const INDEX = path.join(ROOT, 'public', 'index.html');

const server = http.createServer((req, res) => {
  const url = new URL(req.url, 'http://x');
  const ip = req.socket.remoteAddress;
  const json = (code, obj) => { res.writeHead(code, { 'Content-Type': 'application/json; charset=utf-8' }); res.end(JSON.stringify(obj)); };

  if (req.method === 'GET' && (url.pathname === '/' || url.pathname === '/index.html')) {
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-cache' });
    fs.createReadStream(INDEX).pipe(res);
    return;
  }
  if (req.method === 'GET' && url.pathname === '/api/check') {
    return pinOk(ip, req.headers['x-pin']) ? json(200, { ok: true }) : json(401, { ok: false });
  }
  if (req.method === 'GET' && url.pathname === '/api/info') {
    // Chỉ máy tính (localhost) mới xem được PIN và link cho điện thoại
    if (!isLocal(ip)) return json(403, { ok: false });
    return json(200, { ok: true, pin: PIN, host: os.hostname(), urls: lanUrls().map(u => u.url) });
  }
  if (req.method === 'POST' && url.pathname === '/upload') {
    if (!pinOk(ip, req.headers['x-pin'])) return json(401, { ok: false });
    fs.mkdirSync(UPLOAD_DIR, { recursive: true });
    const target = uniquePath(UPLOAD_DIR, safeName(url.searchParams.get('name')));
    const out = fs.createWriteStream(target, { flags: 'wx' });
    let failed = false;
    const fail = () => { if (failed) return; failed = true; out.destroy(); fs.unlink(target, () => {}); };
    req.on('aborted', fail);
    out.on('error', e => { fail(); json(500, { ok: false, error: e.message }); });
    out.on('finish', () => {
      if (failed) return;
      const name = path.basename(target);
      console.log(`  📁 Đã nhận file: ${target}`);
      broadcast({ t: 'toast', s: `Máy tính đã nhận: ${name}` });
      json(200, { ok: true, name });
    });
    req.pipe(out);
    return;
  }
  res.writeHead(404); res.end('Not found');
});

server.on('upgrade', handleUpgrade);
server.on('error', e => {
  if (e.code === 'EADDRINUSE') console.error(`Cổng ${PORT} đang được dùng. Có thể PhoneLink đang chạy ở cửa sổ khác.`);
  else console.error(e);
  process.exit(1);
});

server.listen(PORT, '0.0.0.0', () => {
  startHelper();
  console.log('\n  ===== PhoneLink đang chạy =====\n');
  console.log(`  Mã PIN: ${PIN}\n`);
  console.log('  Trên điện thoại (cùng mạng Wi-Fi với máy tính), mở trình duyệt và vào:');
  const urls = lanUrls();
  if (!urls.length) console.log('    (Không tìm thấy mạng LAN — hãy kết nối Wi-Fi)');
  for (const u of urls) console.log(`    ${u.url}    [${u.ifname}]`);
  console.log(`\n  Trên máy tính: http://localhost:${PORT}  (hiện link + nhắn tin)`);
  console.log(`  File nhận được lưu ở: ${UPLOAD_DIR}`);
  console.log('  Nhấn Ctrl+C để dừng.\n');
});

process.on('SIGINT', () => { if (helper) helper.kill(); process.exit(0); });
