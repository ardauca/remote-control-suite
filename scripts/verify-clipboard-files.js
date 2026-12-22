// Wave 3 Automated Verification: Clipboard Sync & File Transfer API
// Usage: AUTH_TOKEN=test_benchmark_token_2026 node scripts/verify-clipboard-files.js

const fs = require('fs');
const path = require('path');

const BASE_URL = process.env.BASE_URL || 'http://localhost:52520';
const WS_URL = process.env.WS_URL || 'ws://localhost:52520/ws';
const AUTH_TOKEN = process.env.AUTH_TOKEN || 'test_benchmark_token_2026';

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

function sendEnvelope(ws, action, payload = {}) {
  ws.send(JSON.stringify({
    version: 1,
    id: crypto.randomUUID(),
    type: 'command',
    action,
    payload,
    timestamp: Date.now()
  }));
}

function connectAuthenticated() {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(WS_URL);
    const timer = setTimeout(() => {
      ws.close();
      reject(new Error('WebSocket connect/auth timeout'));
    }, 5000);

    ws.onmessage = (event) => {
      if (typeof event.data !== 'string') return;
      const msg = JSON.parse(event.data);
      if (msg.action === 'system.hello') {
        sendEnvelope(ws, 'auth.login', { token: AUTH_TOKEN });
      } else if (msg.action === 'auth.result') {
        clearTimeout(timer);
        if (msg.payload?.authenticated) resolve(ws);
        else {
          ws.close();
          reject(new Error('Auth failed'));
        }
      }
    };
    ws.onerror = (err) => {
      clearTimeout(timer);
      reject(err);
    };
  });
}

function waitForAction(ws, action, predicate = () => true, timeoutMs = 4000) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      ws.removeEventListener('message', onMsg);
      reject(new Error(`Timed out waiting for ${action}`));
    }, timeoutMs);

    const onMsg = (event) => {
      if (typeof event.data !== 'string') return;
      const msg = JSON.parse(event.data);
      if (msg.action === action && predicate(msg)) {
        clearTimeout(timer);
        ws.removeEventListener('message', onMsg);
        resolve(msg);
      }
    };
    ws.addEventListener('message', onMsg);
  });
}

async function run() {
  console.log('==========================================================');
  console.log('  Wave 3 Verification: Clipboard Sync & File Transfer API');
  console.log('==========================================================\n');

  // --- Test 1: Clipboard Sync (get / set without paste, restore original) ---
  console.log('[Test 1] WebSocket clipboard.get / clipboard.set');
  let ws;
  let originalClipboard = '';
  try {
    ws = await connectAuthenticated();

    const initialP = waitForAction(ws, 'clipboard.state');
    sendEnvelope(ws, 'clipboard.get');
    const initial = await initialP;
    originalClipboard = typeof initial.payload?.text === 'string' ? initial.payload.text : '';
    assert(typeof initial.payload?.text === 'string', 'clipboard.get returns clipboard.state with string text');

    const marker = `remote_suite_clip_verify_${Date.now()}`;
    const setP = waitForAction(ws, 'clipboard.state', (m) => m.payload?.text === marker);
    sendEnvelope(ws, 'clipboard.set', { text: marker, paste: false });
    const setRes = await setP;
    assert(setRes.payload?.text === marker, 'clipboard.set (paste:false) updates clipboard and broadcasts state');

    const verifyP = waitForAction(ws, 'clipboard.state', (m) => m.payload?.text === marker);
    sendEnvelope(ws, 'clipboard.get');
    const verifyRes = await verifyP;
    assert(verifyRes.payload?.text === marker, 'Subsequent clipboard.get reads back updated text');
  } finally {
    if (ws && ws.readyState === WebSocket.OPEN) {
      // Restore user's original clipboard text safely
      sendEnvelope(ws, 'clipboard.set', { text: originalClipboard, paste: false });
      await new Promise((r) => setTimeout(r, 150));
      ws.close();
    }
  }

  // --- Test 2: File Transfer Auth ---
  console.log('\n[Test 2] /api/files/roots auth enforcement');
  const unauthRoots = await fetch(`${BASE_URL}/api/files/roots`);
  assert(unauthRoots.status === 401, 'Unauthenticated GET /api/files/roots returns 401', `status=${unauthRoots.status}`);

  const authHeaders = { Authorization: `Bearer ${AUTH_TOKEN}` };
  const rootsRes = await fetch(`${BASE_URL}/api/files/roots`, { headers: authHeaders });
  assert(rootsRes.status === 200, 'Authenticated GET /api/files/roots returns 200', `status=${rootsRes.status}`);
  const rootsBody = await rootsRes.json();
  assert(Array.isArray(rootsBody.roots) && rootsBody.roots.length > 0, 'roots list is non-empty', `count=${rootsBody.roots?.length}`);
  assert(typeof rootsBody.uploadDir === 'string' && rootsBody.uploadDir.length > 0, 'uploadDir returned', rootsBody.uploadDir);

  // --- Test 3: List valid root ---
  const targetRoot = rootsBody.roots.find((r) => r.id === 'downloads') || rootsBody.roots[0];
  console.log(`\n[Test 3] GET /api/files/list on root="${targetRoot.id}"`);
  const listRes = await fetch(`${BASE_URL}/api/files/list?root=${encodeURIComponent(targetRoot.id)}&subPath=`, { headers: authHeaders });
  assert(listRes.status === 200, 'Valid root listing returns 200', `status=${listRes.status}`);
  const listBody = await listRes.json();
  assert(Array.isArray(listBody.entries), 'Listing response contains entries array', `entries=${listBody.entries?.length}`);

  // --- Test 4: Path traversal rejection ---
  console.log('\n[Test 4] Path traversal & escape protection');
  const trav1 = await fetch(`${BASE_URL}/api/files/list?root=${encodeURIComponent(targetRoot.id)}&subPath=${encodeURIComponent('../')}`, { headers: authHeaders });
  assert(trav1.status === 400 || trav1.status === 403, 'List rejects "../" traversal', `status=${trav1.status}`);

  const trav2 = await fetch(`${BASE_URL}/api/files/list?root=${encodeURIComponent(targetRoot.id)}&subPath=${encodeURIComponent('..\\..\\Windows')}`, { headers: authHeaders });
  assert(trav2.status === 400 || trav2.status === 403, 'List rejects "..\\..\\Windows" traversal', `status=${trav2.status}`);

  const trav3 = await fetch(`${BASE_URL}/api/files/download?root=${encodeURIComponent(targetRoot.id)}&subPath=${encodeURIComponent('..\\..\\Windows\\System32\\drivers\\etc\\hosts')}`, { headers: authHeaders });
  assert(trav3.status === 400 || trav3.status === 403, 'Download rejects system file traversal', `status=${trav3.status}`);

  // --- Test 5: Upload + Download roundtrip + cleanup ---
  console.log('\n[Test 5] POST /api/files/upload & GET /api/files/download roundtrip');
  const fileName = `verify_remote_suite_${Date.now()}.txt`;
  const expectedContent = `RemoteControlSuite Wave3 upload test\nTimestamp=${new Date().toISOString()}\nMerhaba Dünya!\n`;
  let uploadedPathOnDisk = null;

  try {
    const form = new FormData();
    form.append('file', new Blob([expectedContent], { type: 'text/plain' }), fileName);

    const uploadRes = await fetch(`${BASE_URL}/api/files/upload`, {
      method: 'POST',
      headers: authHeaders,
      body: form
    });
    assert(uploadRes.status === 200, 'Multipart upload returns 200', `status=${uploadRes.status}`);
    const uploadBody = await uploadRes.json();
    const uploaded = uploadBody.uploaded?.[0];
    assert(Boolean(uploaded && uploaded.name && uploaded.relPath), 'Upload response includes name & relPath', JSON.stringify(uploaded));

    if (uploaded) {
      uploadedPathOnDisk = path.join(rootsBody.uploadDir, uploaded.name);
      const dlBearer = await fetch(
        `${BASE_URL}/api/files/download?root=downloads&subPath=${encodeURIComponent(uploaded.relPath)}`,
        { headers: authHeaders }
      );
      assert(dlBearer.status === 200, 'Download with Bearer token returns 200', `status=${dlBearer.status}`);
      const dlText = await dlBearer.text();
      assert(dlText === expectedContent, 'Downloaded content matches uploaded content byte-for-byte');

      const dlQuery = await fetch(
        `${BASE_URL}/api/files/download?root=downloads&subPath=${encodeURIComponent(uploaded.relPath)}&token=${encodeURIComponent(AUTH_TOKEN)}`
      );
      assert(dlQuery.status === 200, 'Download with ?token= query param returns 200', `status=${dlQuery.status}`);
    }
  } finally {
    if (uploadedPathOnDisk && fs.existsSync(uploadedPathOnDisk)) {
      fs.unlinkSync(uploadedPathOnDisk);
      console.log(`  • Cleaned up temp uploaded file: ${uploadedPathOnDisk}`);
    }
  }

  console.log('\n==========================================================');
  console.log(`  Clipboard & Files Verification Complete: ${passed}/${passed + failed} Passed`);
  console.log('==========================================================\n');

  process.exit(failed > 0 ? 1 : 0);
}

run().catch((err) => {
  console.error('❌ Fatal error in verify-clipboard-files:', err);
  process.exit(1);
});
