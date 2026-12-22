// Wave 2 Automated Verification: mDNS Responder, /api/health Metadata & Tailscale/LAN CORS
// Usage: node scripts/verify-mdns.js

const dgram = require('dgram');

const BASE_URL = process.env.BASE_URL || 'http://localhost:52520';
let passed = 0;
let failed = 0;

function assert(condition, label, detail = '') {
  if (condition) {
    console.log(`  ✔ PASS: ${label}${detail ? ` (${detail})` : ''}`);
    passed++;
  } else {
    console.error(`  ✖ FAIL: ${label}${detail ? ` (${detail})` : ''}`);
    failed++;
  }
}

function encodeDnsName(hostname) {
  const labels = hostname.replace(/\.$/, '').split('.');
  const parts = [];
  for (const label of labels) {
    const buf = Buffer.from(label, 'utf8');
    parts.push(Buffer.from([buf.length]), buf);
  }
  parts.push(Buffer.from([0]));
  return Buffer.concat(parts);
}

function buildMdnsQuery(hostname, unicastResponse = true) {
  const header = Buffer.alloc(12);
  header.writeUInt16BE(0x1234, 0); // ID
  header.writeUInt16BE(0x0000, 2); // Flags: standard query
  header.writeUInt16BE(1, 4);      // QDCOUNT = 1
  const qname = encodeDnsName(hostname);
  const questionTail = Buffer.alloc(4);
  questionTail.writeUInt16BE(1, 0); // QTYPE = A
  questionTail.writeUInt16BE(unicastResponse ? 0x8001 : 0x0001, 2); // QCLASS = IN (+QU)
  return Buffer.concat([header, qname, questionTail]);
}

function readDnsName(msg, offset) {
  const labels = [];
  let pos = offset;
  let jumped = false;
  let endOffset = offset;
  let safety = 0;

  while (pos < msg.length && safety++ < 64) {
    const len = msg[pos];
    if (len === 0) {
      if (!jumped) endOffset = pos + 1;
      break;
    }
    if ((len & 0xc0) === 0xc0) {
      if (pos + 1 >= msg.length) break;
      const ptr = ((len & 0x3f) << 8) | msg[pos + 1];
      if (!jumped) endOffset = pos + 2;
      pos = ptr;
      jumped = true;
      continue;
    }
    labels.push(msg.toString('utf8', pos + 1, pos + 1 + len));
    pos += 1 + len;
  }

  return { name: labels.join('.').toLowerCase(), nextOffset: endOffset };
}

function parseARecords(msg) {
  if (msg.length < 12) return [];
  const qr = (msg.readUInt16BE(2) & 0x8000) !== 0;
  if (!qr) return [];
  const qdCount = msg.readUInt16BE(4);
  const anCount = msg.readUInt16BE(6);
  let offset = 12;

  for (let i = 0; i < qdCount; i++) {
    const q = readDnsName(msg, offset);
    offset = q.nextOffset + 4;
    if (offset > msg.length) return [];
  }

  const records = [];
  for (let i = 0; i < anCount; i++) {
    if (offset >= msg.length) break;
    const ans = readDnsName(msg, offset);
    offset = ans.nextOffset;
    if (offset + 10 > msg.length) break;
    const type = msg.readUInt16BE(offset);
    const rdLength = msg.readUInt16BE(offset + 8);
    offset += 10;
    if (offset + rdLength > msg.length) break;
    if (type === 1 && rdLength === 4) {
      const ip = `${msg[offset]}.${msg[offset + 1]}.${msg[offset + 2]}.${msg[offset + 3]}`;
      records.push({ name: ans.name, ip });
    }
    offset += rdLength;
  }
  return records;
}

function queryMdns(hostname, targetIp, timeoutMs = 2500) {
  return new Promise((resolve) => {
    const sock = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    let done = false;
    const finish = (result) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      try { sock.close(); } catch {}
      resolve(result);
    };

    const timer = setTimeout(() => finish({ records: [], timedOut: true }), timeoutMs);

    sock.on('error', (err) => finish({ records: [], error: err.message }));
    sock.on('message', (msg, rinfo) => {
      const records = parseARecords(msg).filter((r) => r.name === hostname.toLowerCase());
      if (records.length > 0) {
        finish({ records, from: `${rinfo.address}:${rinfo.port}` });
      }
    });

    sock.bind(0, () => {
      const packet = buildMdnsQuery(hostname, true);
      sock.send(packet, 5353, targetIp, (err) => {
        if (err) finish({ records: [], error: err.message });
      });
    });
  });
}

async function checkCors(origin) {
  const res = await fetch(`${BASE_URL}/api/health`, {
    method: 'GET',
    headers: { Origin: origin }
  });
  return res.headers.get('access-control-allow-origin');
}

async function run() {
  console.log('==========================================================');
  console.log('  mDNS, Health Metadata & Tailscale/LAN CORS Verification');
  console.log('==========================================================\n');

  // --- Test 1: /api/health metadata ---
  console.log('[Test 1] /api/health metadata fields');
  const healthRes = await fetch(`${BASE_URL}/api/health`);
  assert(healthRes.status === 200, '/api/health returns HTTP 200');
  const health = await healthRes.json();

  assert(typeof health.mdnsHost === 'string' && health.mdnsHost.endsWith('.local'), 'mdnsHost is a .local domain', health.mdnsHost);
  assert(typeof health.permanentUrl === 'string' && health.permanentUrl.includes(health.mdnsHost), 'permanentUrl references mdnsHost', health.permanentUrl);
  assert(Array.isArray(health.localIps) && health.localIps.length > 0, 'localIps is a non-empty array', JSON.stringify(health.localIps));
  assert(Object.prototype.hasOwnProperty.call(health, 'macAddress'), 'macAddress property exists', String(health.macAddress));
  if (health.macAddress !== null) {
    assert(/^[0-9A-F]{2}(:[0-9A-F]{2}){5}$/i.test(health.macAddress), 'macAddress matches AA:BB:CC:DD:EE:FF format', health.macAddress);
  }
  assert(Object.prototype.hasOwnProperty.call(health, 'remoteUrl'), 'remoteUrl property exists', String(health.remoteUrl));
  assert(Object.prototype.hasOwnProperty.call(health, 'tailscaleIp'), 'tailscaleIp property exists', String(health.tailscaleIp));
  assert(Object.prototype.hasOwnProperty.call(health, 'tailscaleDns'), 'tailscaleDns property exists', String(health.tailscaleDns));
  assert(typeof health.language === 'string' && health.language.length > 0, 'language property present', health.language);

  // --- Test 2: UDP mDNS A-record response ---
  console.log(`\n[Test 2] UDP mDNS A-record query for ${health.mdnsHost}`);
  let mdnsRes = await queryMdns(health.mdnsHost, health.localIps[0]);
  if (mdnsRes.records.length === 0) {
    mdnsRes = await queryMdns(health.mdnsHost, '224.0.0.251');
  }
  if (mdnsRes.records.length === 0) {
    mdnsRes = await queryMdns(health.mdnsHost, '127.0.0.1');
  }
  assert(mdnsRes.records.length > 0, `mDNS responder answered A record for ${health.mdnsHost}`, JSON.stringify(mdnsRes));
  if (mdnsRes.records.length > 0) {
    const matchedIp = mdnsRes.records.some((r) => health.localIps.includes(r.ip));
    assert(matchedIp, 'mDNS A record matches a reported localIp', `records=${JSON.stringify(mdnsRes.records)}`);
  }

  // --- Test 3: CORS allowlist & Tailscale support ---
  console.log('\n[Test 3] CORS origins (local, .local, Tailscale .ts.net, 100.64/10, evil)');
  const allowedOrigins = [
    `http://localhost:${health.port || 52520}`,
    `http://${health.mdnsHost}:${health.port || 52520}`,
    'https://test.ts.net',
    'http://100.64.1.2:52520'
  ];
  for (const origin of allowedOrigins) {
    const acao = await checkCors(origin);
    assert(acao === origin, `CORS allows ${origin}`, `ACAO=${acao}`);
  }

  const evilOrigin = 'https://evil.example.com';
  const evilAcao = await checkCors(evilOrigin);
  assert(!evilAcao || evilAcao !== evilOrigin, `CORS rejects ${evilOrigin}`, `ACAO=${evilAcao}`);

  console.log('\n==========================================================');
  console.log(`  mDNS & CORS Verification Complete: ${passed}/${passed + failed} Passed`);
  console.log('==========================================================\n');

  process.exit(failed > 0 ? 1 : 0);
}

run().catch((err) => {
  console.error('❌ Fatal error in verify-mdns:', err);
  process.exit(1);
});
