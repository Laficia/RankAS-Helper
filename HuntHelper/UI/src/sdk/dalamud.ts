import { useEffect, useMemo, useRef, useSyncExternalStore } from 'react';

export interface DalamudWindowState {
  readonly isOpen: boolean;
  readonly isVisible: boolean;
  readonly isTopMost: boolean;
  readonly isPinned: boolean;
  readonly isClickthrough: boolean;
  readonly isFocused: boolean;
}

export interface DalamudThemeTokens {
  readonly colorScheme: string;
  readonly accent: string;
  readonly scale: number;
}

interface DalamudChannelApi<T> {
  getSnapshot: () => T | undefined;
  subscribe: (listener: () => void) => () => void;
}

interface DalamudRuntimeApi {
  readonly window?: {
    getSnapshot: () => DalamudWindowState;
    subscribe: (listener: () => void) => () => void;
    setTopMost: (v: boolean) => void;
    setPinned: (v: boolean) => void;
    setClickthrough: (v: boolean) => void;
    close: () => void;
  };
  readonly theme?: {
    getSnapshot: () => DalamudThemeTokens;
    subscribe: (listener: () => void) => () => void;
  };
  readonly events?: {
    listen: <T = unknown>(name: string, fn: (payload: T) => void) => () => void;
    emit: (name: string, payload?: unknown) => void;
  };
  readonly channel?: <T = unknown>(name: string, opts?: { initialValue?: T }) => DalamudChannelApi<T>;
  readonly invoke?: <T = unknown>(cmd: string, payload?: unknown) => Promise<T>;
  readonly resourceUrl?: (path: string) => string;
  readonly refreshRegions?: () => void;
}

declare global {
  interface Window {
    dalamud?: DalamudRuntimeApi;
  }
}

const FALLBACK_WIN: DalamudWindowState = Object.freeze({
  isOpen: true,
  isVisible: true,
  isTopMost: false,
  isPinned: false,
  isClickthrough: false,
  isFocused: true,
});

const FALLBACK_THEME: DalamudThemeTokens = Object.freeze({
  colorScheme: 'dark',
  accent: '#0a84ff',
  scale: 1,
});

export function isDalamudHost(): boolean {
  return typeof window !== 'undefined' && Boolean(window.dalamud?.invoke);
}

export function syncDalamudRegions(): void {
  if (typeof window !== 'undefined') {
    window.dalamud?.refreshRegions?.();
  }
}

export function resourceUrl(path: string): string {
  const clean = String(path || '').replace(/^\/+/, '');
  if (typeof window !== 'undefined' && window.dalamud?.resourceUrl) {
    return window.dalamud.resourceUrl(clean);
  }
  return `https://dalamud.local/res/${clean}`;
}

export function invoke<T = unknown>(command: string, payload?: unknown): Promise<T> {
  const runtime = typeof window !== 'undefined' ? window.dalamud : undefined;
  if (!runtime?.invoke) {
    return Promise.resolve({ ok: true, preview: true } as T);
  }
  return runtime.invoke<T>(command, payload);
}

export function useDalamudWindow(): DalamudWindowState {
  return useSyncExternalStore(
    (cb) => window.dalamud?.window?.subscribe(cb) ?? (() => {}),
    () => window.dalamud?.window?.getSnapshot() ?? FALLBACK_WIN,
    () => FALLBACK_WIN,
  );
}

export function useDalamudTheme(): DalamudThemeTokens {
  return useSyncExternalStore(
    (cb) => window.dalamud?.theme?.subscribe(cb) ?? (() => {}),
    () => window.dalamud?.theme?.getSnapshot() ?? FALLBACK_THEME,
    () => FALLBACK_THEME,
  );
}

export function useDalamudChannel<T>(name: string, fallback: T): T {
  const fallbackRef = useRef(fallback);
  fallbackRef.current = fallback;

  const ch = useMemo(() => {
    if (typeof window !== 'undefined' && window.dalamud?.channel) {
      return window.dalamud.channel<T>(name, { initialValue: fallbackRef.current });
    }
    return null;
  }, [name]);

  const value = useSyncExternalStore(
    (cb) => ch?.subscribe(cb) ?? (() => {}),
    () => ch?.getSnapshot(),
    () => fallbackRef.current,
  );

  return value ?? fallback;
}

export function useDalamudEvent<T = unknown>(name: string, handler: (payload: T) => void): void {
  const ref = useRef(handler);
  ref.current = handler;
  useEffect(() => {
    return window.dalamud?.events?.listen<T>(name, (p) => ref.current(p)) ?? (() => {});
  }, [name]);
}
