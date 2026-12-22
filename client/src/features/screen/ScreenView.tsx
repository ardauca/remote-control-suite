import React, { useEffect, useRef, useState, useCallback } from 'react';
import { useScreenStore, ScreenPreset } from '../../stores/screenStore';
import { useConnectionStore } from '../../stores/connectionStore';
import { wsClient } from '../../protocol/wsClient';
import { webrtcClient, useWebRtcStore } from '../../protocol/webrtcClient';
import { useTranslation } from '../../i18n/useTranslation';
import { decodeBinaryFrame } from './screenDecoder';
import { 
  Play, 
  Pause, 
  Camera, 
  ZoomIn, 
  ZoomOut, 
  Maximize2, 
  Wifi, 
  Smartphone, 
  MousePointer,
  ChevronsUpDown,
  Move,
  ChevronDown,
  ChevronUp,
  RotateCw,
  Volume2,
  VolumeX,
  Zap,
  Monitor,
  X
} from 'lucide-react';

function renderVectorCursorSvg(shape: number) {
  switch (shape) {
    case 1: // I-Beam (text)
      return (
        <svg className="w-5 h-5 text-white drop-shadow-[0_1px_2px_rgba(0,0,0,0.95)]" viewBox="0 0 24 24" fill="none" stroke="white" strokeWidth="2.4" strokeLinecap="round">
          <path d="M9 4h6M9 20h6M12 4v16" stroke="black" strokeWidth="4" />
          <path d="M9 4h6M9 20h6M12 4v16" />
        </svg>
      );
    case 2: // Hand (pointer)
      return (
        <svg className="w-5 h-5 drop-shadow-[0_2px_3px_rgba(0,0,0,0.9)]" viewBox="0 0 24 24" fill="white" stroke="black" strokeWidth="1.6" strokeLinejoin="round">
          <path d="M9 11V5.5a1.5 1.5 0 0 1 3 0V10l1.5-.3a1.4 1.4 0 0 1 1.6 1l.4-.1a1.4 1.4 0 0 1 1.6 1l.2-.1a1.4 1.4 0 0 1 1.7 1.4V16a5 5 0 0 1-5 5h-2a5 5 0 0 1-4.2-2.3l-2.6-4a1.5 1.5 0 0 1 2.2-1.9L9 14z" />
        </svg>
      );
    case 3: // Wait / Spinner
      return (
        <svg className="w-5 h-5 animate-spin drop-shadow-[0_2px_3px_rgba(0,0,0,0.9)]" viewBox="0 0 24 24" fill="none">
          <circle cx="12" cy="12" r="8" stroke="rgba(15,23,42,0.7)" strokeWidth="3.5" />
          <path d="M12 4a8 8 0 0 1 8 8" stroke="#38bdf8" strokeWidth="3" strokeLinecap="round" />
        </svg>
      );
    case 4: // Resize NS (vertical)
      return (
        <svg className="w-5 h-5 drop-shadow-[0_1px_2px_rgba(0,0,0,0.95)]" viewBox="0 0 24 24" fill="white" stroke="black" strokeWidth="1.3">
          <path d="M12 2l4 5h-2.5v10H16l-4 5-4-5h2.5V7H8l4-5z" />
        </svg>
      );
    case 5: // Resize EW (horizontal)
      return (
        <svg className="w-5 h-5 drop-shadow-[0_1px_2px_rgba(0,0,0,0.95)]" viewBox="0 0 24 24" fill="white" stroke="black" strokeWidth="1.3">
          <path d="M2 12l5-4v2.5h10V8l5 4-5 4v-2.5H7V16l-5-4z" />
        </svg>
      );
    case 6: // Crosshair
      return (
        <svg className="w-5 h-5 drop-shadow-[0_1px_2px_rgba(0,0,0,0.95)]" viewBox="0 0 24 24" fill="none" strokeLinecap="round">
          <path d="M12 3v6M12 15v6M3 12h6M15 12h6" stroke="black" strokeWidth="3.6" />
          <path d="M12 3v6M12 15v6M3 12h6M15 12h6" stroke="white" strokeWidth="1.8" />
          <circle cx="12" cy="12" r="1.3" fill="#38bdf8" />
        </svg>
      );
    case 0:
    default: // Arrow
      return (
        <svg className="w-5 h-5 text-white drop-shadow-[0_2px_4px_rgba(0,0,0,0.9)]" viewBox="0 0 24 24" fill="black" stroke="white" strokeWidth="1.5">
          <path d="M3 3l7 18 3-7 7-3L3 3z" />
        </svg>
      );
  }
}

function getCursorHotspot(shape: number): string {
  return shape === 0 ? 'translate(-2px, -2px)' : shape === 2 ? 'translate(-8px, -2px)' : 'translate(-10px, -10px)';
}

interface ScreenViewProps {
  onTextInputFocus: () => void;
}

export const ScreenView: React.FC<ScreenViewProps> = ({ onTextInputFocus }) => {
  const { t } = useTranslation();
  const { 
    isStreaming, 
    activePreset, 
    monitorIndex: activeMonitor,
    monitors,
    telemetry, 
    zoom, 
    startStream, 
    stopStream, 
    requestSnapshot, 
    sendTouch, 
    setPreset, 
    setMonitorIndex,
    setZoom 
  } = useScreenStore();

  const webrtcCaps = useWebRtcStore((s) => s.capabilities);
  const audioOutActive = useWebRtcStore((s) => s.audioOutActive);
  const videoActive = useWebRtcStore((s) => s.videoActive);
  const remoteVideoStream = useWebRtcStore((s) => s.remoteVideoStream);

  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const containerRef = useRef<HTMLDivElement | null>(null);
  const wrapperRef = useRef<HTMLDivElement | null>(null);

  const lastSeqRef = useRef<number>(0);
  const lastFrameAtRef = useRef(0);
  const frameStalledRef = useRef(false);
  const [frameStalled, setFrameStalled] = useState(false);
  const [showWebRtcNotice, setShowWebRtcNotice] = useState(false);
  const [cursorPos, setCursorPos] = useState<{ x: number; y: number; visible: boolean; shape: number }>({ x: 50, y: 50, visible: false, shape: 0 });
  const [desktopDims, setDesktopDims] = useState<{ width: number; height: number }>({ width: 1920, height: 1080 });
  const [boxDims, setBoxDims] = useState<{ width: number; height: number }>({ width: 320, height: 180 });

  // Fullscreen & Rotation state
  const [isFullscreen, setIsFullscreen] = useState<boolean>(false);
  const [isRotated90, setIsRotated90] = useState<boolean>(false);
  const [showNormalTelemetry, setShowNormalTelemetry] = useState<boolean>(false);

  // Interaction Mode: Click (1-tap click, 2-finger scroll), Scroll (1-finger scroll), Zoom (pan & pinch zoom)
  const [interactionMode, setInteractionMode] = useState<'click' | 'scroll' | 'zoom'>('click');
  const [pan, setPan] = useState<{ x: number; y: number }>({ x: 0, y: 0 });

  // Pointer, Scroll & Pinch tracking refs
  const activePointersRef = useRef<Map<number, { x: number; y: number }>>(new Map());
  const lastPanPosRef = useRef<{ x: number; y: number } | null>(null);
  const lastSingleScrollPosRef = useRef<{ x: number; y: number } | null>(null);
  const lastScrollCentroidRef = useRef<{ x: number; y: number } | null>(null);
  const isClickTwoFingerScrollRef = useRef<boolean>(false);
  const scrollAccumRef = useRef<{ x: number; y: number }>({ x: 0, y: 0 });
  const initialPinchDistRef = useRef<number | null>(null);
  const initialPinchZoomRef = useRef<number>(1.0);

  // Touch gesture state (track client coords because e.movementX/Y are always 0 on iOS touch)
  const touchStartRef = useRef<{
    pointerId: number;
    startClientX: number;
    startClientY: number;
    normX: number;
    normY: number;
    monitorIndex: number;
    time: number;
    moved: boolean;
  } | null>(null);
  const lastTapRef = useRef<{ x: number; y: number; time: number } | null>(null);
  const longPressTimerRef = useRef<number | null>(null);

  const cancelLongPress = useCallback(() => {
    if (longPressTimerRef.current !== null) {
      window.clearTimeout(longPressTimerRef.current);
      longPressTimerRef.current = null;
    }
  }, []);

  const emitScreenScroll = useCallback((dxRaw: number, dyRaw: number) => {
    const direction = localStorage.getItem('touchpad_scroll_direction') === 'classic' ? 'classic' : 'natural';
    const rawSpeed = parseFloat(localStorage.getItem('touchpad_scroll_speed') || '1.2');
    const speed = Number.isFinite(rawSpeed) ? Math.max(0.5, Math.min(3.0, rawSpeed)) : 1.2;

    const deltaX = isRotated90 ? dyRaw : dxRaw;
    const deltaY = isRotated90 ? -dxRaw : dyRaw;

    const isNatural = direction === 'natural';
    const dySign = isNatural ? 1 : -1;
    const dxSign = isNatural ? -1 : 1;

    scrollAccumRef.current.x += deltaX * 3 * speed * dxSign;
    scrollAccumRef.current.y += deltaY * 3 * speed * dySign;

    const sendDx = Math.trunc(scrollAccumRef.current.x);
    const sendDy = Math.trunc(scrollAccumRef.current.y);

    if (sendDx !== 0 || sendDy !== 0) {
      scrollAccumRef.current.x -= sendDx;
      scrollAccumRef.current.y -= sendDy;
      wsClient.send('command', 'mouse.scroll', {
        dx: Math.max(-1200, Math.min(1200, sendDx)),
        dy: Math.max(-1200, Math.min(1200, sendDy)),
        precise: true
      });
    }
  }, [isRotated90]);

  const vibrate = (ms = 10) => {
    if ('vibrate' in navigator) navigator.vibrate(ms);
  };

  // Handle Fullscreen toggle
  const toggleFullscreen = useCallback(() => {
    vibrate(15);
    setIsFullscreen((prev) => !prev);
  }, []);

  // Aspect-fit calculator: computes precise width & height for containerRef inside wrapperRef
  const updateAspectBox = useCallback(() => {
    const el = wrapperRef.current;
    if (!el) return;

    // When software-rotated 90deg, swap available container width and height
    const availW = isRotated90 ? el.clientHeight : el.clientWidth;
    const availH = isRotated90 ? el.clientWidth : el.clientHeight;
    if (!availW || !availH) return;

    const targetRatio = (desktopDims.width || 1920) / (desktopDims.height || 1080);
    const containerRatio = availW / availH;

    let w: number;
    let h: number;
    if (containerRatio > targetRatio) {
      // Constrained by height (e.g. landscape mode or tall container)
      h = availH;
      w = h * targetRatio;
    } else {
      // Constrained by width (e.g. portrait mode)
      w = availW;
      h = w / targetRatio;
    }

    setBoxDims({ width: Math.round(w), height: Math.round(h) });
  }, [desktopDims.width, desktopDims.height, isRotated90]);

  // ResizeObserver & window orientation watcher
  useEffect(() => {
    const el = wrapperRef.current;
    if (!el) return;

    const observer = new ResizeObserver(() => {
      updateAspectBox();
    });
    observer.observe(el);
    updateAspectBox();

    window.addEventListener('resize', updateAspectBox);
    window.addEventListener('orientationchange', updateAspectBox);

    return () => {
      observer.disconnect();
      window.removeEventListener('resize', updateAspectBox);
      window.removeEventListener('orientationchange', updateAspectBox);
    };
  }, [updateAspectBox, isFullscreen, isRotated90]);

  const [clientDecodeMs, setClientDecodeMs] = useState<number>(0);
  const desktopDimsRef = useRef<{ width: number; height: number }>({ width: 1920, height: 1080 });
  const latency = useConnectionStore((s) => s.latency);

  // 1. Binary Frame Processing Loop
  const handleBinaryFrame = useCallback((buffer: ArrayBuffer) => {
    const decodeStart = performance.now();
    const frame = decodeBinaryFrame(buffer);
    if (!frame) return;

    // Stale frame drop: Discard frame if out of sequence
    if (frame.sequenceNumber <= lastSeqRef.current && lastSeqRef.current - frame.sequenceNumber < 100000) {
      return;
    }
    lastSeqRef.current = frame.sequenceNumber;
    lastFrameAtRef.current = Date.now();
    if (frameStalledRef.current) {
      frameStalledRef.current = false;
      setFrameStalled(false);
    }

    if (desktopDimsRef.current.width !== frame.desktopWidth || desktopDimsRef.current.height !== frame.desktopHeight) {
      desktopDimsRef.current = { width: frame.desktopWidth, height: frame.desktopHeight };
      setDesktopDims({ width: frame.desktopWidth, height: frame.desktopHeight });
    }

    setCursorPos({
      x: frame.normCursorX * 100,
      y: frame.normCursorY * 100,
      visible: frame.cursorVisible,
      shape: frame.cursorShape
    });

    // Hardware-accelerated decode via createImageBitmap or Image fallback
    if (typeof createImageBitmap === 'function') {
      createImageBitmap(frame.imageBlob).then((bmp) => {
        const canvas = canvasRef.current;
        if (canvas) {
          if (canvas.width !== bmp.width || canvas.height !== bmp.height) {
            canvas.width = bmp.width;
            canvas.height = bmp.height;
          }
          const ctx = canvas.getContext('2d');
          if (ctx) {
            ctx.drawImage(bmp, 0, 0);
          }
        }
        bmp.close();
        setClientDecodeMs(Math.round(performance.now() - decodeStart));
      }).catch(() => {
        // Fallback or ignore cancelled bitmap
      });
    } else {
      const img = new Image();
      const url = URL.createObjectURL(frame.imageBlob);
      img.onload = () => {
        const canvas = canvasRef.current;
        if (canvas) {
          if (canvas.width !== img.naturalWidth || canvas.height !== img.naturalHeight) {
            canvas.width = img.naturalWidth;
            canvas.height = img.naturalHeight;
          }
          const ctx = canvas.getContext('2d');
          if (ctx) {
            ctx.drawImage(img, 0, 0);
          }
        }
        URL.revokeObjectURL(url);
        setClientDecodeMs(Math.round(performance.now() - decodeStart));
      };
      img.onerror = () => {
        URL.revokeObjectURL(url);
      };
      img.src = url;
    }
  }, []);

  // Persistent binary handler ref
  const handleBinaryFrameRef = useRef(handleBinaryFrame);
  handleBinaryFrameRef.current = handleBinaryFrame;

  // 2. Stable binary subscription: registered ONCE on mount, unregistered on unmount
  useEffect(() => {
    const unregister = wsClient.onBinary((buf) => {
      handleBinaryFrameRef.current(buf);
    });
    return () => {
      unregister();
    };
  }, []);

  useEffect(() => {
    return wsClient.on('screen.textInputFocus', (envelope) => {
      const payload = envelope.payload as { focused?: boolean } | undefined;
      useConnectionStore.getState().addLog(
        payload?.focused ? 'success' : 'info',
        payload?.focused
          ? 'PC text field detected; opening the keyboard.'
          : 'Screen click received, but Windows did not report a text field.'
      );
      if (payload?.focused) onTextInputFocus();
    });
  }, [onTextInputFocus]);

  // 3. Stream lifecycle: Start on mount, stop ONLY on unmount
  useEffect(() => {
    lastSeqRef.current = 0;
    const store = useScreenStore.getState();
    if (wsClient.isConnected()) {
      wsClient.send('command', 'screen.monitors', {});
      webrtcClient.requestCapabilities();
    }
    if (store.activePreset !== 'snapshot') {
      store.startStream();
    } else {
      store.requestSnapshot();
    }

    return () => {
      useScreenStore.getState().stopStream();
      cancelLongPress();
    };
  }, [cancelLongPress]);

  useEffect(() => {
    if (videoRef.current && remoteVideoStream) {
      videoRef.current.srcObject = remoteVideoStream;
      videoRef.current.play().catch(() => {});
    }
  }, [remoteVideoStream]);

  // Clean up pending long-press and gesture tracking on blur / visibility loss
  useEffect(() => {
    const clearInteractionState = () => {
      cancelLongPress();
      touchStartRef.current = null;
      activePointersRef.current.clear();
      lastPanPosRef.current = null;
      lastSingleScrollPosRef.current = null;
      lastScrollCentroidRef.current = null;
      isClickTwoFingerScrollRef.current = false;
      scrollAccumRef.current = { x: 0, y: 0 };
      initialPinchDistRef.current = null;
    };

    const handleVis = () => {
      if (document.hidden) clearInteractionState();
    };

    window.addEventListener('blur', clearInteractionState);
    document.addEventListener('visibilitychange', handleVis);
    return () => {
      window.removeEventListener('blur', clearInteractionState);
      document.removeEventListener('visibilitychange', handleVis);
      cancelLongPress();
    };
  }, [cancelLongPress]);

  // 4. Mobile visibility watcher: Avoid immediate pause during iOS gesture / address bar transitions
  useEffect(() => {
    let hideTimer: number | null = null;
    const handleVisibility = () => {
      if (document.visibilityState === 'hidden') {
        hideTimer = window.setTimeout(() => {
          if (useScreenStore.getState().isStreaming) {
            useScreenStore.getState().stopStream();
          }
        }, 20000); // 20s grace period for Safari toolbar shifts and quick app glances
      } else if (document.visibilityState === 'visible') {
        if (hideTimer) {
          window.clearTimeout(hideTimer);
          hideTimer = null;
        }
        const state = useScreenStore.getState();
        if (!state.isStreaming && state.activePreset !== 'snapshot') {
          lastSeqRef.current = 0;
          state.startStream();
        }
      }
    };

    document.addEventListener('visibilitychange', handleVisibility);
    return () => {
      if (hideTimer) window.clearTimeout(hideTimer);
      document.removeEventListener('visibilitychange', handleVisibility);
    };
  }, []);

  // 5. Re-start screen streaming automatically if connection drops and reconnects
  const connectionStatus = useConnectionStore((s) => s.status);
  useEffect(() => {
    if (!isStreaming || activePreset === 'snapshot' || connectionStatus !== 'connected') {
      frameStalledRef.current = false;
      setFrameStalled(false);
      return;
    }

    lastFrameAtRef.current = Date.now();
    const watchdog = window.setInterval(() => {
      const stalled = Date.now() - lastFrameAtRef.current > 4000;
      if (stalled !== frameStalledRef.current) {
        frameStalledRef.current = stalled;
        setFrameStalled(stalled);
      }
    }, 1000);

    return () => window.clearInterval(watchdog);
  }, [isStreaming, activePreset, connectionStatus]);

  const prevStatusRef = useRef(connectionStatus);
  useEffect(() => {
    if (prevStatusRef.current !== 'connected' && connectionStatus === 'connected') {
      lastSeqRef.current = 0;
      wsClient.send('command', 'screen.monitors', {});
      webrtcClient.requestCapabilities();
      const store = useScreenStore.getState();
      if (store.activePreset !== 'snapshot') {
        store.startStream();
      } else {
        store.requestSnapshot();
      }
    }
    if (connectionStatus !== 'connected') {
      webrtcClient.stopAll();
    }
    prevStatusRef.current = connectionStatus;
  }, [connectionStatus]);

  // Pan Boundary Clamper
  const clampPan = (newX: number, newY: number, curZoom: number) => {
    const maxPanX = Math.max(0, Math.round(((boxDims.width || 320) * (curZoom - 1)) / 2));
    const maxPanY = Math.max(0, Math.round(((boxDims.height || 180) * (curZoom - 1)) / 2));
    return {
      x: Math.max(-maxPanX, Math.min(maxPanX, newX)),
      y: Math.max(-maxPanY, Math.min(maxPanY, newY))
    };
  };

  // Normalized coordinate mapper respecting normal orientation, 90-degree software rotation, zoom and pan
  const getNormalizedCoords = (clientX: number, clientY: number) => {
    const el = containerRef.current;
    if (!el) return null;
    const rect = el.getBoundingClientRect();

    if (!isRotated90) {
      // 1. Position relative to container box
      const visualX = clientX - rect.left;
      const visualY = clientY - rect.top;

      // 2. Invert zoom & pan transform (which expands from center)
      const cx = (boxDims.width / 2) + (visualX - (boxDims.width / 2) - pan.x) / zoom;
      const cy = (boxDims.height / 2) + (visualY - (boxDims.height / 2) - pan.y) / zoom;

      const normX = Math.max(0, Math.min(1, cx / (boxDims.width || 1)));
      const normY = Math.max(0, Math.min(1, cy / (boxDims.height || 1)));
      return { normX, normY };
    } else {
      // 90-degree clockwise rotation math
      const centerX = rect.left + rect.width / 2;
      const centerY = rect.top + rect.height / 2;
      const dx = clientX - centerX;
      const dy = clientY - centerY;

      // Inverse 90deg rotation to find unrotated local coordinates
      const localX = dy;
      const localY = -dx;

      // Invert zoom & pan transform
      const cx = (boxDims.width / 2) + (localX - pan.x) / zoom;
      const cy = (boxDims.height / 2) + (localY - pan.y) / zoom;

      const normX = Math.max(0, Math.min(1, cx / (boxDims.width || 1)));
      const normY = Math.max(0, Math.min(1, cy / (boxDims.height || 1)));
      return { normX, normY };
    }
  };

  // 3. Touch interaction handlers on the PC Screen
  const handlePointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    activePointersRef.current.set(e.pointerId, { x: e.clientX, y: e.clientY });

    if (interactionMode === 'zoom') {
      // Zoom & Pan Mode: Never send clicks to Windows
      if (activePointersRef.current.size === 1) {
        lastPanPosRef.current = { x: e.clientX, y: e.clientY };
        try {
          (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
        } catch {
          // ignore
        }
      } else if (activePointersRef.current.size === 2) {
        const pts = Array.from(activePointersRef.current.values());
        initialPinchDistRef.current = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
        initialPinchZoomRef.current = zoom;
      }
      return;
    }

    if (interactionMode === 'scroll') {
      // Scroll Mode: 1-finger or 2-finger drag scrolls Windows directly, never clicks
      scrollAccumRef.current = { x: 0, y: 0 };
      if (activePointersRef.current.size === 1) {
        lastSingleScrollPosRef.current = { x: e.clientX, y: e.clientY };
        lastScrollCentroidRef.current = null;
        try {
          (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
        } catch {
          // ignore
        }
      } else if (activePointersRef.current.size === 2) {
        const pts = Array.from(activePointersRef.current.values());
        lastScrollCentroidRef.current = {
          x: (pts[0].x + pts[1].x) / 2,
          y: (pts[0].y + pts[1].y) / 2
        };
        lastSingleScrollPosRef.current = null;
      } else {
        lastScrollCentroidRef.current = null;
      }
      return;
    }

    // Click Mode
    if (activePointersRef.current.size >= 2) {
      // Transition to 2-finger scroll in Click mode: cancel pending click & long-press
      cancelLongPress();
      touchStartRef.current = null;
      isClickTwoFingerScrollRef.current = true;
      scrollAccumRef.current = { x: 0, y: 0 };
      if (activePointersRef.current.size === 2) {
        const pts = Array.from(activePointersRef.current.values());
        lastScrollCentroidRef.current = {
          x: (pts[0].x + pts[1].x) / 2,
          y: (pts[0].y + pts[1].y) / 2
        };
      } else {
        lastScrollCentroidRef.current = null;
      }
      return;
    }

    const coords = getNormalizedCoords(e.clientX, e.clientY);
    if (!coords) return;

    const targetMonitor = activeMonitor;
    touchStartRef.current = {
      pointerId: e.pointerId,
      startClientX: e.clientX,
      startClientY: e.clientY,
      normX: coords.normX,
      normY: coords.normY,
      monitorIndex: targetMonitor,
      time: Date.now(),
      moved: false
    };

    // Setup long press for Right Click
    cancelLongPress();
    longPressTimerRef.current = window.setTimeout(() => {
      longPressTimerRef.current = null;
      if (!touchStartRef.current || touchStartRef.current.moved) return;
      vibrate(30);
      sendTouch(coords.normX, coords.normY, 'right', 'right', targetMonitor);
      touchStartRef.current = null;
    }, 550);
  };

  const handlePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (activePointersRef.current.has(e.pointerId)) {
      activePointersRef.current.set(e.pointerId, { x: e.clientX, y: e.clientY });
    }

    if (interactionMode === 'zoom') {
      // Multi-touch: Pinch to Zoom
      if (activePointersRef.current.size === 2) {
        const pts = Array.from(activePointersRef.current.values());
        const curDist = Math.hypot(pts[0].x - pts[1].x, pts[0].y - pts[1].y);
        if (initialPinchDistRef.current && initialPinchDistRef.current > 0) {
          const ratio = curDist / initialPinchDistRef.current;
          const targetZoom = Math.max(1.0, Math.min(3.5, initialPinchZoomRef.current * ratio));
          setZoom(Number(targetZoom.toFixed(2)));
        }
        return;
      }

      // Single-finger: Pan / Drag Screen
      if (activePointersRef.current.size === 1 && lastPanPosRef.current) {
        const dx = e.clientX - lastPanPosRef.current.x;
        const dy = e.clientY - lastPanPosRef.current.y;
        lastPanPosRef.current = { x: e.clientX, y: e.clientY };

        let deltaX = dx;
        let deltaY = dy;
        if (isRotated90) {
          deltaX = dy;
          deltaY = -dx;
        }

        setPan((prev) => clampPan(prev.x + deltaX, prev.y + deltaY, zoom));
      }
      return;
    }

    if (interactionMode === 'scroll') {
      if (activePointersRef.current.size === 2) {
        const pts = Array.from(activePointersRef.current.values());
        const cx = (pts[0].x + pts[1].x) / 2;
        const cy = (pts[0].y + pts[1].y) / 2;
        if (!lastScrollCentroidRef.current) {
          lastScrollCentroidRef.current = { x: cx, y: cy };
          return;
        }
        const dxRaw = cx - lastScrollCentroidRef.current.x;
        const dyRaw = cy - lastScrollCentroidRef.current.y;
        lastScrollCentroidRef.current = { x: cx, y: cy };
        emitScreenScroll(dxRaw, dyRaw);
        return;
      }

      if (activePointersRef.current.size === 1 && lastSingleScrollPosRef.current) {
        const dxRaw = e.clientX - lastSingleScrollPosRef.current.x;
        const dyRaw = e.clientY - lastSingleScrollPosRef.current.y;
        lastSingleScrollPosRef.current = { x: e.clientX, y: e.clientY };
        emitScreenScroll(dxRaw, dyRaw);
      }
      return;
    }

    // Click Mode: 2-finger drag scrolls Windows directly
    if (activePointersRef.current.size === 2) {
      const pts = Array.from(activePointersRef.current.values());
      const cx = (pts[0].x + pts[1].x) / 2;
      const cy = (pts[0].y + pts[1].y) / 2;
      if (!lastScrollCentroidRef.current) {
        lastScrollCentroidRef.current = { x: cx, y: cy };
        return;
      }
      const dxRaw = cx - lastScrollCentroidRef.current.x;
      const dyRaw = cy - lastScrollCentroidRef.current.y;
      lastScrollCentroidRef.current = { x: cx, y: cy };
      emitScreenScroll(dxRaw, dyRaw);
      return;
    }

    // Click Mode (1 finger): cancel long press AND suppress accidental click if moved > 10px
    if (touchStartRef.current && touchStartRef.current.pointerId === e.pointerId) {
      const dist = Math.hypot(
        e.clientX - touchStartRef.current.startClientX,
        e.clientY - touchStartRef.current.startClientY
      );
      if (dist > 10) {
        touchStartRef.current.moved = true;
        cancelLongPress();
      }
    }
  };

  const cleanupAfterPointerRemoved = (e: React.PointerEvent<HTMLDivElement>) => {
    activePointersRef.current.delete(e.pointerId);
    if (activePointersRef.current.size < 2) {
      lastScrollCentroidRef.current = null;
      scrollAccumRef.current = { x: 0, y: 0 };
      initialPinchDistRef.current = null;
    }

    if (activePointersRef.current.size === 0) {
      lastPanPosRef.current = null;
      lastSingleScrollPosRef.current = null;
      isClickTwoFingerScrollRef.current = false;
    } else if (activePointersRef.current.size === 1) {
      const remaining = Array.from(activePointersRef.current.values())[0];
      if (interactionMode === 'zoom') {
        lastPanPosRef.current = { x: remaining.x, y: remaining.y };
      } else if (interactionMode === 'scroll') {
        lastSingleScrollPosRef.current = { x: remaining.x, y: remaining.y };
      }
    }

    try {
      (e.currentTarget as HTMLElement).releasePointerCapture(e.pointerId);
    } catch {
      // ignore
    }
  };

  const handlePointerCancel = (e: React.PointerEvent<HTMLDivElement>) => {
    cancelLongPress();
    touchStartRef.current = null;
    cleanupAfterPointerRemoved(e);
  };

  const handlePointerUp = (e: React.PointerEvent<HTMLDivElement>) => {
    const wasClickTwoFingerScroll = isClickTwoFingerScrollRef.current;
    cleanupAfterPointerRemoved(e);

    if (interactionMode !== 'click') {
      return;
    }

    cancelLongPress();

    const start = touchStartRef.current;
    if (!start || start.pointerId !== e.pointerId) return;
    touchStartRef.current = null;

    if (wasClickTwoFingerScroll || start.moved) {
      return;
    }

    const totalDist = Math.hypot(e.clientX - start.startClientX, e.clientY - start.startClientY);
    if (totalDist > 10) {
      return;
    }

    const coords = getNormalizedCoords(e.clientX, e.clientY);
    if (!coords) return;
    const { normX, normY } = coords;
    const now = Date.now();

    // Check for Double Click (< 300ms)
    if (
      lastTapRef.current &&
      now - lastTapRef.current.time < 300 &&
      Math.abs(normX - lastTapRef.current.x) < 0.05 &&
      Math.abs(normY - lastTapRef.current.y) < 0.05
    ) {
      vibrate(15);
      sendTouch(normX, normY, 'double', 'left', start.monitorIndex);
      lastTapRef.current = null;
    } else {
      // Single Click
      vibrate(10);
      sendTouch(normX, normY, 'click', 'left', start.monitorIndex);
      lastTapRef.current = { x: normX, y: normY, time: now };
    }
  };

  const handleWheel = (e: React.WheelEvent<HTMLDivElement>) => {
    if (interactionMode === 'zoom' || e.ctrlKey) {
      e.preventDefault();
      const delta = e.deltaY < 0 ? 0.25 : -0.25;
      handleZoomChange(delta);
    }
  };

  const toggleStream = () => {
    vibrate(15);
    if (isStreaming) {
      stopStream();
    } else {
      lastSeqRef.current = 0;
      startStream();
    }
  };

  const handleZoomChange = (delta: number) => {
    vibrate(10);
    const next = Math.max(1.0, Math.min(3.5, zoom + delta));
    setZoom(next);
    if (next === 1.0) setPan({ x: 0, y: 0 });
  };

  const presetsConfig: Array<{ id: ScreenPreset; label: string; sub: string; icon: React.FC<{ className?: string }> }> = [
    { id: 'mobile', label: t('scr.presetMobile'), sub: '8 FPS • 540p', icon: Smartphone },
    { id: 'balanced', label: t('scr.presetBalanced'), sub: '15 FPS • 720p', icon: Wifi },
    { id: 'high', label: t('scr.presetHigh'), sub: '25 FPS • 1080p', icon: Maximize2 },
    { id: 'snapshot', label: t('scr.presetSnapshot'), sub: t('scr.presetSnapshotSub'), icon: Camera }
  ];

  const modeHint = interactionMode === 'scroll'
    ? t('scr.hintScroll')
    : interactionMode === 'zoom'
    ? t('scr.hintZoom')
    : t('scr.hintClick');

  const renderModeToggle = (compact = false) => {
    const modes: Array<{ id: 'click' | 'scroll' | 'zoom'; label: string; icon: React.FC<{ className?: string }> }> = [
      { id: 'click', label: t('scr.modeClick'), icon: MousePointer },
      { id: 'scroll', label: t('scr.modeScroll'), icon: ChevronsUpDown },
      { id: 'zoom', label: t('scr.modeZoom'), icon: Move }
    ];

    return (
      <div
        role="group"
        aria-label={t('scr.modeGroupAria')}
        className={`grid grid-cols-3 gap-1 bg-dark-900/95 p-1 rounded-xl border border-slate-700/80 ${compact ? 'w-full sm:w-auto min-w-[210px]' : 'w-full'}`}
      >
        {modes.map((m) => {
          const Icon = m.icon;
          const active = interactionMode === m.id;
          return (
            <button
              key={m.id}
              type="button"
              onClick={(e) => {
                e.stopPropagation();
                vibrate(8);
                cancelLongPress();
                touchStartRef.current = null;
                setInteractionMode(m.id);
              }}
              className={`${compact ? 'h-9 px-2.5' : 'h-10 px-3'} rounded-lg text-xs font-bold flex items-center justify-center gap-1.5 transition-all active:scale-95 select-none ${
                active
                  ? 'bg-brand-500 text-white shadow-md shadow-brand-500/30 border border-brand-400/60'
                  : 'text-slate-400 hover:text-slate-200 hover:bg-dark-800/70 border border-transparent'
              }`}
              aria-pressed={active}
            >
              <Icon className="w-3.5 h-3.5" />
              <span>{m.label}</span>
            </button>
          );
        })}
      </div>
    );
  };

  // Helper for rendering the interactive canvas and vector cursor
  const renderInteractiveCanvas = () => (
    <div
      ref={containerRef}
      onPointerDown={handlePointerDown}
      onPointerMove={handlePointerMove}
      onPointerUp={handlePointerUp}
      onPointerCancel={handlePointerCancel}
      onContextMenu={(e) => e.preventDefault()}
      onWheel={handleWheel}
      style={{
        width: `${boxDims.width}px`,
        height: `${boxDims.height}px`,
        transform: isRotated90 ? 'rotate(90deg)' : undefined,
        transformOrigin: 'center center'
      }}
      className={`relative shrink-0 select-none touch-none overflow-hidden transition-transform duration-200 ${
        interactionMode === 'zoom'
          ? 'cursor-grab active:cursor-grabbing'
          : interactionMode === 'scroll'
          ? 'cursor-ns-resize'
          : 'cursor-crosshair'
      }`}
    >
      {/* Zoom / Pan transformation container */}
      <div 
        className="w-full h-full flex items-center justify-center transition-transform duration-75"
        style={{
          transform: `scale(${zoom}) translate(${pan.x / zoom}px, ${pan.y / zoom}px)`
        }}
      >
        {videoActive && remoteVideoStream ? (
          <video
            ref={videoRef}
            autoPlay
            playsInline
            muted
            className="w-full h-full object-contain pointer-events-none"
          />
        ) : (
          <canvas
            ref={canvasRef}
            className="w-full h-full object-contain pointer-events-none"
          />
        )}

        {/* Real-Time Hardware SVG Vector Cursor (7 shapes) */}
        {cursorPos.visible && (
          <div
            className="absolute pointer-events-none transition-all duration-75"
            style={{
              left: `${cursorPos.x}%`,
              top: `${cursorPos.y}%`,
              transform: getCursorHotspot(cursorPos.shape)
            }}
          >
            {renderVectorCursorSvg(cursorPos.shape)}
          </div>
        )}

        {frameStalled && (
          <div className="pointer-events-none absolute inset-x-3 bottom-3 z-20 rounded-xl border border-amber-400/30 bg-dark-950/90 px-3 py-2 text-center shadow-lg backdrop-blur-sm">
            <p className="text-[11px] font-semibold text-amber-200">{t('scr.stalledTitle')}</p>
            <p className="mt-0.5 text-[10px] leading-snug text-slate-300">{t('scr.stalledDesc')}</p>
          </div>
        )}
      </div>
    </div>
  );

  return (
    <>
      {/* ========================================================================= */}
      {/* 1. FULLSCREEN MODE (Zero Screen Obstruction, Collapsible Floating Menu)   */}
      {/* ========================================================================= */}
      {isFullscreen ? (
        <div 
          ref={wrapperRef}
          className="fixed inset-0 z-50 bg-black w-screen h-[100dvh] flex items-center justify-center overflow-hidden touch-none select-none animate-fadeIn"
        >
          {/* Main Canvas Component - 100% of PC Screen is Clickable */}
          {renderInteractiveCanvas()}

          {/* Top-Left Minimalist Telemetry Pill (Non-intrusive) */}
          <div 
            style={{
              top: 'calc(env(safe-area-inset-top, 0px) + 12px)',
              left: 'calc(env(safe-area-inset-left, 0px) + 12px)',
            }}
            className="absolute z-30 flex items-center gap-2 bg-dark-900/60 border border-slate-700/50 backdrop-blur-md px-2.5 py-1 rounded-full text-[10px] font-mono text-slate-300 pointer-events-none opacity-50"
          >
            <span className="w-1.5 h-1.5 rounded-full bg-emerald-400 animate-pulse" />
            <span>{telemetry?.actualFps ?? 0} FPS</span>
            <span>•</span>
            <span>{telemetry?.bytesPerSecond ? `${Math.round(telemetry.bytesPerSecond / 1024)} KB/s` : '0 KB/s'}</span>
          </div>

          {/* Fullscreen Floating Controls Dock */}
          <div 
            onPointerDown={(e) => e.stopPropagation()}
            onTouchStart={(e) => e.stopPropagation()}
            style={{
              bottom: 'calc(env(safe-area-inset-bottom, 0px) + 14px)',
            }}
            className="absolute z-40 left-1/2 -translate-x-1/2 flex flex-col sm:flex-row items-center gap-2 bg-dark-900/90 border border-slate-700/80 backdrop-blur-2xl p-2 rounded-2xl shadow-2xl transition-all max-w-[96vw] select-none"
          >
            <div className="flex items-center gap-2">
              {/* Primary Action: Direct Exit Fullscreen (Large, High Contrast, 1-Tap) */}
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  vibrate(15);
                  toggleFullscreen();
                }}
                className="h-11 px-3.5 rounded-xl bg-rose-600 hover:bg-rose-500 active:bg-rose-700 text-white font-bold text-xs flex items-center gap-1.5 shadow-lg shadow-rose-950/60 border border-rose-400/40 active:scale-95 transition-all select-none"
                title={t('scr.exit')}
                aria-label={t('scr.exit')}
              >
                <X className="w-4 h-4 text-white" />
                <span className="font-bold tracking-wide">{t('scr.exit')}</span>
              </button>

              {/* Direct 90° Rotation Toggle */}
              <button
                type="button"
                onClick={(e) => {
                  e.stopPropagation();
                  vibrate(15);
                  setIsRotated90((r) => !r);
                }}
                className={`h-11 px-3 rounded-xl border flex items-center gap-1.5 font-bold text-xs active:scale-95 transition-all shadow-md select-none ${
                  isRotated90
                    ? 'bg-brand-600 text-white border-brand-400 shadow-brand-500/30'
                    : 'bg-slate-800 hover:bg-slate-700 text-slate-200 border-slate-700'
                }`}
                title={isRotated90 ? t('scr.portrait') : t('scr.landscape')}
                aria-label={isRotated90 ? t('scr.portrait') : t('scr.landscape')}
              >
                <RotateCw className={`w-4 h-4 ${isRotated90 ? 'text-white' : 'text-amber-400'}`} />
                <span>90°</span>
              </button>

              {/* Zoom Stepper */}
              <div className="flex items-center bg-slate-800/90 rounded-xl border border-slate-700 h-11 px-1">
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    handleZoomChange(-0.5);
                  }}
                  disabled={zoom <= 1}
                  className="w-8 h-8 rounded-lg flex items-center justify-center text-slate-300 disabled:opacity-30 active:scale-95"
                  title={t('scr.zoomOut')}
                  aria-label={t('scr.zoomOut')}
                >
                  <ZoomOut className="w-4 h-4" />
                </button>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    vibrate(10);
                    setZoom(1.0);
                    setPan({ x: 0, y: 0 });
                  }}
                  className="px-1.5 text-xs font-mono font-bold text-cyan-400 active:scale-95"
                  title={t('scr.zoomReset')}
                  aria-label={t('scr.zoomReset')}
                >
                  {zoom.toFixed(1)}x
                </button>
                <button
                  type="button"
                  onClick={(e) => {
                    e.stopPropagation();
                    handleZoomChange(0.5);
                  }}
                  disabled={zoom >= 3}
                  className="w-8 h-8 rounded-lg flex items-center justify-center text-slate-300 disabled:opacity-30 active:scale-95"
                  title={t('scr.zoomIn')}
                  aria-label={t('scr.zoomIn')}
                >
                  <ZoomIn className="w-4 h-4" />
                </button>
              </div>
            </div>

            {/* 3-Way One-Handed Mode Toggle: Click / Scroll / Zoom */}
            {renderModeToggle(true)}
          </div>
        </div>
      ) : (
        /* ========================================================================= */
        /* 2. NORMAL SCREEN VIEW (Clean Canvas, Controls Above & Below Canvas)        */
        /* ========================================================================= */
        <div className="w-full flex flex-col space-y-2.5 select-none pb-8 animate-fadeIn">
          {/* Header Toolbar */}
          <div className="shrink-0 flex items-center justify-between gap-2">
            <div>
              <div className="flex items-center gap-2">
                <h2 className="text-sm font-bold text-white flex items-center gap-1.5">
                  <MousePointer className="w-4 h-4 text-cyan-400" />
                  {t('scr.title')}
                </h2>
                <span className={`px-1.5 py-0.5 text-[9px] font-bold rounded-md border tracking-wider ${
                  isStreaming 
                    ? 'bg-emerald-500/20 text-emerald-400 border-emerald-500/30 animate-pulse' 
                    : 'bg-slate-800 text-slate-400 border-slate-700'
                }`}>
                  {isStreaming ? t('scr.live') : t('scr.paused')}
                </span>
              </div>
              <p className="text-[11px] text-slate-400">
                {desktopDims.width}×{desktopDims.height} • {modeHint}
              </p>
            </div>

            {/* Quick Action Controls */}
            <div className="flex items-center gap-1.5 shrink-0">
              {/* Prominent Fullscreen Hero Button */}
              <button
                onClick={toggleFullscreen}
                className="h-9 px-3 rounded-xl bg-gradient-to-r from-brand-600 to-cyan-500 hover:from-brand-500 hover:to-cyan-400 text-white font-bold text-xs flex items-center gap-1.5 shadow-md shadow-brand-500/30 border border-brand-400/30 active:scale-95 transition-all select-none"
                title={t('scr.fullscreen')}
                aria-label={t('scr.fullscreen')}
              >
                <Maximize2 className="w-3.5 h-3.5" />
                <span>{t('scr.fullscreen')}</span>
              </button>

              {/* 90° Rotate Button */}
              <button
                onClick={() => {
                  vibrate(10);
                  setIsRotated90(!isRotated90);
                }}
                className={`w-9 h-9 rounded-xl border flex items-center justify-center transition-all active:scale-95 shadow-sm ${
                  isRotated90 
                    ? 'bg-brand-600 text-white border-brand-400 shadow-brand-500/20' 
                    : 'bg-dark-800 hover:bg-dark-700 text-slate-300 border-slate-700'
                }`}
                title={t('scr.rotate')}
                aria-label={t('scr.rotate')}
              >
                <RotateCw className="w-4 h-4 text-amber-400" />
              </button>

              {/* Snapshot Button */}
              <button
                onClick={() => {
                  vibrate(15);
                  requestSnapshot();
                }}
                title={t('scr.snapshot')}
                aria-label={t('scr.snapshot')}
                className="w-9 h-9 rounded-xl bg-dark-800 hover:bg-dark-700 text-slate-300 border border-slate-700 flex items-center justify-center active:scale-95 transition-all shadow-sm"
              >
                <Camera className="w-4 h-4" />
              </button>

              {/* Play/Pause Button */}
              <button
                onClick={toggleStream}
                title={isStreaming ? t('scr.pause') : t('scr.resume')}
                aria-label={isStreaming ? t('scr.pause') : t('scr.resume')}
                className={`w-9 h-9 rounded-xl border flex items-center justify-center transition-all active:scale-95 shadow-sm ${
                  isStreaming
                    ? 'bg-rose-500/20 text-rose-300 border-rose-500/40 hover:bg-rose-500/30'
                    : 'bg-emerald-500/20 text-emerald-300 border-emerald-500/40 hover:bg-emerald-500/30'
                }`}
              >
                {isStreaming ? <Pause className="w-4 h-4 fill-current" /> : <Play className="w-4 h-4 fill-current" />}
              </button>
            </div>
          </div>

          {/* Compact Status Strip: Engine/ABR badge, Monitor Selector, 60 FPS WebRTC, PC Audio */}
          <div className="shrink-0 flex flex-wrap items-center justify-between gap-1.5 px-0.5">
            <div className="flex items-center gap-1.5 flex-wrap">
              {/* Engine / ABR Badge */}
              <span className="inline-flex items-center gap-1 px-2 py-1 rounded-lg bg-dark-800 border border-slate-700/80 text-[10px] font-mono font-bold text-cyan-300">
                <span className="w-1.5 h-1.5 rounded-full bg-cyan-400" />
                {videoActive
                  ? 'WebRTC 60 FPS'
                  : (telemetry?.engine || 'GDI')}
                {!videoActive && telemetry?.effectiveScale && telemetry?.effectiveQuality
                  ? ` • ${Math.round(telemetry.effectiveScale * 100)}% Q${telemetry.effectiveQuality}`
                  : ''}
              </span>

              {/* Multi-Monitor Selector Pills */}
              {monitors.length > 1 && monitors.map((mon) => {
                const active = mon.index === activeMonitor;
                return (
                  <button
                    key={mon.index}
                    type="button"
                    onClick={() => {
                      vibrate(8);
                      lastSeqRef.current = 0;
                      setMonitorIndex(mon.index);
                    }}
                    className={`inline-flex items-center gap-1 px-2 py-1 rounded-lg text-[10px] font-semibold border transition-colors active:scale-95 ${
                      active
                        ? 'bg-brand-500 text-white border-brand-400'
                        : 'bg-dark-800 text-slate-300 border-slate-700 hover:text-white'
                    }`}
                  >
                    <Monitor className="w-3 h-3" />
                    <span>
                      {t('scr.monitor', { n: mon.index + 1 })}
                      {mon.isPrimary ? ` (${t('scr.monitorPrimary')})` : ''}
                    </span>
                  </button>
                );
              })}
            </div>

            <div className="flex items-center gap-1.5">
              {/* 60 FPS WebRTC Mode Toggle */}
              <button
                type="button"
                onClick={() => {
                  vibrate(8);
                  webrtcClient.requestCapabilities();
                  if (!webrtcCaps?.videoSupported) {
                    setShowWebRtcNotice(true);
                    window.setTimeout(() => setShowWebRtcNotice(false), 3500);
                  }
                }}
                title={webrtcCaps?.videoSupported ? 'WebRTC 60 FPS' : (webrtcCaps?.reason || t('scr.webrtcUnavailable'))}
                className={`inline-flex items-center gap-1 px-2 py-1 rounded-lg text-[10px] font-bold border transition-colors active:scale-95 ${
                  videoActive
                    ? 'bg-emerald-500/20 text-emerald-300 border-emerald-500/40'
                    : webrtcCaps?.videoSupported
                    ? 'bg-dark-800 text-amber-300 border-amber-500/30'
                    : 'bg-dark-800 text-slate-400 border-slate-700'
                }`}
              >
                <Zap className="w-3 h-3" />
                <span>{t('scr.webrtcBtn')}</span>
              </button>

              {/* PC Audio -> iPhone Toggle */}
              <button
                type="button"
                onClick={() => {
                  vibrate(10);
                  if (audioOutActive) webrtcClient.stopAudioOut();
                  else webrtcClient.startAudioOut();
                }}
                className={`inline-flex items-center gap-1 px-2 py-1 rounded-lg text-[10px] font-bold border transition-colors active:scale-95 ${
                  audioOutActive
                    ? 'bg-emerald-500 text-white border-emerald-400 shadow-sm shadow-emerald-500/30'
                    : 'bg-dark-800 text-slate-300 border-slate-700 hover:text-white'
                }`}
              >
                {audioOutActive ? <Volume2 className="w-3 h-3" /> : <VolumeX className="w-3 h-3" />}
                <span>{audioOutActive ? t('scr.listenPcStop') : t('scr.listenPc')}</span>
              </button>
            </div>
          </div>

          {showWebRtcNotice && !webrtcCaps?.videoSupported && (
            <div className="shrink-0 px-3 py-1.5 rounded-xl bg-amber-500/10 border border-amber-500/30 text-[10px] text-amber-200 animate-fadeIn">
              {webrtcCaps?.reason || t('scr.webrtcUnavailable')}
            </div>
          )}

          {/* Interactive Screen Canvas Card with Stream Paused Overlay */}
          <div 
            ref={wrapperRef}
            className="relative w-full aspect-[16/9] bg-black rounded-2xl overflow-hidden border-2 border-slate-700/80 shadow-2xl flex items-center justify-center touch-none"
          >
            {renderInteractiveCanvas()}

            {/* Stream Paused Placeholder Overlay */}
            {!isStreaming && (
              <div className="absolute inset-0 z-20 flex flex-col items-center justify-center bg-black/75 backdrop-blur-sm p-4 text-center select-none">
                <div className="w-12 h-12 rounded-2xl bg-dark-800 border border-slate-700 flex items-center justify-center mb-2.5 shadow-xl">
                  <Play className="w-6 h-6 text-cyan-400 fill-current ml-0.5" />
                </div>
                <h4 className="text-sm font-bold text-white mb-0.5">{t('scr.pausedTitle')}</h4>
                <p className="text-[11px] text-slate-400 max-w-xs mb-3">{t('scr.pausedDesc')}</p>
                <button
                  onClick={toggleStream}
                  className="px-4 py-2 rounded-xl bg-gradient-to-r from-brand-500 to-cyan-500 hover:brightness-110 active:scale-95 text-white font-bold text-xs shadow-lg shadow-brand-500/30 flex items-center gap-1.5 transition-all"
                >
                  <Play className="w-3.5 h-3.5 fill-current" />
                  {t('scr.resumeBtn')}
                </button>
              </div>
            )}
          </div>

          {/* One-Handed Mode Dock & Zoom Bar */}
          <div className="shrink-0 bg-dark-800/80 rounded-2xl p-2.5 border border-slate-800 space-y-2 shadow-md">
            {renderModeToggle(false)}

            <div className="flex items-center justify-between">
              <div className="flex items-center gap-2 pl-1">
                <span className="text-[11px] font-semibold text-slate-400">{t('scr.scale')}</span>
                <span className="px-2 py-0.5 rounded-md bg-dark-900 border border-slate-700 text-xs font-mono font-bold text-cyan-400">
                  {zoom.toFixed(1)}x
                </span>
              </div>

              <div className="flex items-center gap-1">
                <button
                  type="button"
                  onClick={() => handleZoomChange(-0.5)}
                  disabled={zoom <= 1}
                  className="w-8 h-8 rounded-lg bg-dark-900 border border-slate-700 text-slate-300 hover:text-white flex items-center justify-center disabled:opacity-30 active:scale-95 transition-all"
                  title={t('scr.zoomOut')}
                  aria-label={t('scr.zoomOut')}
                >
                  <ZoomOut className="w-3.5 h-3.5" />
                </button>

                <button
                  type="button"
                  onClick={() => {
                    vibrate(10);
                    setZoom(1.0);
                    setPan({ x: 0, y: 0 });
                  }}
                  className="px-2.5 h-8 rounded-lg bg-dark-900 border border-slate-700 text-[11px] font-mono font-bold text-slate-300 hover:text-cyan-400 active:scale-95 transition-all"
                  title={t('scr.zoomReset')}
                  aria-label={t('scr.zoomReset')}
                >
                  1.0x
                </button>

                <button
                  type="button"
                  onClick={() => handleZoomChange(0.5)}
                  disabled={zoom >= 3}
                  className="w-8 h-8 rounded-lg bg-dark-900 border border-slate-700 text-slate-300 hover:text-white flex items-center justify-center disabled:opacity-30 active:scale-95 transition-all"
                  title={t('scr.zoomIn')}
                  aria-label={t('scr.zoomIn')}
                >
                  <ZoomIn className="w-3.5 h-3.5" />
                </button>
              </div>
            </div>
          </div>

          {/* Compact Streaming Profiles Card */}
          <div className="shrink-0 bg-dark-800/80 rounded-2xl p-3 border border-slate-800 shadow-md space-y-2">
            <div className="flex items-center justify-between">
              <span className="text-[11px] font-bold text-slate-300 uppercase tracking-wider flex items-center gap-1.5">
                <Wifi className="w-3.5 h-3.5 text-brand-400" />
                {t('scr.profile')}
              </span>
              <span className="text-[10px] font-bold font-mono px-2 py-0.5 rounded-md bg-dark-900 border border-slate-700/80 text-cyan-400">
                {presetsConfig.find(p => p.id === activePreset)?.label}
              </span>
            </div>

            {/* Segmented Control Buttons */}
            <div className="grid grid-cols-4 gap-1.5 bg-dark-900 p-1 rounded-xl border border-slate-800">
              {presetsConfig.map((preset) => {
                const Icon = preset.icon;
                const isSel = activePreset === preset.id;
                return (
                  <button
                    key={preset.id}
                    onClick={() => {
                      vibrate(10);
                      setPreset(preset.id);
                    }}
                    className={`py-2 px-1 rounded-lg flex flex-col items-center justify-center gap-1 transition-all text-center select-none ${
                      isSel 
                        ? 'bg-gradient-to-b from-brand-600 to-brand-700 text-white font-bold shadow-md shadow-brand-500/30 border border-brand-400/40' 
                        : 'text-slate-400 hover:text-slate-200 hover:bg-dark-800/60'
                    }`}
                  >
                    <Icon className="w-3.5 h-3.5" />
                    <span className="text-[10px] font-semibold leading-tight truncate w-full">{preset.label}</span>
                  </button>
                );
              })}
            </div>

            {/* Active profile description & consumption estimate */}
            <div className="flex items-center justify-between text-[10px] text-slate-400 pt-0.5 px-1 font-mono">
              <span>{presetsConfig.find(p => p.id === activePreset)?.sub}</span>
              <span className="text-amber-400/90 font-medium">
                {telemetry?.estimatedGbPerHour ? t('scr.estPerHour', { val: telemetry.estimatedGbPerHour }) : t('scr.batterySaver')}
              </span>
            </div>
          </div>

          {/* Compact Telemetry Bar (Collapsible to save vertical space) */}
          <div className="shrink-0 bg-dark-800/80 rounded-2xl p-2.5 border border-slate-800 shadow-md">
            <div 
              onClick={() => setShowNormalTelemetry(!showNormalTelemetry)}
              className="flex items-center justify-between cursor-pointer select-none"
            >
              <div className="flex items-center gap-2 text-xs font-mono">
                <span className="flex items-center gap-1.5 font-bold text-white">
                  <span className={`w-2 h-2 rounded-full ${isStreaming ? 'bg-emerald-400 animate-pulse' : 'bg-slate-500'}`} />
                  {telemetry?.actualFps ?? 0} FPS
                </span>
                <span className="text-slate-700">•</span>
                <span className="text-cyan-400 font-medium">
                  {telemetry?.bytesPerSecond ? `${Math.round(telemetry.bytesPerSecond / 1024)} KB/s` : '0 KB/s'}
                </span>
                <span className="text-slate-700">•</span>
                <span className="text-amber-400 font-medium">
                  {telemetry?.estimatedMbPerMinute ? `${telemetry.estimatedMbPerMinute} MB/min` : '—'}
                </span>
              </div>

              <div className="flex items-center gap-1 text-[11px] font-semibold text-slate-400 hover:text-white px-2 py-0.5 rounded-lg bg-dark-900 border border-slate-700/80 transition-colors">
                <span>{showNormalTelemetry ? t('scr.hide') : t('scr.details')}</span>
                {showNormalTelemetry ? <ChevronUp className="w-3.5 h-3.5" /> : <ChevronDown className="w-3.5 h-3.5" />}
              </div>
            </div>

            {/* Collapsible Details */}
            {showNormalTelemetry && (
              <div className="grid grid-cols-3 sm:grid-cols-6 gap-1.5 pt-2.5 mt-2 border-t border-slate-800 text-center font-mono animate-fadeIn">
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricCapture')}</div>
                  <div className="text-xs font-bold text-slate-300">{telemetry?.captureDurationMs ?? 0}ms</div>
                </div>
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricEncode')}</div>
                  <div className="text-xs font-bold text-slate-300">{telemetry?.encodeDurationMs ?? 0}ms</div>
                </div>
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricNetwork')}</div>
                  <div className="text-xs font-bold text-slate-300">{telemetry?.sendDurationMs ?? 0}ms</div>
                </div>
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricDecode')}</div>
                  <div className="text-xs font-bold text-cyan-400">{clientDecodeMs}ms</div>
                </div>
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricRtt')}</div>
                  <div className="text-xs font-bold text-slate-300">{latency}ms</div>
                </div>
                <div className="bg-dark-900 rounded-lg p-1.5 border border-slate-800">
                  <div className="text-[9px] text-slate-500">{t('scr.metricDropped')}</div>
                  <div className="text-xs font-bold text-rose-400">{telemetry?.droppedFrames ?? 0}</div>
                </div>
              </div>
            )}
          </div>
        </div>
      )}
    </>
  );
};
