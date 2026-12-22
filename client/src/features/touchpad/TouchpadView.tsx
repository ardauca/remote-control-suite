import React, { useEffect, useRef, useState, useCallback } from 'react';
import { wsClient } from '../../protocol/wsClient';
import { useConnectionStore } from '../../stores/connectionStore';
import { useTranslation } from '../../i18n/useTranslation';
import {
  Sliders,
  Move,
  MousePointerClick,
  HelpCircle,
  RotateCcw,
  ChevronUp,
  ChevronDown,
  Lock,
  Unlock,
  ClipboardPaste
} from 'lucide-react';

type ScrollDirection = 'natural' | 'classic';
type ScrollSide = 'right' | 'left';
type MouseButtonType = 'left' | 'right';

interface PointerInfo {
  startX: number;
  startY: number;
  lastX: number;
  lastY: number;
}

interface ButtonPressState {
  pointerId: number;
  touchId: number | null;
  startTime: number;
  isHolding: boolean;
  timer: ReturnType<typeof setTimeout> | null;
}

const DEFAULT_SENSITIVITY = 1.4;
const DEFAULT_ACCELERATION = true;
const DEFAULT_SCROLL_DIRECTION: ScrollDirection = 'natural';
const DEFAULT_SCROLL_SPEED = 1.2;
const DEFAULT_SCROLL_SIDE: ScrollSide = 'right';

const BUTTON_HOLD_DELAY_MS = 280;
const SCROLL_SCALE_FACTOR = 3;
const MAX_PRECISE_SCROLL_DELTA = 1200;

function readScrollSpeed(): number {
  const raw = parseFloat(localStorage.getItem('touchpad_scroll_speed') || String(DEFAULT_SCROLL_SPEED));
  if (!Number.isFinite(raw)) return DEFAULT_SCROLL_SPEED;
  return Math.max(0.5, Math.min(3.0, raw));
}

function readSensitivity(): number {
  const raw = parseFloat(localStorage.getItem('touchpad_sensitivity') || String(DEFAULT_SENSITIVITY));
  if (!Number.isFinite(raw)) return DEFAULT_SENSITIVITY;
  return Math.max(0.5, Math.min(3.5, raw));
}

function clampScroll(val: number): number {
  return Math.max(-MAX_PRECISE_SCROLL_DELTA, Math.min(MAX_PRECISE_SCROLL_DELTA, val));
}

export const TouchpadView: React.FC = () => {
  const { t } = useTranslation();
  const touchpadRef = useRef<HTMLDivElement>(null);
  const touchTrackerRef = useRef<HTMLDivElement>(null);
  const scrollStripRef = useRef<HTMLDivElement>(null);
  const scrollThumbRef = useRef<HTMLDivElement>(null);
  const padRectRef = useRef<{ left: number; top: number; width: number; height: number }>({ left: 0, top: 0, width: 0, height: 0 });
  const scrollStripRectRef = useRef<{ top: number; height: number }>({ top: 0, height: 0 });

  // Settings State (persisted in localStorage)
  const [sensitivity, setSensitivity] = useState<number>(readSensitivity);
  const [acceleration, setAcceleration] = useState<boolean>(() => {
    return localStorage.getItem('touchpad_acceleration') !== 'false';
  });
  const [scrollDirection, setScrollDirection] = useState<ScrollDirection>(() => {
    return localStorage.getItem('touchpad_scroll_direction') === 'classic' ? 'classic' : 'natural';
  });
  const [scrollSpeed, setScrollSpeed] = useState<number>(readScrollSpeed);
  const [scrollSide, setScrollSide] = useState<ScrollSide>(() => {
    return localStorage.getItem('touchpad_scroll_side') === 'left' ? 'left' : 'right';
  });

  const [showSettings, setShowSettings] = useState<boolean>(false);
  const [showGestureHelp, setShowGestureHelp] = useState<boolean>(false);
  const [pasteFeedback, setPasteFeedback] = useState<string | null>(null);
  const [isDragLocked, setIsDragLocked] = useState<boolean>(false);
  const isDragLockedRef = useRef<boolean>(false);

  // Physical mouse button pressed (before 280ms) and holding (after 280ms) states
  const [isLeftPressed, setIsLeftPressed] = useState<boolean>(false);
  const [isRightPressed, setIsRightPressed] = useState<boolean>(false);
  const [isLeftHeld, setIsLeftHeld] = useState<boolean>(false);
  const isLeftHeldRef = useRef<boolean>(false);
  const [isRightHeld, setIsRightHeld] = useState<boolean>(false);
  const isRightHeldRef = useRef<boolean>(false);

  // Track active button presses without pointer capture so iOS Safari can never stick a button down
  const buttonPressRef = useRef<{ left: ButtonPressState | null; right: ButtonPressState | null }>({
    left: null,
    right: null
  });
  const pendingTouchIdRef = useRef<{ left: number | null; right: number | null }>({
    left: null,
    right: null
  });
  const windowListenersAttachedRef = useRef<boolean>(false);

  // Remotely synchronized button states to guarantee idempotency and prevent duplicate mouse.up / stuck buttons
  const remoteLeftDownRef = useRef<boolean>(false);
  const remoteRightDownRef = useRef<boolean>(false);

  // Connection status from store for disconnect safety
  const connectionStatus = useConnectionStore((s) => s.status);

  // Dedicated scroll wheel strip state
  const scrollStripStateRef = useRef<{
    pointerId: number | null;
    lastY: number;
    accumY: number;
  }>({
    pointerId: null,
    lastY: 0,
    accumY: 0
  });

  // High performance mutable tracking refs (Zero React Re-renders during movement)
  const stateRef = useRef({
    activePointers: new Map<number, PointerInfo>(),
    startTime: 0,
    twoFingerStartTime: 0,
    hasMoved: false,
    wasMultiTouch: false,
    twoFingerRightClickFired: false,
    twoFingerTravel: 0,
    lastTwoFingerCentroid: null as { x: number; y: number } | null,
    twoFingerAccumX: 0,
    twoFingerAccumY: 0,
    sensitivity: DEFAULT_SENSITIVITY,
    acceleration: DEFAULT_ACCELERATION,
    scrollDirection: DEFAULT_SCROLL_DIRECTION as ScrollDirection,
    scrollSpeed: DEFAULT_SCROLL_SPEED,
    scrollSide: DEFAULT_SCROLL_SIDE as ScrollSide
  });

  const pendingDxRef = useRef<number>(0);
  const pendingDyRef = useRef<number>(0);

  // Keep ref values in sync with state
  useEffect(() => {
    stateRef.current.sensitivity = sensitivity;
    stateRef.current.acceleration = acceleration;
    stateRef.current.scrollDirection = scrollDirection;
    stateRef.current.scrollSpeed = scrollSpeed;
    stateRef.current.scrollSide = scrollSide;
  }, [sensitivity, acceleration, scrollDirection, scrollSpeed, scrollSide]);

  const vibrate = (ms: number) => {
    if ('vibrate' in navigator) navigator.vibrate(ms);
  };

  // Idempotent dispatchers ensuring remote agent button state stays in perfect sync
  const updateRemoteLeftState = useCallback((shouldBeDown: boolean) => {
    if (shouldBeDown && !remoteLeftDownRef.current) {
      remoteLeftDownRef.current = true;
      wsClient.send('command', 'mouse.down', { button: 'left' });
    } else if (!shouldBeDown && remoteLeftDownRef.current) {
      remoteLeftDownRef.current = false;
      wsClient.send('command', 'mouse.up', { button: 'left' });
    }
  }, []);

  const updateRemoteRightState = useCallback((shouldBeDown: boolean) => {
    if (shouldBeDown && !remoteRightDownRef.current) {
      remoteRightDownRef.current = true;
      wsClient.send('command', 'mouse.down', { button: 'right' });
    } else if (!shouldBeDown && remoteRightDownRef.current) {
      remoteRightDownRef.current = false;
      wsClient.send('command', 'mouse.up', { button: 'right' });
    }
  }, []);

  const resetScrollStripVisual = useCallback(() => {
    if (scrollStripRef.current) {
      scrollStripRef.current.dataset.active = 'false';
    }
    if (scrollThumbRef.current) {
      scrollThumbRef.current.style.opacity = '0';
      scrollThumbRef.current.style.transform = 'translate3d(-50%, 0px, 0)';
    }
  }, []);

  const resetTwoFingerTracking = useCallback(() => {
    stateRef.current.lastTwoFingerCentroid = null;
    stateRef.current.twoFingerAccumX = 0;
    stateRef.current.twoFingerAccumY = 0;
    stateRef.current.twoFingerTravel = 0;
  }, []);

  const clearButtonTimer = (press: ButtonPressState | null) => {
    if (press?.timer !== null && press?.timer !== undefined) {
      clearTimeout(press.timer);
      press.timer = null;
    }
  };

  // Forward ref holder for window event listeners to avoid circular hook dependencies
  const finishButtonPressRef = useRef<(button: MouseButtonType, reason: 'up' | 'cancel') => void>(() => {});

  const handleWindowPointerUp = useCallback((e: PointerEvent) => {
    const left = buttonPressRef.current.left;
    const right = buttonPressRef.current.right;
    if (left && left.pointerId === e.pointerId) {
      finishButtonPressRef.current('left', 'up');
    }
    if (right && right.pointerId === e.pointerId) {
      finishButtonPressRef.current('right', 'up');
    }
  }, []);

  const handleWindowPointerCancel = useCallback((e: PointerEvent) => {
    const left = buttonPressRef.current.left;
    const right = buttonPressRef.current.right;
    if (left && left.pointerId === e.pointerId) {
      finishButtonPressRef.current('left', 'cancel');
    }
    if (right && right.pointerId === e.pointerId) {
      finishButtonPressRef.current('right', 'cancel');
    }
  }, []);

  const handleWindowTouchEnd = useCallback((e: TouchEvent) => {
    const noTouchesLeft = e.touches.length === 0;
    const endedIds = new Set<number>();
    for (let i = 0; i < e.changedTouches.length; i += 1) {
      endedIds.add(e.changedTouches[i].identifier);
    }

    (['left', 'right'] as MouseButtonType[]).forEach((btn) => {
      const press = buttonPressRef.current[btn];
      if (!press) return;
      if (noTouchesLeft || (press.touchId !== null && endedIds.has(press.touchId))) {
        finishButtonPressRef.current(btn, e.type === 'touchcancel' ? 'cancel' : 'up');
      }
    });
  }, []);

  const detachButtonWindowListeners = useCallback(() => {
    if (!windowListenersAttachedRef.current) return;
    windowListenersAttachedRef.current = false;
    window.removeEventListener('pointerup', handleWindowPointerUp);
    window.removeEventListener('pointercancel', handleWindowPointerCancel);
    window.removeEventListener('touchend', handleWindowTouchEnd);
    window.removeEventListener('touchcancel', handleWindowTouchEnd);
  }, [handleWindowPointerUp, handleWindowPointerCancel, handleWindowTouchEnd]);

  const ensureButtonWindowListeners = useCallback(() => {
    if (windowListenersAttachedRef.current) return;
    windowListenersAttachedRef.current = true;
    window.addEventListener('pointerup', handleWindowPointerUp);
    window.addEventListener('pointercancel', handleWindowPointerCancel);
    window.addEventListener('touchend', handleWindowTouchEnd);
    window.addEventListener('touchcancel', handleWindowTouchEnd);
  }, [handleWindowPointerUp, handleWindowPointerCancel, handleWindowTouchEnd]);

  const finishButtonPress = useCallback((button: MouseButtonType, reason: 'up' | 'cancel') => {
    const press = buttonPressRef.current[button];
    if (!press) return;

    buttonPressRef.current[button] = null;
    pendingTouchIdRef.current[button] = null;
    clearButtonTimer(press);

    if (!buttonPressRef.current.left && !buttonPressRef.current.right) {
      detachButtonWindowListeners();
    }

    const wasHolding = press.isHolding;
    const elapsed = Date.now() - press.startTime;

    if (button === 'left') {
      setIsLeftPressed(false);
      if (isLeftHeldRef.current) {
        isLeftHeldRef.current = false;
        setIsLeftHeld(false);
      }
      if (wasHolding) {
        // Released after entering hold mode: send mouse.up unless Drag Lock is active
        updateRemoteLeftState(isDragLockedRef.current);
      } else if (reason === 'up' && !isDragLockedRef.current && elapsed < BUTTON_HOLD_DELAY_MS + 100) {
        // Clean tap before hold threshold: send atomic mouse.click
        vibrate(8);
        wsClient.send('command', 'mouse.click', { button: 'left', double: false });
      }
    } else {
      setIsRightPressed(false);
      if (isRightHeldRef.current) {
        isRightHeldRef.current = false;
        setIsRightHeld(false);
      }
      if (wasHolding) {
        updateRemoteRightState(false);
      } else if (reason === 'up' && elapsed < BUTTON_HOLD_DELAY_MS + 100) {
        vibrate(8);
        wsClient.send('command', 'mouse.click', { button: 'right', double: false });
      }
    }
  }, [detachButtonWindowListeners, updateRemoteLeftState, updateRemoteRightState]);

  finishButtonPressRef.current = finishButtonPress;

  // Comprehensive safety release: resets UI state and dispatches mouse.up only if remote was held
  const releaseSafety = useCallback(() => {
    clearButtonTimer(buttonPressRef.current.left);
    clearButtonTimer(buttonPressRef.current.right);
    buttonPressRef.current.left = null;
    buttonPressRef.current.right = null;
    pendingTouchIdRef.current.left = null;
    pendingTouchIdRef.current.right = null;
    detachButtonWindowListeners();

    setIsLeftPressed(false);
    setIsRightPressed(false);

    if (isDragLockedRef.current) {
      isDragLockedRef.current = false;
      setIsDragLocked(false);
    }
    if (isLeftHeldRef.current) {
      isLeftHeldRef.current = false;
      setIsLeftHeld(false);
    }
    if (isRightHeldRef.current) {
      isRightHeldRef.current = false;
      setIsRightHeld(false);
    }

    // Idempotently release buttons if held remotely
    if (remoteLeftDownRef.current) {
      remoteLeftDownRef.current = false;
      wsClient.send('command', 'mouse.up', { button: 'left' });
    }
    if (remoteRightDownRef.current) {
      remoteRightDownRef.current = false;
      wsClient.send('command', 'mouse.up', { button: 'right' });
    }

    scrollStripStateRef.current.pointerId = null;
    scrollStripStateRef.current.accumY = 0;
    resetScrollStripVisual();

    stateRef.current.activePointers.clear();
    stateRef.current.wasMultiTouch = false;
    stateRef.current.twoFingerRightClickFired = false;
    stateRef.current.hasMoved = false;
    resetTwoFingerTracking();
    pendingDxRef.current = 0;
    pendingDyRef.current = 0;

    if (touchTrackerRef.current) {
      touchTrackerRef.current.style.opacity = '0';
    }
  }, [detachButtonWindowListeners, resetScrollStripVisual, resetTwoFingerTracking]);

  // Safety release on unmount, window blur, or tab switch / Safari backgrounding
  useEffect(() => {
    const handleVisibilityChange = () => {
      if (document.hidden) {
        releaseSafety();
      }
    };

    window.addEventListener('blur', releaseSafety);
    document.addEventListener('visibilitychange', handleVisibilityChange);

    return () => {
      releaseSafety();
      window.removeEventListener('blur', releaseSafety);
      document.removeEventListener('visibilitychange', handleVisibilityChange);
    };
  }, [releaseSafety]);

  // Safety release on WebSocket disconnect (guarantees no stuck buttons on reconnect)
  useEffect(() => {
    if (connectionStatus !== 'connected') {
      releaseSafety();
    }
  }, [connectionStatus, releaseSafety]);

  // Prevent Safari zoom/gesture defaults on touchpad surface
  useEffect(() => {
    const pad = touchpadRef.current;
    if (!pad) return;

    const preventGestures = (e: Event) => {
      e.preventDefault();
    };

    pad.addEventListener('gesturestart', preventGestures);
    pad.addEventListener('gesturechange', preventGestures);
    pad.addEventListener('gestureend', preventGestures);

    return () => {
      pad.removeEventListener('gesturestart', preventGestures);
      pad.removeEventListener('gesturechange', preventGestures);
      pad.removeEventListener('gestureend', preventGestures);
    };
  }, []);

  const handleQuickPaste = useCallback(async () => {
    vibrate(10);
    if (navigator.clipboard?.readText) {
      try {
        const text = await navigator.clipboard.readText();
        if (text) {
          wsClient.send('command', 'clipboard.set', { text, paste: true });
          setPasteFeedback(t('tp.pasteClipboardSent'));
        } else {
          setPasteFeedback(t('tp.pasteClipboardEmpty'));
        }
        window.setTimeout(() => setPasteFeedback(null), 1600);
        return;
      } catch {
        // Permission denied or non-secure context; fall back to Ctrl+V on PC
      }
    }
    wsClient.send('command', 'keyboard.shortcut', { keys: ['CTRL', 'V'] });
    setPasteFeedback(t('tp.pasteClipboardSent'));
    window.setTimeout(() => setPasteFeedback(null), 1600);
  }, [t]);

  const handleResetSettings = useCallback(() => {
    vibrate(10);
    setSensitivity(DEFAULT_SENSITIVITY);
    setAcceleration(DEFAULT_ACCELERATION);
    setScrollDirection(DEFAULT_SCROLL_DIRECTION);
    setScrollSpeed(DEFAULT_SCROLL_SPEED);
    setScrollSide(DEFAULT_SCROLL_SIDE);
    localStorage.setItem('touchpad_sensitivity', String(DEFAULT_SENSITIVITY));
    localStorage.setItem('touchpad_acceleration', String(DEFAULT_ACCELERATION));
    localStorage.setItem('touchpad_scroll_direction', DEFAULT_SCROLL_DIRECTION);
    localStorage.setItem('touchpad_scroll_speed', String(DEFAULT_SCROLL_SPEED));
    localStorage.setItem('touchpad_scroll_side', DEFAULT_SCROLL_SIDE);
  }, []);

  const toggleDragLock = useCallback(() => {
    vibrate(12);
    setIsDragLocked((prev) => {
      const next = !prev;
      isDragLockedRef.current = next;
      // Desired left state is dragLock OR physical hold
      updateRemoteLeftState(next || isLeftHeldRef.current);
      return next;
    });
  }, [updateRemoteLeftState]);

  const releaseDragLock = useCallback(() => {
    if (!isDragLockedRef.current) return;
    vibrate(10);
    isDragLockedRef.current = false;
    setIsDragLocked(false);
    updateRemoteLeftState(isLeftHeldRef.current);
  }, [updateRemoteLeftState]);

  const handleDoubleClickButton = useCallback(() => {
    vibrate(8);
    wsClient.send('command', 'mouse.click', { button: 'left', double: true });
  }, []);

  const handleButtonTouchStart = useCallback((button: MouseButtonType, e: React.TouchEvent<HTMLButtonElement>) => {
    const touch = e.changedTouches[0];
    if (!touch) return;
    pendingTouchIdRef.current[button] = touch.identifier;
    const press = buttonPressRef.current[button];
    if (press && press.touchId === null) {
      press.touchId = touch.identifier;
    }
  }, []);

  // Safe Click/Hold handler: short tap sends mouse.click on release; holding >=280ms sends mouse.down
  const handleButtonPointerDown = useCallback((button: MouseButtonType, e: React.PointerEvent<HTMLButtonElement>) => {
    e.preventDefault();
    if (buttonPressRef.current[button]) return;

    const startTime = Date.now();
    const press: ButtonPressState = {
      pointerId: e.pointerId,
      touchId: pendingTouchIdRef.current[button],
      startTime,
      isHolding: false,
      timer: null
    };

    buttonPressRef.current[button] = press;
    ensureButtonWindowListeners();

    if (button === 'left') {
      setIsLeftPressed(true);
    } else {
      setIsRightPressed(true);
    }

    press.timer = setTimeout(() => {
      const active = buttonPressRef.current[button];
      if (!active || active !== press) return;
      active.timer = null;
      active.isHolding = true;
      vibrate(18);
      if (button === 'left') {
        isLeftHeldRef.current = true;
        setIsLeftHeld(true);
        updateRemoteLeftState(true);
      } else {
        isRightHeldRef.current = true;
        setIsRightHeld(true);
        updateRemoteRightState(true);
      }
    }, BUTTON_HOLD_DELAY_MS);
  }, [ensureButtonWindowListeners, updateRemoteLeftState, updateRemoteRightState]);

  const handleButtonPointerUp = useCallback((button: MouseButtonType, e: React.PointerEvent<HTMLButtonElement>) => {
    e.preventDefault();
    const press = buttonPressRef.current[button];
    if (press && press.pointerId === e.pointerId) {
      finishButtonPress(button, 'up');
    }
  }, [finishButtonPress]);

  const handleButtonPointerCancel = useCallback((button: MouseButtonType, e: React.PointerEvent<HTMLButtonElement>) => {
    e.preventDefault();
    const press = buttonPressRef.current[button];
    if (press && press.pointerId === e.pointerId) {
      finishButtonPress(button, 'cancel');
    }
  }, [finishButtonPress]);

  // Dedicated Scroll Wheel Strip Handlers
  const updateScrollThumb = useCallback((clientY: number) => {
    const rect = scrollStripRectRef.current;
    if (!scrollThumbRef.current || rect.height <= 0) return;
    const relY = Math.max(16, Math.min(rect.height - 16, clientY - rect.top));
    scrollThumbRef.current.style.opacity = '1';
    scrollThumbRef.current.style.transform = `translate3d(-50%, ${relY - 22}px, 0)`;
  }, []);

  const handleScrollStripPointerDown = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.stopPropagation();

    try {
      e.currentTarget.setPointerCapture(e.pointerId);
    } catch {
      // Ignore if not supported
    }

    const rect = e.currentTarget.getBoundingClientRect();
    scrollStripRectRef.current = { top: rect.top, height: rect.height };
    scrollStripStateRef.current = {
      pointerId: e.pointerId,
      lastY: e.clientY,
      accumY: 0
    };

    if (scrollStripRef.current) {
      scrollStripRef.current.dataset.active = 'true';
    }
    updateScrollThumb(e.clientY);
  }, [updateScrollThumb]);

  const handleScrollStripPointerMove = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.stopPropagation();

    const strip = scrollStripStateRef.current;
    if (strip.pointerId !== e.pointerId) return;

    const dyRaw = e.clientY - strip.lastY;
    strip.lastY = e.clientY;
    updateScrollThumb(e.clientY);

    if (Math.abs(dyRaw) < 0.1) return;

    const naturalSign = stateRef.current.scrollDirection === 'natural' ? 1 : -1;
    strip.accumY += dyRaw * SCROLL_SCALE_FACTOR * stateRef.current.scrollSpeed * naturalSign;

    const sendDy = Math.trunc(strip.accumY);
    if (sendDy !== 0) {
      strip.accumY -= sendDy;
      wsClient.send('command', 'mouse.scroll', { dx: 0, dy: clampScroll(sendDy), precise: true });
    }
  }, [updateScrollThumb]);

  const handleScrollStripPointerEnd = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.stopPropagation();

    if (scrollStripStateRef.current.pointerId !== e.pointerId) return;
    scrollStripStateRef.current.pointerId = null;
    scrollStripStateRef.current.accumY = 0;
    resetScrollStripVisual();
  }, [resetScrollStripVisual]);

  const flushMouseMove = useCallback(() => {
    const sendDx = Math.round(pendingDxRef.current);
    const sendDy = Math.round(pendingDyRef.current);
    pendingDxRef.current = 0;
    pendingDyRef.current = 0;

    if (sendDx !== 0 || sendDy !== 0) {
      wsClient.send('command', 'mouse.move', { dx: sendDx, dy: sendDy });
    }
  }, []);

  // Pointer Down on Main Touchpad Surface
  const handlePointerDown = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    try {
      e.currentTarget.setPointerCapture(e.pointerId);
    } catch {
      // Ignore if not supported
    }

    // Cache rect geometry once on pointerdown to prevent forced reflow during continuous moves
    const rect = e.currentTarget.getBoundingClientRect();
    padRectRef.current = { left: rect.left, top: rect.top, width: rect.width, height: rect.height };

    const relX = e.clientX - rect.left;
    const relY = e.clientY - rect.top;

    stateRef.current.activePointers.set(e.pointerId, {
      startX: e.clientX,
      startY: e.clientY,
      lastX: e.clientX,
      lastY: e.clientY
    });

    const pointerCount = stateRef.current.activePointers.size;
    if (pointerCount === 1) {
      stateRef.current.startTime = Date.now();
      stateRef.current.hasMoved = false;
      stateRef.current.wasMultiTouch = false;
      stateRef.current.twoFingerRightClickFired = false;
      resetTwoFingerTracking();
    } else if (pointerCount === 2) {
      stateRef.current.wasMultiTouch = true;
      stateRef.current.twoFingerStartTime = Date.now();
      const pArray = Array.from(stateRef.current.activePointers.values());
      stateRef.current.lastTwoFingerCentroid = {
        x: (pArray[0].lastX + pArray[1].lastX) / 2,
        y: (pArray[0].lastY + pArray[1].lastY) / 2
      };
      stateRef.current.twoFingerAccumX = 0;
      stateRef.current.twoFingerAccumY = 0;
      stateRef.current.twoFingerTravel = 0;
    } else {
      stateRef.current.wasMultiTouch = true;
      resetTwoFingerTracking();
    }

    // Update DOM touch tracker directly without triggering React re-renders
    if (touchTrackerRef.current) {
      touchTrackerRef.current.style.transform = `translate3d(${relX}px, ${relY}px, 0)`;
      touchTrackerRef.current.style.opacity = pointerCount === 1 ? '1' : '0.45';
    }
  }, [resetTwoFingerTracking]);

  // Pointer Move on Touchpad Surface - High-Throughput Event Path
  const handlePointerMove = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    const ptr = stateRef.current.activePointers.get(e.pointerId);
    if (!ptr) return;

    const pointers = stateRef.current.activePointers;

    // 1 Finger -> Cursor movement
    if (pointers.size === 1) {
      if (touchTrackerRef.current) {
        const relX = e.clientX - padRectRef.current.left;
        const relY = e.clientY - padRectRef.current.top;
        touchTrackerRef.current.style.transform = `translate3d(${relX}px, ${relY}px, 0)`;
      }

      const dxRaw = e.clientX - ptr.lastX;
      const dyRaw = e.clientY - ptr.lastY;
      ptr.lastX = e.clientX;
      ptr.lastY = e.clientY;

      if (!stateRef.current.hasMoved) {
        const dist = Math.hypot(e.clientX - ptr.startX, e.clientY - ptr.startY);
        if (dist > 1.2) {
          stateRef.current.hasMoved = true;
        }
      }

      if (stateRef.current.hasMoved) {
        let dx = dxRaw * stateRef.current.sensitivity;
        let dy = dyRaw * stateRef.current.sensitivity;

        if (stateRef.current.acceleration) {
          const speed = Math.hypot(dxRaw, dyRaw);
          const mult = Math.min(Math.max(speed / 4, 1.0), 2.5);
          dx *= mult;
          dy *= mult;
        }

        // Sub-pixel Accumulation & Remainder Retention
        pendingDxRef.current += dx;
        pendingDyRef.current += dy;

        const sendDx = Math.trunc(pendingDxRef.current);
        const sendDy = Math.trunc(pendingDyRef.current);

        if (sendDx !== 0 || sendDy !== 0) {
          pendingDxRef.current -= sendDx;
          pendingDyRef.current -= sendDy;

          wsClient.send('command', 'mouse.move', { dx: sendDx, dy: sendDy });
        }
      }
    }
    // 2 Fingers -> Smooth Vertical + Horizontal Centroid Scrolling
    else if (pointers.size === 2) {
      ptr.lastX = e.clientX;
      ptr.lastY = e.clientY;

      const pArray = Array.from(pointers.values());
      const cx = (pArray[0].lastX + pArray[1].lastX) / 2;
      const cy = (pArray[0].lastY + pArray[1].lastY) / 2;

      if (!stateRef.current.lastTwoFingerCentroid) {
        stateRef.current.lastTwoFingerCentroid = { x: cx, y: cy };
        return;
      }

      const dxRaw = cx - stateRef.current.lastTwoFingerCentroid.x;
      const dyRaw = cy - stateRef.current.lastTwoFingerCentroid.y;
      stateRef.current.lastTwoFingerCentroid = { x: cx, y: cy };

      stateRef.current.twoFingerTravel += Math.hypot(dxRaw, dyRaw);
      if (stateRef.current.twoFingerTravel > 6) {
        stateRef.current.hasMoved = true;
      }

      if (!stateRef.current.hasMoved) return;

      const isNatural = stateRef.current.scrollDirection === 'natural';
      const dySign = isNatural ? 1 : -1;
      const dxSign = isNatural ? -1 : 1;

      stateRef.current.twoFingerAccumX += dxRaw * SCROLL_SCALE_FACTOR * stateRef.current.scrollSpeed * dxSign;
      stateRef.current.twoFingerAccumY += dyRaw * SCROLL_SCALE_FACTOR * stateRef.current.scrollSpeed * dySign;

      const sendDx = Math.trunc(stateRef.current.twoFingerAccumX);
      const sendDy = Math.trunc(stateRef.current.twoFingerAccumY);

      if (sendDx !== 0 || sendDy !== 0) {
        stateRef.current.twoFingerAccumX -= sendDx;
        stateRef.current.twoFingerAccumY -= sendDy;

        wsClient.send('command', 'mouse.scroll', {
          dx: clampScroll(sendDx),
          dy: clampScroll(sendDy),
          precise: true
        });
      }
    }
  }, []);

  // Re-anchor remaining pointer safely after any multi-touch lift or cancel
  const syncAfterPointerRemoved = useCallback(() => {
    const remainingCount = stateRef.current.activePointers.size;
    if (remainingCount !== 2) {
      resetTwoFingerTracking();
    } else {
      const pArray = Array.from(stateRef.current.activePointers.values());
      stateRef.current.lastTwoFingerCentroid = {
        x: (pArray[0].lastX + pArray[1].lastX) / 2,
        y: (pArray[0].lastY + pArray[1].lastY) / 2
      };
      stateRef.current.twoFingerAccumX = 0;
      stateRef.current.twoFingerAccumY = 0;
    }

    if (remainingCount === 1) {
      for (const remainingPtr of stateRef.current.activePointers.values()) {
        remainingPtr.startX = remainingPtr.lastX;
        remainingPtr.startY = remainingPtr.lastY;
      }
      stateRef.current.hasMoved = true;
    }

    if (remainingCount === 0) {
      stateRef.current.wasMultiTouch = false;
      stateRef.current.twoFingerRightClickFired = false;
      stateRef.current.hasMoved = false;
      if (touchTrackerRef.current) {
        touchTrackerRef.current.style.opacity = '0';
      }
    }
  }, [resetTwoFingerTracking]);

  // Pointer Up on Touchpad Surface (Instant 1-finger tap -> mouse.click, 2-finger tap -> right-click)
  const handlePointerUp = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    const countBeforeRemove = stateRef.current.activePointers.size;
    const ptr = stateRef.current.activePointers.get(e.pointerId);
    stateRef.current.activePointers.delete(e.pointerId);

    const totalDist = ptr ? Math.hypot(e.clientX - ptr.startX, e.clientY - ptr.startY) : 999;

    // 1-Finger Tap -> immediate left click (no 210ms delay; Windows handles rapid double-taps natively)
    if (countBeforeRemove === 1 && !stateRef.current.wasMultiTouch) {
      const elapsed = Date.now() - stateRef.current.startTime;
      if (totalDist < 10 && elapsed < 280) {
        vibrate(6);
        wsClient.send('command', 'mouse.click', { button: 'left', double: false });
      }
    }
    // 2-Finger Tap -> immediate right click
    else if (countBeforeRemove === 2 && !stateRef.current.twoFingerRightClickFired) {
      const elapsed = Date.now() - (stateRef.current.twoFingerStartTime || stateRef.current.startTime);
      if (stateRef.current.twoFingerTravel <= 8 && totalDist < 12 && elapsed < 300) {
        stateRef.current.twoFingerRightClickFired = true;
        vibrate(8);
        wsClient.send('command', 'mouse.click', { button: 'right', double: false });
      }
    }

    flushMouseMove();
    syncAfterPointerRemoved();
  }, [flushMouseMove, syncAfterPointerRemoved]);

  // Pointer Cancel on Touchpad Surface (never emit clicks!)
  const handlePointerCancel = useCallback((e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    stateRef.current.activePointers.delete(e.pointerId);
    pendingDxRef.current = 0;
    pendingDyRef.current = 0;
    syncAfterPointerRemoved();
  }, [syncAfterPointerRemoved]);

  const isScrollLeft = scrollSide === 'left';

  return (
    <div
      className="flex flex-col h-full w-full max-w-md mx-auto select-none overflow-hidden space-y-2"
      style={{ touchAction: 'none', userSelect: 'none', WebkitUserSelect: 'none', overscrollBehavior: 'none' }}
    >
      <div className="flex-1 flex flex-col overflow-hidden space-y-2">
        {/* Compact Top Utility Row */}
        <div className="flex items-center justify-between px-1 shrink-0">
          <div className="flex items-center gap-2 text-[11px] text-slate-400">
            <span className="font-semibold text-slate-200 tracking-wide">{t('tp.title')}</span>
            <span className="px-1.5 py-0.5 rounded-md bg-dark-800 border border-slate-700/70 text-[10px] font-mono text-slate-400">
              {scrollDirection === 'natural' ? t('tp.natural') : t('tp.classic')} • {scrollSpeed.toFixed(1)}x
            </span>
          </div>

          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={handleQuickPaste}
              className="px-2.5 py-2 rounded-xl text-[11px] font-semibold bg-dark-800 hover:bg-slate-700 text-cyan-300 border border-slate-700 flex items-center gap-1 transition-colors active:scale-95"
              title={t('tp.pasteClipboardAria')}
              aria-label={t('tp.pasteClipboardAria')}
            >
              <ClipboardPaste className="w-3.5 h-3.5" />
              <span>{pasteFeedback ?? t('tp.pasteClipboard')}</span>
            </button>

            <button
              type="button"
              onClick={() => {
                vibrate(6);
                setShowGestureHelp(!showGestureHelp);
                if (showSettings) setShowSettings(false);
              }}
              className={`p-2 rounded-xl text-xs border transition-colors ${
                showGestureHelp
                  ? 'bg-brand-500/20 text-brand-400 border-brand-500/40'
                  : 'bg-dark-800 text-slate-400 border-slate-700 hover:text-white'
              }`}
              title={t('tp.gestureGuide')}
              aria-label={t('tp.gestureGuide')}
            >
              <HelpCircle className="w-4 h-4" />
            </button>

            <button
              type="button"
              onClick={() => {
                vibrate(6);
                setShowSettings(!showSettings);
                if (showGestureHelp) setShowGestureHelp(false);
              }}
              className={`p-2 rounded-xl text-xs border transition-colors ${
                showSettings
                  ? 'bg-brand-500/20 text-brand-400 border-brand-500/40'
                  : 'bg-dark-800 text-slate-400 border-slate-700 hover:text-white'
              }`}
              title={t('tp.settings')}
              aria-label={t('tp.settings')}
            >
              <Sliders className="w-4 h-4" />
            </button>
          </div>
        </div>

        {/* Gesture Guide Drawer */}
        {showGestureHelp && (
          <div className="bg-dark-800/95 backdrop-blur-md rounded-2xl p-3.5 border border-brand-500/30 space-y-2.5 shrink-0 animate-fadeIn">
            <div className="flex items-center justify-between">
              <span className="text-xs font-bold text-brand-400 uppercase tracking-wider">{t('tp.gesturesTitle')}</span>
              <button
                type="button"
                onClick={() => setShowGestureHelp(false)}
                className="text-slate-400 hover:text-white text-xs px-2 py-0.5 rounded-lg bg-dark-700/60"
              >
                {t('common.close')}
              </button>
            </div>
            <div className="grid grid-cols-2 gap-2 text-[11px] text-slate-300">
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gMoveTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gMoveDesc')}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gTapTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gTapDesc')}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gScrollTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gScrollDesc')}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gRightTapTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gRightTapDesc')}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gStripTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gStripDesc', { side: scrollSide === 'left' ? t('tp.sideLeft') : t('tp.sideRight') })}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50">
                <div className="font-semibold text-white">{t('tp.gHoldTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gHoldDesc')}</div>
              </div>
              <div className="bg-dark-900/60 p-2 rounded-xl border border-slate-700/50 col-span-2">
                <div className="font-semibold text-white">{t('tp.gDragLockTitle')}</div>
                <div className="text-slate-400 text-[10px]">{t('tp.gDragLockDesc')}</div>
              </div>
            </div>
          </div>
        )}

        {/* Settings Drawer */}
        {showSettings && (
          <div className="bg-dark-800/95 backdrop-blur-md rounded-2xl p-4 border border-slate-700/80 space-y-3 shrink-0 animate-fadeIn">
            <div className="flex items-center justify-between text-xs font-semibold text-slate-300">
              <span>{t('tp.sensitivity', { val: sensitivity.toFixed(1) })}</span>
              <input
                type="range"
                min="0.5"
                max="3.5"
                step="0.1"
                value={sensitivity}
                onChange={(e) => {
                  const val = parseFloat(e.target.value);
                  setSensitivity(val);
                  localStorage.setItem('touchpad_sensitivity', val.toString());
                }}
                className="w-32 accent-brand-500"
              />
            </div>

            <div className="flex items-center justify-between text-xs text-slate-300">
              <span>{t('tp.acceleration')}</span>
              <input
                type="checkbox"
                checked={acceleration}
                onChange={(e) => {
                  setAcceleration(e.target.checked);
                  localStorage.setItem('touchpad_acceleration', e.target.checked.toString());
                }}
                className="accent-brand-500 w-4 h-4 rounded"
              />
            </div>

            <div className="flex items-center justify-between text-xs font-semibold text-slate-300">
              <span>{t('tp.scrollSpeed', { val: scrollSpeed.toFixed(1) })}</span>
              <input
                type="range"
                min="0.5"
                max="3.0"
                step="0.1"
                value={scrollSpeed}
                onChange={(e) => {
                  const val = parseFloat(e.target.value);
                  setScrollSpeed(val);
                  localStorage.setItem('touchpad_scroll_speed', val.toString());
                }}
                className="w-32 accent-brand-500"
              />
            </div>

            <div className="flex items-center justify-between text-xs text-slate-300">
              <span>{t('tp.scrollDirection')}</span>
              <div className="grid grid-cols-2 gap-1 bg-dark-900 p-0.5 rounded-lg border border-slate-700/80">
                {(['natural', 'classic'] as ScrollDirection[]).map((dir) => (
                  <button
                    key={dir}
                    type="button"
                    onClick={() => {
                      vibrate(6);
                      setScrollDirection(dir);
                      localStorage.setItem('touchpad_scroll_direction', dir);
                    }}
                    className={`px-2.5 py-1 rounded-md text-[11px] font-semibold transition-colors ${
                      scrollDirection === dir
                        ? 'bg-brand-500 text-white'
                        : 'text-slate-400 hover:text-white'
                    }`}
                  >
                    {dir === 'natural' ? t('tp.natural') : t('tp.classic')}
                  </button>
                ))}
              </div>
            </div>

            <div className="flex items-center justify-between text-xs text-slate-300">
              <span>{t('tp.scrollSide')}</span>
              <div className="grid grid-cols-2 gap-1 bg-dark-900 p-0.5 rounded-lg border border-slate-700/80">
                {(['left', 'right'] as ScrollSide[]).map((side) => (
                  <button
                    key={side}
                    type="button"
                    onClick={() => {
                      vibrate(6);
                      setScrollSide(side);
                      localStorage.setItem('touchpad_scroll_side', side);
                    }}
                    className={`px-2.5 py-1 rounded-md text-[11px] font-semibold transition-colors ${
                      scrollSide === side
                        ? 'bg-brand-500 text-white'
                        : 'text-slate-400 hover:text-white'
                    }`}
                  >
                    {side === 'left' ? t('tp.sideLeftLabel') : t('tp.sideRightLabel')}
                  </button>
                ))}
              </div>
            </div>

            <div className="flex items-center justify-between pt-2 border-t border-slate-700/50">
              <span className="text-[11px] text-slate-400">{t('tp.restoreDefaults')}</span>
              <button
                type="button"
                onClick={handleResetSettings}
                className="px-2.5 py-1 text-xs rounded-lg bg-dark-700 hover:bg-dark-600 text-slate-300 flex items-center gap-1.5 transition-colors border border-slate-600/50"
              >
                <RotateCcw className="w-3 h-3 text-slate-400" />
                {t('tp.resetDefaults')}
              </button>
            </div>
          </div>
        )}

        {/* Pulsing Active Drag Lock Banner (1-Tap Release) */}
        {isDragLocked && (
          <button
            type="button"
            onClick={releaseDragLock}
            className="w-full shrink-0 py-2 px-3 rounded-xl bg-rose-500 hover:bg-rose-400 active:scale-[0.99] text-white text-xs font-bold tracking-wide flex items-center justify-center gap-2 shadow-lg shadow-rose-500/30 animate-pulse transition-all"
          >
            <Unlock className="w-3.5 h-3.5" />
            <span>{t('tp.dragLockedBanner')}</span>
          </button>
        )}

        {/* Main Touchpad Surface + Inset 44px Scroll Wheel Strip */}
        <div className="flex-1 w-full relative overflow-hidden rounded-3xl">
          <div
            ref={touchpadRef}
            onPointerDown={handlePointerDown}
            onPointerMove={handlePointerMove}
            onPointerUp={handlePointerUp}
            onPointerCancel={handlePointerCancel}
            onContextMenu={(e) => e.preventDefault()}
            style={{
              touchAction: 'none',
              userSelect: 'none',
              WebkitUserSelect: 'none',
              WebkitTouchCallout: 'none',
              overscrollBehavior: 'none'
            }}
            className="w-full h-full bg-dark-800/80 active:bg-dark-800 rounded-3xl border border-slate-700/80 shadow-2xl flex flex-col items-center justify-center relative touch-none select-none overflow-hidden cursor-crosshair"
          >
            {/* Direct GPU Hardware-Accelerated Touch Tracker Indicator (Zero React Re-render) */}
            <div
              ref={touchTrackerRef}
              className="absolute w-12 h-12 rounded-full border-2 border-brand-400/80 bg-brand-500/20 pointer-events-none -translate-x-1/2 -translate-y-1/2 opacity-0 transition-opacity duration-150 shadow-lg shadow-brand-500/30 will-change-transform"
              style={{ left: 0, top: 0, transform: 'translate3d(-9999px, -9999px, 0)' }}
            />

            {/* Center Guide Label */}
            <div className={`text-center pointer-events-none opacity-45 select-none ${isScrollLeft ? 'pl-16 pr-6' : 'pr-16 pl-6'}`}>
              <p className="text-sm font-semibold text-slate-300 tracking-wide">{t('tp.title')}</p>
              <p className="text-[11px] text-slate-400 mt-1">{t('tp.guideLine1')}</p>
              <p className="text-[10px] text-slate-500 mt-0.5">{t('tp.guideLine2')}</p>
            </div>
          </div>

          {/* Dedicated 44px Textured Vertical Scroll Wheel Strip (Inset 10px from edge to avoid iOS edge-swipe) */}
          <div
            ref={scrollStripRef}
            data-active="false"
            onPointerDown={handleScrollStripPointerDown}
            onPointerMove={handleScrollStripPointerMove}
            onPointerUp={handleScrollStripPointerEnd}
            onPointerCancel={handleScrollStripPointerEnd}
            onLostPointerCapture={handleScrollStripPointerEnd}
            onContextMenu={(e) => e.preventDefault()}
            role="slider"
            aria-label={t('tp.scrollAria')}
            aria-orientation="vertical"
            aria-valuemin={-100}
            aria-valuemax={100}
            aria-valuenow={0}
            style={{
              touchAction: 'none',
              userSelect: 'none',
              WebkitUserSelect: 'none',
              WebkitTouchCallout: 'none',
              [isScrollLeft ? 'left' : 'right']: '10px',
              backgroundImage: 'repeating-linear-gradient(to bottom, rgba(148,163,184,0.18) 0px, rgba(148,163,184,0.18) 1px, transparent 1px, transparent 14px)'
            }}
            className="group absolute top-3 bottom-3 w-[44px] rounded-2xl border border-slate-600/80 bg-dark-900/85 shadow-inner flex flex-col items-center justify-between py-3 overflow-hidden cursor-ns-resize transition-colors data-[active=true]:border-brand-400 data-[active=true]:bg-brand-950/50 data-[active=true]:shadow-[0_0_16px_rgba(56,189,248,0.28)]"
          >
            {/* Active Thumb Position Feedback Pill (Zero React Re-renders) */}
            <div
              ref={scrollThumbRef}
              className="pointer-events-none absolute top-0 left-1/2 w-8 h-11 rounded-xl bg-brand-400/25 border border-brand-400/70 shadow-md shadow-brand-500/30 opacity-0 transition-opacity duration-150 will-change-transform"
              style={{ transform: 'translate3d(-50%, 0px, 0)' }}
            />

            <ChevronUp className="w-4 h-4 text-slate-400 group-data-[active=true]:text-brand-300 relative z-10 pointer-events-none" />
            <span className="relative z-10 px-1 py-1 rounded-md bg-dark-900/80 text-[8px] font-mono font-bold tracking-widest uppercase [writing-mode:vertical-lr] rotate-180 text-slate-300/90 group-data-[active=true]:text-brand-200 pointer-events-none">
              {t('tp.scrollLabel')}
            </span>
            <ChevronDown className="w-4 h-4 text-slate-400 group-data-[active=true]:text-brand-300 relative z-10 pointer-events-none" />
          </div>
        </div>

        {/* One-Handed Thumb-Zone Quick Controls (Drag Lock + Double Click) */}
        <div className="grid grid-cols-2 gap-2 shrink-0 select-none">
          <button
            type="button"
            onClick={toggleDragLock}
            className={`h-11 rounded-xl text-xs font-semibold flex items-center justify-center gap-1.5 transition-all active:scale-[0.98] ${
              isDragLocked
                ? 'bg-rose-500 text-white border border-rose-400 shadow-lg shadow-rose-500/30 ring-2 ring-rose-400/50'
                : 'bg-dark-800 text-slate-200 border border-slate-700/80 hover:bg-slate-700'
            }`}
          >
            {isDragLocked ? <Lock className="w-3.5 h-3.5" /> : <Move className="w-3.5 h-3.5 text-slate-400" />}
            <span>{isDragLocked ? t('tp.dragLockOn') : t('tp.dragLock')}</span>
          </button>

          <button
            type="button"
            onClick={handleDoubleClickButton}
            className="h-11 rounded-xl text-xs font-semibold bg-dark-800 text-slate-200 border border-slate-700/80 hover:bg-slate-700 active:scale-[0.98] flex items-center justify-center gap-1.5 transition-all"
          >
            <MousePointerClick className="w-3.5 h-3.5 text-brand-400" />
            <span>{t('tp.doubleClick')}</span>
          </button>
        </div>

        {/* Bottom Physical Mouse Buttons (Tap = click on release, Hold 280ms = mouse.down) */}
        <div className="h-16 w-full grid grid-cols-2 gap-2 shrink-0 select-none">
          <button
            type="button"
            onTouchStart={(e) => handleButtonTouchStart('left', e)}
            onPointerDown={(e) => handleButtonPointerDown('left', e)}
            onPointerUp={(e) => handleButtonPointerUp('left', e)}
            onPointerCancel={(e) => handleButtonPointerCancel('left', e)}
            onContextMenu={(e) => e.preventDefault()}
            style={{ touchAction: 'none', WebkitUserSelect: 'none', userSelect: 'none', WebkitTouchCallout: 'none' }}
            className={`h-full rounded-2xl border font-semibold text-sm transition-all shadow-md flex flex-col items-center justify-center gap-0.5 select-none ${
              isLeftHeld
                ? 'bg-brand-500 text-white border-brand-300 shadow-lg shadow-brand-500/40 ring-2 ring-brand-300/80 scale-[0.98]'
                : isLeftPressed
                ? 'bg-brand-500/20 text-white border-brand-400/70 scale-[0.99]'
                : 'bg-dark-800 hover:bg-dark-700 text-slate-200 border-slate-700/70'
            }`}
          >
            <div className="flex items-center gap-2">
              <span className={`w-2 h-2 rounded-full transition-colors ${isLeftHeld ? 'bg-white animate-pulse' : isLeftPressed ? 'bg-brand-400' : 'bg-slate-500'}`} />
              <span>{isLeftHeld ? t('tp.leftHolding') : t('tp.leftClick')}</span>
            </div>
            {isLeftHeld && (
              <span className="text-[9px] font-mono uppercase tracking-wider px-1.5 py-0.5 rounded bg-white/20 text-white leading-none">
                {t('tp.holdActive')}
              </span>
            )}
          </button>

          <button
            type="button"
            onTouchStart={(e) => handleButtonTouchStart('right', e)}
            onPointerDown={(e) => handleButtonPointerDown('right', e)}
            onPointerUp={(e) => handleButtonPointerUp('right', e)}
            onPointerCancel={(e) => handleButtonPointerCancel('right', e)}
            onContextMenu={(e) => e.preventDefault()}
            style={{ touchAction: 'none', WebkitUserSelect: 'none', userSelect: 'none', WebkitTouchCallout: 'none' }}
            className={`h-full rounded-2xl border font-semibold text-sm transition-all shadow-md flex flex-col items-center justify-center gap-0.5 select-none ${
              isRightHeld
                ? 'bg-brand-500 text-white border-brand-300 shadow-lg shadow-brand-500/40 ring-2 ring-brand-300/80 scale-[0.98]'
                : isRightPressed
                ? 'bg-brand-500/20 text-white border-brand-400/70 scale-[0.99]'
                : 'bg-dark-800 hover:bg-dark-700 text-slate-200 border-slate-700/70'
            }`}
          >
            <div className="flex items-center gap-2">
              <span className={`w-2 h-2 rounded-full transition-colors ${isRightHeld ? 'bg-white animate-pulse' : isRightPressed ? 'bg-brand-400' : 'bg-slate-500'}`} />
              <span>{isRightHeld ? t('tp.rightHolding') : t('tp.rightClick')}</span>
            </div>
            {isRightHeld && (
              <span className="text-[9px] font-mono uppercase tracking-wider px-1.5 py-0.5 rounded bg-white/20 text-white leading-none">
                {t('tp.holdActive')}
              </span>
            )}
          </button>
        </div>
      </div>
    </div>
  );
};
