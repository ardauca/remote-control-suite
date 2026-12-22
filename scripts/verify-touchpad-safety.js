// Wave 1 (Faz 0) Touchpad, Scroll, Input Safety & Non-Blocking Touch Verification Script
// Usage: AUTH_TOKEN=test_benchmark_token_2026 node scripts/verify-touchpad-safety.js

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
    const messages = [];
    const timer = setTimeout(() => {
      ws.close();
      reject(new Error('WebSocket connect/auth timeout'));
    }, 5000);

    ws.onmessage = (event) => {
      if (typeof event.data !== 'string') return;
      const msg = JSON.parse(event.data);
      messages.push(msg);

      if (msg.action === 'system.hello') {
        sendEnvelope(ws, 'auth.login', { token: AUTH_TOKEN });
      } else if (msg.action === 'auth.result') {
        clearTimeout(timer);
        if (msg.payload?.authenticated) {
          resolve({ ws, messages });
        } else {
          ws.close();
          reject(new Error('Authentication failed — start test agent with matching Agent__AuthToken'));
        }
      }
    };

    ws.onerror = (err) => {
      clearTimeout(timer);
      reject(err);
    };
  });
}

function waitForAction(messages, ws, action, predicate = () => true, timeoutMs = 2000) {
  return new Promise((resolve, reject) => {
    const startIdx = messages.length;
    const check = (msg) => msg.action === action && predicate(msg);

    for (let i = startIdx; i < messages.length; i++) {
      if (check(messages[i])) return resolve(messages[i]);
    }

    const timer = setTimeout(() => {
      ws.removeEventListener('message', onMsg);
      reject(new Error(`Timed out waiting for ${action} (${timeoutMs}ms)`));
    }, timeoutMs);

    const onMsg = (event) => {
      if (typeof event.data !== 'string') return;
      const msg = JSON.parse(event.data);
      if (check(msg)) {
        clearTimeout(timer);
        ws.removeEventListener('message', onMsg);
        resolve(msg);
      }
    };

    ws.addEventListener('message', onMsg);
  });
}

function sleep(ms) {
  return new Promise((r) => setTimeout(r, ms));
}

async function run() {
  console.log('==========================================================');
  console.log('  Touchpad Safety, Scroll & Non-Blocking Touch Verify');
  console.log('==========================================================\n');

  // --- Test 1: Fine/precise and legacy mouse.scroll payloads ---
  console.log('[Test 1] Fine/precise & legacy mouse.scroll handling');
  {
    const { ws, messages } = await connectAuthenticated();
    const errStart = messages.filter((m) => m.action === 'system.error').length;

    sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: -30, precise: true });
    sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: 30, precise: true });
    sendEnvelope(ws, 'mouse.scroll', { dx: 20, dy: 0, precise: true });
    sendEnvelope(ws, 'mouse.scroll', { dx: -20, dy: 0, precise: true });
    sendEnvelope(ws, 'mouse.scroll', { dx: 9999, dy: -9999, precise: true }); // server clamps to ±1200
    sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: 0, precise: false });
    sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: 0 }); // omitted precise defaults false
    await sleep(250);

    const newErrors = messages.slice(errStart).filter((m) => m.action === 'system.error');
    assert(ws.readyState === WebSocket.OPEN, 'Socket remains open after precise, clamped & legacy scroll commands');
    assert(newErrors.length === 0, 'No system.error returned for valid/clamped scroll payloads', `errors=${newErrors.length}`);
    ws.close();
  }

  // --- Test 2: Non-blocking screen.touch latency (< 150ms for next ping) ---
  console.log('\n[Test 2] Non-blocking screen.touch + monitorIndex fallback');
  {
    const { ws, messages } = await connectAuthenticated();
    const errStart = messages.filter((m) => m.action === 'system.error').length;

    // Warm up connection once
    const warmStart = Date.now();
    const warmPongPromise = waitForAction(messages, ws, 'system.pong', (m) => m.payload?.clientTime === warmStart, 1500);
    sendEnvelope(ws, 'system.ping', { clientTime: warmStart });
    await warmPongPromise;

    // Out-of-range monitorIndex with move should safely fall back to screens[0]
    sendEnvelope(ws, 'screen.touch', { normX: 0.5, normY: 0.0, type: 'move', button: 'left', monitorIndex: 99 });

    // Click triggers background 4x100ms FocusedTextInputDetector polling loop — MUST NOT block next ping!
    const focusPromise = waitForAction(messages, ws, 'screen.textInputFocus', () => true, 2000).catch(() => null);
    const pingMarker = Date.now();
    const t0 = performance.now();
    const pongPromise = waitForAction(messages, ws, 'system.pong', (m) => m.payload?.clientTime === pingMarker, 1500);
    sendEnvelope(ws, 'screen.touch', { normX: 0.5, normY: 0.0, type: 'click', button: 'left', monitorIndex: 0 });
    sendEnvelope(ws, 'system.ping', { clientTime: pingMarker });
    await pongPromise;
    const elapsedMs = performance.now() - t0;

    assert(elapsedMs < 150, 'Ping after screen.touch click completed in < 150ms (non-blocking receive loop)', `${elapsedMs.toFixed(1)}ms`);

    const focusMsg = await focusPromise;
    assert(focusMsg !== null && typeof focusMsg.payload?.focused === 'boolean', 'Background screen.textInputFocus event arrived asynchronously');

    const newErrors = messages.slice(errStart).filter((m) => m.action === 'system.error');
    assert(newErrors.length === 0, 'No system.error during screen.touch tests', `errors=${newErrors.length}`);
    ws.close();
  }

  // --- Test 3: mouse.down / mouse.up idempotency & disconnect auto-release ---
  console.log('\n[Test 3] mouse.down / mouse.up safety & disconnect cleanup');
  {
    const { ws, messages } = await connectAuthenticated();
    const errStart = messages.filter((m) => m.action === 'system.error').length;

    // Use middle-free non-destructive sequence? Move to (0.5, 0.0) first is already there; test idempotent down/up.
    sendEnvelope(ws, 'mouse.down', { button: 'left' });
    sendEnvelope(ws, 'mouse.down', { button: 'left' }); // duplicate press must be ignored safely
    await sleep(30);
    sendEnvelope(ws, 'mouse.up', { button: 'left' });
    sendEnvelope(ws, 'mouse.up', { button: 'left' }); // duplicate release must not error/phantom
    await sleep(100);

    const newErrors = messages.slice(errStart).filter((m) => m.action === 'system.error');
    assert(ws.readyState === WebSocket.OPEN && newErrors.length === 0, 'Duplicate mouse.down / mouse.up handled cleanly with no errors');
    ws.close();

    // Disconnect while holding mouse button — server must release cleanly without crashing
    const holder = await connectAuthenticated();
    sendEnvelope(holder.ws, 'mouse.down', { button: 'left' });
    await sleep(40);
    holder.ws.close();
    await sleep(180);

    const check = await connectAuthenticated();
    const marker = Date.now();
    const pongP = waitForAction(check.messages, check.ws, 'system.pong', (m) => m.payload?.clientTime === marker, 1500);
    sendEnvelope(check.ws, 'system.ping', { clientTime: marker });
    await pongP;
    assert(check.ws.readyState === WebSocket.OPEN, 'Server healthy and responsive after client disconnect mid-hold');
    check.ws.close();
  }

  // --- Test 4: Dedicated Tier 1b scroll rate-limit bucket (120/sec) ---
  console.log('\n[Test 4] Dedicated Tier 1b scroll rate-limit bucket isolation');
  {
    const { ws, messages } = await connectAuthenticated();
    const startIdx = messages.length;

    // Burst 150 zero-delta scrolls (no desktop side effects, still consumes _scrollBucket capacity 120)
    for (let i = 0; i < 150; i++) {
      sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: 0, precise: true });
    }

    // Immediately fire input-bucket actions (non-destructive mouse.up & keyboard.keyUp)
    // If scroll shared _inputEventBucket (capacity 60), these would be RATE_LIMITED!
    sendEnvelope(ws, 'mouse.up', { button: 'left' });
    sendEnvelope(ws, 'keyboard.keyUp', { key: 'shift' });

    await sleep(400);

    const burstMessages = messages.slice(startIdx);
    const scrollLimited = burstMessages.filter(
      (m) => m.action === 'system.error' &&
        m.payload?.code === 'RATE_LIMITED' &&
        m.payload?.originalAction === 'mouse.scroll'
    );
    const inputLimited = burstMessages.filter(
      (m) => m.action === 'system.error' &&
        m.payload?.code === 'RATE_LIMITED' &&
        (m.payload?.originalAction === 'mouse.up' || m.payload?.originalAction === 'keyboard.keyUp')
    );

    assert(scrollLimited.length > 0, 'Scroll burst triggered dedicated Tier 1b RATE_LIMITED responses', `count=${scrollLimited.length}, msg=${scrollLimited[0]?.payload?.message || 'none'}`);
    assert(
      scrollLimited.length > 0 && /scroll rate limit/i.test(scrollLimited[0].payload?.message || ''),
      'RATE_LIMITED error confirms dedicated scroll bucket message'
    );
    assert(inputLimited.length === 0, 'Input event bucket (mouse.up / keyboard.keyUp) stayed unaffected by scroll burst', `count=${inputLimited.length}`);

    // Confirm bucket refills cleanly
    const refillIdx = messages.length;
    sendEnvelope(ws, 'mouse.scroll', { dx: 0, dy: 0, precise: true });
    await sleep(150);
    const refillErrors = messages.slice(refillIdx).filter((m) => m.action === 'system.error');
    assert(refillErrors.length === 0, 'Scroll bucket refilled and accepted scroll after pause');

    ws.close();
  }

  console.log('\n==========================================================');
  console.log(`  Touchpad Safety Verification Complete: ${passed}/${passed + failed} Passed`);
  console.log('==========================================================\n');

  process.exit(failed > 0 ? 1 : 0);
}

run().catch((err) => {
  console.error('❌ Fatal error in verify-touchpad-safety:', err);
  process.exit(1);
});
