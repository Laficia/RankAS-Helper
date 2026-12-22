import { MotionConfig } from 'motion/react';
import { useEffect, useState } from 'react';
import { invoke, isDalamudHost, useDalamudChannel, useDalamudTheme } from '@/sdk/dalamud';
import type { RouteId, WebUiPrefs } from '@/sdk/types';
import { CounterView } from '@/views/CounterView';
import { FinderView } from '@/views/FinderView';
import { HubView } from '@/views/HubView';
import { MacroBarView, MacroView } from '@/views/MacroView';
import { MapView } from '@/views/MapView';
import { PointsView } from '@/views/PointsView';
import { SpawnsView } from '@/views/SpawnsView';
import { TrainView } from '@/views/TrainView';

const DEFAULT_PREFS: WebUiPrefs = {
  themeMode: 'auto',
  accentPreset: 'glacier',
  blurScale: 1,
  glassOpacity: 1,
  reducedMotion: false,
};

function readRouteFromHash(): RouteId {
  const raw = window.location.hash.replace(/^#\/?/, '').trim().toLowerCase();
  const valid: RouteId[] = ['hub', 'train-a', 'train-s', 'map', 'finder', 'macro', 'macro-bar', 'points', 'counter', 'spawns'];
  return valid.includes(raw as RouteId) ? (raw as RouteId) : 'train-a';
}

export function App() {
  const hostPrefs = useDalamudChannel<WebUiPrefs>('rankas.prefs', DEFAULT_PREFS);
  const dalamudTheme = useDalamudTheme();
  const [route, setRoute] = useState<RouteId>(readRouteFromHash);
  const [localPrefs, setLocalPrefs] = useState<WebUiPrefs>(hostPrefs);

  useEffect(() => {
    setLocalPrefs(hostPrefs);
  }, [hostPrefs.themeMode, hostPrefs.accentPreset, hostPrefs.blurScale, hostPrefs.glassOpacity, hostPrefs.reducedMotion]);

  useEffect(() => {
    const onHash = () => setRoute(readRouteFromHash());
    window.addEventListener('hashchange', onHash);
    if (!isDalamudHost()) {
      document.documentElement.classList.add('lg-standalone');
    }
    return () => window.removeEventListener('hashchange', onHash);
  }, []);

  useEffect(() => {
    const root = document.documentElement;
    const resolvedTheme = localPrefs.themeMode === 'auto'
      ? (dalamudTheme.colorScheme === 'light' ? 'light' : 'dark')
      : localPrefs.themeMode;
    root.setAttribute('data-dalamud-theme', resolvedTheme);
    root.setAttribute('data-lg-accent', localPrefs.accentPreset);
    root.style.setProperty('--lg-blur-scale', String(localPrefs.blurScale));
    root.style.setProperty('--lg-glass-opacity', String(localPrefs.glassOpacity));
  }, [localPrefs, dalamudTheme.colorScheme]);

  const handlePrefsChange = (patch: Partial<WebUiPrefs>) => {
    const next = { ...localPrefs, ...patch };
    setLocalPrefs(next);
    invoke('rankas.prefs.set', next).catch(() => {});
  };

  const handleNavigate = (next: RouteId) => {
    if (!isDalamudHost()) {
      window.location.hash = `#${next}`;
      setRoute(next);
    }
  };

  return (
    <MotionConfig reducedMotion={localPrefs.reducedMotion ? 'always' : 'user'}>
      {route === 'hub' && <HubView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'train-a' && <TrainView rank="A" prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'train-s' && <TrainView rank="S" prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'map' && <MapView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'finder' && <FinderView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'macro' && <MacroView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'macro-bar' && <MacroBarView prefs={localPrefs} />}
      {route === 'points' && <PointsView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'counter' && <CounterView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
      {route === 'spawns' && <SpawnsView prefs={localPrefs} onPrefsChange={handlePrefsChange} onNavigate={handleNavigate} />}
    </MotionConfig>
  );
}
