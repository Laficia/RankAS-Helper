import { MapPin, RotateCcw, Timer } from 'lucide-react';
import {
  GlassBadge,
  GlassButton,
  GlassCard,
  GlassEmpty,
  GlassSwitch,
  GlassWindowShell,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_COUNTER } from '@/sdk/mockData';
import type { CounterSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

export function CounterView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<CounterSnapshot>('rankas.counter', MOCK_COUNTER);

  const act = (action: string, extra: Record<string, unknown> = {}) =>
    invoke('rankas.counter', { action, ...extra }).catch(() => {});

  return (
    <GlassWindowShell
      route="counter"
      title="计数与危命计时"
      subtitle={snap.zoneName || '当前地图'}
      icon={<Timer className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <GlassButton variant="glass" size="xs" onClick={() => act('reset')}>
          <RotateCcw className="size-3" />重置
        </GlassButton>
      }
      footerLeft={snap.note}
      footerRight={
        <GlassSwitch
          checked={snap.countInBackground}
          onChange={(v) => act('background', { value: v })}
        />
      }
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
        {snap.mode === 'nunyunuwi' ? (
          <>
            <GlassCard className="flex items-center justify-between">
              <div>
                <div className="text-[10.5px] text-[var(--lg-text-muted)]">
                  窗口 {snap.startTime} – {snap.endTime}
                </div>
                <div className={cn('font-mono text-2xl font-bold tracking-tight', snap.countdownUrgent ? 'text-emerald-300' : 'text-[var(--lg-text)]')}>
                  {snap.countdown}
                </div>
              </div>
              <GlassBadge tone={snap.countdownUrgent ? 'success' : 'accent'}>努纽努维倒计时</GlassBadge>
            </GlassCard>
            {snap.lastFailed && (
              <GlassCard className="border-rose-400/35 bg-rose-500/16 whitespace-pre-wrap text-[11px] text-rose-100">
                {snap.lastFailed}
              </GlassCard>
            )}
            <GlassCard className="space-y-1.5">
              <div className="text-xs font-semibold">当前危命任务</div>
              {(snap.fates ?? []).length === 0 ? (
                <div className="py-4 text-center text-[11px] text-[var(--lg-text-muted)]">暂无进行中危命</div>
              ) : (
                (snap.fates ?? []).map((f) => (
                  <button
                    key={f.id}
                    type="button"
                    data-dalamud-interactive=""
                    onClick={() => act('open-fate', { fateId: f.id })}
                    className="flex w-full items-center justify-between gap-2 rounded-xl border border-white/10 bg-white/5 px-2.5 py-1.5 text-left text-xs transition hover:bg-white/12 cursor-pointer"
                  >
                    <div className="min-w-0 truncate">
                      <MapPin className="mr-1 inline size-3 opacity-60" />
                      <span className="font-medium">{f.name}</span>
                      <span className="ml-1.5 text-[10.5px] text-[var(--lg-text-muted)]">{f.progress}% · {f.state}</span>
                    </div>
                    <GlassBadge tone={f.severity === 'danger' ? 'danger' : f.severity === 'warn' ? 'warn' : 'neutral'} className="font-mono">
                      {f.timeText}
                    </GlassBadge>
                  </button>
                ))
              )}
            </GlassCard>
          </>
        ) : (snap.rows ?? []).length > 0 ? (
          <GlassCard className="space-y-1.5">
            {(snap.rows ?? []).map((r) => (
              <div key={r.name} className="flex items-center justify-between rounded-xl border border-white/10 bg-white/5 px-3 py-2 text-xs">
                <span className="font-medium">{r.name}</span>
                <span className="font-mono text-base font-bold text-[var(--lg-accent)]">{r.count}</span>
              </div>
            ))}
          </GlassCard>
        ) : (
          <GlassEmpty icon={<Timer className="size-5" />} title="暂无当前地图计数器" desc={snap.note} />
        )}
      </div>
    </GlassWindowShell>
  );
}
