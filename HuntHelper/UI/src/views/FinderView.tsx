import { Navigation, Pause, Play, RefreshCw, Settings2, Square } from 'lucide-react';
import { useState } from 'react';
import {
  GlassBadge,
  GlassButton,
  GlassCard,
  GlassSegmented,
  GlassSlider,
  GlassSwitch,
  GlassWindowShell,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_FINDER } from '@/sdk/mockData';
import type { FinderSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

export function FinderView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<FinderSnapshot>('rankas.finder', MOCK_FINDER);
  const [optsOpen, setOptsOpen] = useState(false);

  const send = (key: string, value: string | boolean | number = '') =>
    invoke('rankas.finder', { key, value: typeof value === 'boolean' ? (value ? 'True' : 'False') : String(value) }).catch(() => {});

  // Recording Selection Mode
  if (snap.recording) {
    const rec = snap.recording;
    const dcWorlds = rec.worlds.filter((w) => !rec.dataCenter || w.dc === rec.dataCenter);
    return (
      <GlassWindowShell
        route="finder"
        title="手动录制 A 怪范围"
        icon={<Navigation className="size-3.5" />}
        prefs={prefs}
        onPrefsChange={onPrefsChange}
        onNavigate={onNavigate}
        footerLeft={rec.status}
      >
        <div className="flex min-h-0 flex-1 flex-col gap-2.5">
          <GlassCard className="space-y-2">
            <div className="text-xs font-semibold">选择录制版本</div>
            <GlassSegmented
              id="rec-ver"
              value={rec.version}
              onChange={(v) => send('record-version', v)}
              options={[7, 6, 5, 4, 3, 2].map((v) => ({ value: v, label: `${v}.0` }))}
            />
          </GlassCard>
          <GlassCard className="flex min-h-0 flex-1 flex-col gap-2">
            <div className="flex items-center justify-between gap-2">
              <div className="flex flex-wrap gap-1">
                {snap.dataCenters.map((dc) => (
                  <GlassButton key={dc} size="xs" variant={rec.dataCenter === dc ? 'primary' : 'subtle'} onClick={() => send('record-dc', dc)}>
                    {dc}
                  </GlassButton>
                ))}
              </div>
              <GlassButton size="xs" variant="subtle" onClick={() => send('record-clear')}>清空</GlassButton>
            </div>
            <div className="grid grid-cols-3 gap-1.5 overflow-y-auto sm:grid-cols-4">
              {dcWorlds.map((w) => (
                <button
                  key={w.id}
                  type="button"
                  data-dalamud-interactive=""
                  onClick={() => send('record-world', w.id)}
                  className={cn(
                    'rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                    w.selected ? 'lg-lens-active border-white/40' : 'border-white/12 bg-white/5 text-[var(--lg-text-secondary)] hover:bg-white/12',
                  )}
                >
                  {w.name}
                </button>
              ))}
            </div>
          </GlassCard>
          <div className="flex shrink-0 items-center justify-end gap-2">
            <GlassButton variant="subtle" onClick={() => send('record-cancel')}>取消</GlassButton>
            <GlassButton variant="glass" onClick={() => send('record-local')}>仅本服</GlassButton>
            <GlassButton variant="primary" disabled={!rec.canStart} onClick={() => send('record-start')}>开始录制</GlassButton>
          </div>
        </div>
      </GlassWindowShell>
    );
  }

  const dcWorlds = snap.worlds.filter((w) => !snap.currentDc || w.dc === snap.currentDc);

  return (
    <GlassWindowShell
      route="finder"
      title="A 怪自动巡点"
      subtitle={snap.active ? (snap.paused ? '已暂停' : '运行中') : '就绪'}
      icon={<Navigation className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <div className="flex items-center gap-1">
          <GlassButton variant="icon" active={optsOpen} title="巡点参数设置" onClick={() => setOptsOpen((v) => !v)}>
            <Settings2 className="size-3.5" />
          </GlassButton>
          {snap.active && (
            <GlassButton variant="glass" size="xs" onClick={() => send(snap.paused ? 'resume' : 'pause')}>
              {snap.paused ? <Play className="size-3" /> : <Pause className="size-3" />}
              {snap.paused ? '继续' : '暂停'}
            </GlassButton>
          )}
          <GlassButton
            variant={snap.active && !snap.quickPatrol ? 'danger' : 'primary'}
            size="xs"
            onClick={() => send(snap.active && !snap.quickPatrol ? 'stop' : 'start')}
          >
            {snap.active && !snap.quickPatrol ? <Square className="size-3" /> : <Play className="size-3" />}
            {snap.actionLabel}
          </GlassButton>
        </div>
      }
      footerLeft={snap.status || snap.travelHelp}
      footerRight={<GlassBadge tone="accent">已选 {snap.selectedMapCount} 图</GlassBadge>}
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto pr-0.5">
        {/* Route Mode & Multi-World */}
        <GlassCard className="flex flex-wrap items-center justify-between gap-2">
          <GlassSegmented
            id="finder-mode"
            value={snap.mode}
            onChange={(m) => send('mode', m)}
            options={[
              { value: 'dr', label: 'DR 巡航' },
              { value: 'preset', label: '预设点位' },
              { value: 'patrol', label: '巡逻列表' },
            ]}
          />
          <div className="flex items-center gap-2">
            <GlassSwitch label="多服" checked={snap.multiWorld} onChange={(v) => send('multi', v)} />
            <GlassButton
              variant={snap.quickPatrol ? 'danger' : 'glass'}
              size="xs"
              onClick={() => send(snap.quickPatrol ? 'stop-quick-patrol' : 'quick-patrol')}
            >
              {snap.quickPatrol ? '停止巡逻' : '巡逻列表'}
            </GlassButton>
          </div>
        </GlassCard>

        {/* World Picker */}
        {snap.multiWorld && (
          <GlassCard className="space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-1.5">
              <div className="flex flex-wrap gap-1">
                {snap.dataCenters.map((dc) => (
                  <GlassButton key={dc} size="xs" variant={snap.currentDc === dc ? 'primary' : 'subtle'} onClick={() => send('dc', dc)}>
                    {dc}
                  </GlassButton>
                ))}
              </div>
              <div className="flex items-center gap-1">
                <GlassButton size="xs" variant="subtle" onClick={() => send('world-refresh')}>
                  <RefreshCw className="size-3" />
                </GlassButton>
                <GlassButton size="xs" variant="subtle" onClick={() => send('world-clear')}>清空</GlassButton>
              </div>
            </div>
            <div className="flex flex-wrap gap-1.5">
              {dcWorlds.map((w) => (
                <button
                  key={w.id}
                  type="button"
                  data-dalamud-interactive=""
                  onClick={() => send('world', w.id)}
                  className={cn(
                    'flex items-center gap-1 rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                    w.selected ? 'lg-lens-active border-white/40' : 'border-white/12 bg-white/5 text-[var(--lg-text-secondary)] hover:bg-white/12',
                  )}
                >
                  {w.selected && w.order >= 0 && (
                    <span className="rounded-full bg-white/25 px-1 font-mono text-[9.5px]">{w.order + 1}</span>
                  )}
                  {w.name}
                </button>
              ))}
            </div>
            {snap.travelError && <div className="text-[11px] text-rose-300">{snap.travelError}</div>}
          </GlassCard>
        )}

        {/* Version & Map Checklist */}
        <GlassCard className="flex min-h-0 flex-1 flex-col gap-2">
          <div className="flex flex-wrap items-center justify-between gap-1.5">
            <GlassSegmented
              id="finder-ver"
              value={snap.expansion}
              onChange={(v) => send('version', v)}
              options={[
                { value: -1, label: '全部' },
                ...snap.versions.map((v) => ({ value: v.id, label: v.label })),
              ]}
            />
            <div className="flex gap-1">
              <GlassButton size="xs" variant="subtle" onClick={() => send('maps-current')}>当前图</GlassButton>
              <GlassButton size="xs" variant="subtle" onClick={() => send('maps-all')}>全选</GlassButton>
              <GlassButton size="xs" variant="subtle" onClick={() => send('maps-clear')}>清空</GlassButton>
            </div>
          </div>

          <div className="grid min-h-0 flex-1 grid-cols-2 gap-1.5 overflow-y-auto sm:grid-cols-3">
            {snap.maps.map((m) => (
              <button
                key={m.territoryId}
                type="button"
                data-dalamud-interactive=""
                onClick={() => send('map', m.territoryId)}
                className={cn(
                  'flex items-center justify-between gap-1 rounded-[12px] border px-2.5 py-2 text-left text-[11.5px] transition cursor-pointer',
                  m.selected
                    ? 'border-[var(--lg-accent)] bg-[var(--lg-accent-soft)] text-[var(--lg-text)]'
                    : 'border-white/10 bg-white/[0.04] text-[var(--lg-text-secondary)] hover:bg-white/10',
                )}
              >
                <span className="truncate font-medium">{m.name}</span>
                <span className="shrink-0 font-mono text-[9.5px] opacity-70">{m.versionLabel}</span>
              </button>
            ))}
          </div>
          {snap.patrolSummary && (
            <div className="text-[11px] text-[var(--lg-text-muted)]">{snap.patrolSummary}</div>
          )}
        </GlassCard>

        {/* Collapsible Options Drawer */}
        {optsOpen && (
          <GlassCard className="grid grid-cols-1 gap-x-4 gap-y-1 sm:grid-cols-2">
            <GlassSwitch label="跳过已找齐的地图" checked={snap.options.useRecorded} onChange={(v) => send('recorded', v)} />
            <GlassSwitch label="缺怪时本服复核 1 次" checked={snap.options.recheckMissing} onChange={(v) => send('recheck', v)} />
            <GlassSwitch label="自动监测怪物死亡" checked={snap.options.deathMonitoring} onChange={(v) => send('monitor', v)} />
            {!snap.isDr && (
              <>
                <GlassSwitch label="自动上坐骑" checked={snap.options.mount} onChange={(v) => send('mount', v)} />
                <GlassSwitch label="可飞行自动起飞" checked={snap.options.takeoff} onChange={(v) => send('takeoff', v)} />
                <GlassSwitch label="智能水晶传送" checked={snap.options.smartTeleport} onChange={(v) => send('smart', v)} />
                <div className="col-span-full space-y-1 pt-1">
                  <div className="flex justify-between text-[11px]"><span>读条等待（秒）</span><span className="font-mono">{snap.options.teleportSeconds}s</span></div>
                  <GlassSlider min={10} max={120} step={5} value={snap.options.teleportSeconds} onChange={(v) => send('teleport-seconds', v)} />
                </div>
              </>
            )}
          </GlassCard>
        )}
      </div>
    </GlassWindowShell>
  );
}
