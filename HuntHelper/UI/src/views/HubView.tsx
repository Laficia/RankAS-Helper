import {
  Compass,
  Crosshair,
  Flame,
  Map as MapIcon,
  MessageSquareCode,
  Navigation,
  Radio,
  Sparkles,
  Timer,
} from 'lucide-react';
import { motion } from 'motion/react';
import { GlassWindowShell, SPRING_LIQUID, cn } from '@/components/glass/GlassPrimitives';
import { invoke, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_HUB } from '@/sdk/mockData';
import type { HubSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

const APPS: { id: RouteId; label: string; cmd: string; color: string; icon: typeof Flame }[] = [
  { id: 'train-a', label: 'A 怪车序', cmd: '/hht', color: 'from-rose-400 to-orange-500', icon: Crosshair },
  { id: 'train-s', label: 'S 怪带车', cmd: '/hhs', color: 'from-amber-400 to-orange-500', icon: Flame },
  { id: 'map', label: '狩猎地图', cmd: '/hh', color: 'from-sky-400 to-blue-600', icon: MapIcon },
  { id: 'finder', label: '自动巡点', cmd: '/hht finder', color: 'from-emerald-400 to-teal-600', icon: Navigation },
  { id: 'points', label: '点位中心', cmd: '/hhafk', color: 'from-violet-400 to-fuchsia-600', icon: Radio },
  { id: 'macro', label: '报点宏', cmd: '/hht macro', color: 'from-indigo-400 to-blue-500', icon: MessageSquareCode },
  { id: 'counter', label: '计数计时', cmd: '/hhc', color: 'from-cyan-400 to-sky-600', icon: Timer },
  { id: 'spawns', label: '刷新点', cmd: '/hhr', color: 'from-pink-400 to-rose-600', icon: Compass },
];

export function HubView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const hub = useDalamudChannel<HubSnapshot>('rankas.hub', MOCK_HUB);
  const openMap: Record<string, boolean> = hub.openRoutes ?? {};

  return (
    <GlassWindowShell
      route="hub"
      title="RankA/S Helper"
      subtitle="Liquid Glass"
      icon={<Sparkles className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      showNav={false}
      footerLeft="点击图标打开或切换对应浮窗 · /hhweb 随时唤出"
    >
      <div className="grid h-full grid-cols-4 gap-2 sm:grid-cols-8">
        {APPS.map((app) => {
          const Icon = app.icon;
          const openKey = app.id === 'train-a' ? 'trainA' : app.id === 'train-s' ? 'trainS' : app.id;
          const isOpen = Boolean(openMap[openKey]);
          return (
            <motion.button
              key={app.id}
              type="button"
              whileHover={{ y: -2, scale: 1.03 }}
              whileTap={{ scale: 0.94 }}
              transition={SPRING_LIQUID}
              data-dalamud-interactive=""
              onClick={() => {
                onNavigate(app.id);
                invoke('rankas.openRoute', { route: app.id, toggle: true }).catch(() => {});
              }}
              className={cn(
                'lg-card lg-card-hover flex flex-col items-center justify-center gap-1.5 rounded-[18px] p-2 text-center cursor-pointer',
                isOpen && 'ring-1 ring-[var(--lg-accent)]',
              )}
            >
              <div
                className={cn(
                  'relative flex size-9 items-center justify-center rounded-[13px] bg-gradient-to-br text-white shadow-md',
                  app.color,
                )}
              >
                <Icon className="size-4.5 drop-shadow" />
                {isOpen && (
                  <span className="absolute -top-0.5 -right-0.5 size-2.5 rounded-full border border-white/80 bg-emerald-400 shadow-[0_0_8px_#34d399]" />
                )}
              </div>
              <div className="truncate text-[11px] font-semibold text-[var(--lg-text)]">{app.label}</div>
              <div className="font-mono text-[9.5px] text-[var(--lg-text-muted)]">{app.cmd}</div>
            </motion.button>
          );
        })}
      </div>
    </GlassWindowShell>
  );
}
