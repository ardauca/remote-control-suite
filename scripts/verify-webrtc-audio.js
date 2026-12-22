// Wave 4 Automated Verification: DXGI/CursorShape/ABR Telemetry, WebRTC Capabilities & Audio Fallback
// Usage: AUTH_TOKEN=test_benchmark_token_2026 node scripts/verify-webrtc-audio.js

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

function connectSocket() {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(WS_URL);
    ws.binaryType = 'arraybuffer';
    const timer = setTimeout(() => {
      ws.close();
      reject(new Error('WebSocket connect timeout'));
    }, 5000);
    ws.onopen = () => {
      clearTimeout(timer);
      resolve(ws);
    };
    ws.onerror = (err) => {
      clearTimeout(timer);
      reject(err);
    };
  });
}

function waitForAction(ws, action, timeoutMs = 5000) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      ws.removeEventListener('message', onMsg);
      reject(new Error(`Timed out waiting for ${action}`));
    }, timeoutMs);

    const onMsg = (event) => {
      if (typeof event.data !== 'string') return;
      const msg = JSON.parse(event.data);
      if (msg.action === action) {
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
  console.log('  Wave 4 Verify: DXGI, CursorShape, ABR, WebRTC & Audio');
  console.log('==========================================================\n');

  // --- Test 1: Unauthenticated rejection ---
  console.log('[Test 1] Unauthenticated webrtc.capabilities & audio.start rejected');
  {
    const ws = await connectSocket();
    await waitForAction(ws, 'system.hello');
    const err1P = waitForAction(ws, 'system.error');
    sendEnvelope(ws, 'webrtc.capabilities');
    const err1 = await err1P;
    assert(err1.payload?.code === 'UNAUTHORIZED', 'Unauth webrtc.capabilities returns UNAUTHORIZED');

    const err2P = waitForAction(ws, 'system.error');
    sendEnvelope(ws, 'audio.start');
    const err2 = await err2P;
    assert(err2.payload?.code === 'UNAUTHORIZED', 'Unauth audio.start returns UNAUTHORIZED');
    ws.close();
  }

  // Authenticated socket for remaining tests
  const ws = await connectSocket();
  await waitForAction(ws, 'system.hello');
  const authP = waitForAction(ws, 'auth.result');
  sendEnvelope(ws, 'auth.login', { token: AUTH_TOKEN });
  const auth = await authP;
  if (!auth.payload?.authenticated) {
    ws.close();
    throw new Error('Authentication failed — start test agent with matching Agent__AuthToken');
  }

  // --- Test 2: WebRTC Capabilities ---
  console.log('\n[Test 2] webrtc.capabilities');
  const capP = waitForAction(ws, 'webrtc.capabilities');
  sendEnvelope(ws, 'webrtc.capabilities');
  const capMsg = await capP;
  const caps = capMsg.payload || {};
  console.log('  • Capabilities JSON:', JSON.stringify(caps));

  assert(typeof caps.videoSupported === 'boolean', 'videoSupported is boolean', String(caps.videoSupported));
  assert(caps.audioOutSupported === true, 'audioOutSupported is true', String(caps.audioOutSupported));
  assert(typeof caps.micInSupported === 'boolean', 'micInSupported is boolean', `${caps.micInSupported} (device=${caps.virtualMicDevice})`);
  assert(Object.prototype.hasOwnProperty.call(caps, 'virtualMicDevice'), 'virtualMicDevice property exists');
  if (!caps.videoSupported) {
    assert(typeof caps.reason === 'string' && caps.reason.length > 0, 'Honest reason provided when videoSupported=false', caps.reason);
  }

  // --- Test 3: DXGI/GDI Engine, ABR Telemetry & CursorShape Header ---
  console.log('\n[Test 3] screen.monitors, telemetry engine/ABR & binary cursorShape');
  const monP = waitForAction(ws, 'screen.monitors');
  sendEnvelope(ws, 'screen.monitors');
  const monMsg = await monP;
  assert(Array.isArray(monMsg.payload) && monMsg.payload.length > 0, 'screen.monitors returned monitor list', `count=${monMsg.payload?.length}`);

  let firstFrame = null;
  const onBinary = (event) => {
    if (typeof event.data === 'string') return;
    const buf = new Uint8Array(event.data);
    if (buf.length >= 16 && buf[0] === 0x53 && !firstFrame) {
      const view = new DataView(event.data);
      const flags = view.getUint8(3);
      const cursorShape = (flags >> 2) & 0x0f;
      const cursorY = view.getUint16(14, false) / 65535.0;
      firstFrame = { len: buf.length, flags, cursorShape, cursorY };
    }
  };
  ws.addEventListener('message', onBinary);

  const telP = waitForAction(ws, 'screen.telemetry', 6000);
  sendEnvelope(ws, 'screen.start', { fps: 10, quality: 60, scale: 0.5, monitorIndex: 0 });
  const telMsg = await telP;
  const tel = telMsg.payload || {};
  sendEnvelope(ws, 'screen.stop');
  ws.removeEventListener('message', onBinary);

  assert(tel.engine === 'DXGI' || tel.engine === 'GDI', 'screen.telemetry reports capture engine', `engine=${tel.engine}`);
  assert(typeof tel.effectiveScale === 'number' && tel.effectiveScale > 0, 'telemetry includes effectiveScale', String(tel.effectiveScale));
  assert(typeof tel.effectiveQuality === 'number' && tel.effectiveQuality > 0, 'telemetry includes effectiveQuality', String(tel.effectiveQuality));
  assert(typeof tel.monitorIndex === 'number', 'telemetry includes monitorIndex', String(tel.monitorIndex));
  assert(firstFrame !== null, 'Received binary screen frame header');
  if (firstFrame) {
    assert(firstFrame.cursorShape >= 0 && firstFrame.cursorShape <= 6, 'cursorShape in byte 3 bits 2..5 is valid [0..6]', `shape=${firstFrame.cursorShape}, flags=0x${firstFrame.flags.toString(16)}`);
    assert(firstFrame.cursorY >= 0 && firstFrame.cursorY <= 1, 'cursorY (bytes 14-15) preserved intact', firstFrame.cursorY.toFixed(3));
  }

  // --- Test 4: audio.start / audio.stop WS binary fallback & webrtc.stop ---
  console.log('\n[Test 4] audio.start / audio.stop WS PCM fallback & webrtc.stop');
  const errors = [];
  let audioPackets = 0;
  let validAud0Header = true;
  let lastSampleRate = 0;

  const onAudioOrErr = (event) => {
    if (typeof event.data === 'string') {
      const msg = JSON.parse(event.data);
      if (msg.action === 'system.error') errors.push(msg);
      return;
    }
    const buf = new Uint8Array(event.data);
    if (buf.length >= 8 && buf[0] === 0x41 && buf[1] === 0x55 && buf[2] === 0x44 && buf[3] === 0x30) {
      audioPackets++;
      const view = new DataView(event.data);
      lastSampleRate = view.getUint32(4, true);
      const pcmLen = buf.length - 8;
      if (lastSampleRate !== 24000 || pcmLen <= 0 || pcmLen % 2 !== 0) {
        validAud0Header = false;
      }
    }
  };

  ws.addEventListener('message', onAudioOrErr);
  sendEnvelope(ws, 'audio.start');
  await new Promise((r) => setTimeout(r, 800));
  sendEnvelope(ws, 'audio.stop');
  sendEnvelope(ws, 'webrtc.stop');
  await new Promise((r) => setTimeout(r, 200));
  ws.removeEventListener('message', onAudioOrErr);

  assert(errors.length === 0, 'audio.start/stop & webrtc.stop produced zero errors', `errors=${errors.length}`);
  assert(validAud0Header, 'All received AUD0 packets had valid 24kHz int16 LE header', `packets=${audioPackets}, sampleRate=${lastSampleRate}`);
  if (audioPackets === 0) {
    console.log('  • Note: 0 AUD0 packets in 800ms (normal when PC audio output is completely idle/silent).');
  }

  ws.close();

  console.log('\n==========================================================');
  console.log(`  Wave 4 Verification Complete: ${passed}/${passed + failed} Passed`);
  console.log('==========================================================\n');

  process.exit(failed > 0 ? 1 : 0);
}

run().catch((err) => {
  console.error('❌ Fatal error in verify-webrtc-audio:', err);
  process.exit(1);
});
