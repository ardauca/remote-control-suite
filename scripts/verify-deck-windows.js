// Wave 3 Automated Verification: Stream Deck, Window Switcher & System Telemetry
// Usage: AUTH_TOKEN=test_benchmark_token_2026 node scripts/verify-deck-windows.js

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

function waitForAction(ws, action, predicate = () => true, timeoutMs = 5000) {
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
  console.log('  Wave 3 Verification: Stream Deck, Windows & Telemetry');
  console.log('==========================================================\n');

  const ws = await connectAuthenticated();
  let originalDeckItems = null;

  try {
    // --- Test 1: Stream Deck get / save / restore ---
    console.log('[Test 1] deck.get & deck.save (roundtrip + restore)');
    const getP = waitForAction(ws, 'deck.state');
    sendEnvelope(ws, 'deck.get');
    const getRes = await getP;
    assert(Array.isArray(getRes.payload?.items) && getRes.payload.items.length > 0, 'deck.get returns non-empty items array', `count=${getRes.payload?.items?.length}`);
    originalDeckItems = getRes.payload.items;

    const testId = `verify_tile_${Date.now()}`;
    const testItem = {
      id: testId,
      title: 'Verify Tile',
      icon: 'zap',
      color: '#38bdf8',
      type: 'url',
      target: 'https://example.com'
    };

    const saveP = waitForAction(ws, 'deck.state', (m) => Array.isArray(m.payload?.items) && m.payload.items.some((i) => i.id === testId));
    sendEnvelope(ws, 'deck.save', { items: [...originalDeckItems, testItem] });
    const saveRes = await saveP;
    assert(saveRes.payload.items.length === originalDeckItems.length + 1, 'deck.save persisted new tile', `count=${saveRes.payload.items.length}`);

    const restoreP = waitForAction(ws, 'deck.state', (m) => Array.isArray(m.payload?.items) && !m.payload.items.some((i) => i.id === testId));
    sendEnvelope(ws, 'deck.save', { items: originalDeckItems });
    const restoreRes = await restoreP;
    assert(restoreRes.payload.items.length === originalDeckItems.length, 'deck.save restored original deck', `count=${restoreRes.payload.items.length}`);
    originalDeckItems = null;

    // --- Test 2: Window Switcher ---
    console.log('\n[Test 2] windows.list');
    const winP = waitForAction(ws, 'windows.state');
    sendEnvelope(ws, 'windows.list');
    const winRes = await winP;
    const windows = winRes.payload?.windows;
    assert(Array.isArray(windows), 'windows.list returns windows array', `count=${windows?.length}`);
    if (Array.isArray(windows) && windows.length > 0) {
      const sample = windows[0];
      const validSchema =
        typeof sample.hwnd === 'string' &&
        typeof sample.pid === 'number' &&
        typeof sample.title === 'string' &&
        typeof sample.processName === 'string' &&
        typeof sample.isMinimized === 'boolean' &&
        typeof sample.isMaximized === 'boolean' &&
        typeof sample.isForeground === 'boolean';
      assert(validSchema, 'Window item matches schema', `${sample.processName}: ${sample.title.slice(0, 40)}`);
    } else {
      assert(true, 'windows.list returned valid empty array (headless/no titled windows)');
    }

    // --- Test 3: System Telemetry & Brightness ---
    console.log('\n[Test 3] telemetry.request');
    const telP = waitForAction(ws, 'telemetry.state', () => true, 7000);
    sendEnvelope(ws, 'telemetry.request');
    const telRes = await telP;
    const t = telRes.payload || {};

    assert(typeof t.cpuPercent === 'number' && t.cpuPercent >= 0 && t.cpuPercent <= 100, 'cpuPercent in [0, 100]', String(t.cpuPercent));
    assert(typeof t.ramTotalGb === 'number' && t.ramTotalGb > 0, 'ramTotalGb > 0', String(t.ramTotalGb));
    assert(typeof t.ramUsedGb === 'number' && t.ramUsedGb >= 0, 'ramUsedGb >= 0', String(t.ramUsedGb));
    assert(Array.isArray(t.disks) && t.disks.length > 0, 'disks array non-empty', `count=${t.disks?.length}`);
    assert(typeof t.uptimeSeconds === 'number' && t.uptimeSeconds >= 0, 'uptimeSeconds >= 0', String(t.uptimeSeconds));
    assert(typeof t.brightnessSupported === 'boolean', 'brightnessSupported is boolean', `${t.brightnessSupported} (level=${t.brightness})`);
  } finally {
    if (originalDeckItems && ws.readyState === WebSocket.OPEN) {
      sendEnvelope(ws, 'deck.save', { items: originalDeckItems });
      await new Promise((r) => setTimeout(r, 150));
    }
    ws.close();
  }

  console.log('\n==========================================================');
  console.log(`  Deck, Windows & Telemetry Verification Complete: ${passed}/${passed + failed} Passed`);
  console.log('==========================================================\n');

  process.exit(failed > 0 ? 1 : 0);
}

run().catch((err) => {
  console.error('❌ Fatal error in verify-deck-windows:', err);
  process.exit(1);
});
