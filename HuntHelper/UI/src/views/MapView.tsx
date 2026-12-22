import { Compass, Map as MapIcon, Settings2, Timer } from 'lucide-react';
import { useRef, useState } from 'react';
import {
  GlassBadge,
  GlassButton,
  GlassModal,
  GlassSegmented,
  GlassSlider,
  GlassSwitch,
  GlassTooltip,
  GlassWindowShell,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, resourceUrl, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_MAP } from '@/sdk/mockData';
import type { MapSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

export function MapView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<MapSnapshot>('rankas.map', MOCK_MAP);
  const [optionsOpen, setOptionsOpen] = useState(false);
  const [optionsTab, setOptionsTab] = useState<'display' | 'alerts' | 'colours'>('display');
  const [hoverCoord, setHoverCoord] = useState<{ x: number; y: number } | null>(null);
  const [imgFailedFor, setImgFailedFor] = useState<number>(0);
  const [shoutToast, setShoutToast] = useState<string>('');
  const clickTimerRef = useRef<number | null>(null);

  const setOpt = (key: string, value: boolean | number | string) =>
    invoke('rankas.map', { action: 'set-option', key, value }).catch(() => {});

  const toPct = (coord: number) => `${((coord - 1) / Math.max(1, snap.maxCoord)) * 100}%`;

  const mapImgSrc = snap.territoryId > 0 ? resourceUrl(`maps/${snap.territoryId}`) : '';

  return (
    <GlassWindowShell
      route="map"
      title={snap.territoryName || '狩猎地图'}
      subtitle={`${snap.worldName}${snap.instance > 0 ? ` · ${snap.instance}线` : ''}`}
      icon={<MapIcon className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <div className="flex items-center gap-1">
          <GlassButton variant="subtle" size="xs" active={snap.displayA} onClick={() => setOpt('displayA', !snap.displayA)}>A</GlassButton>
          <GlassButton variant="subtle" size="xs" active={snap.displayB} onClick={() => setOpt('displayB', !snap.displayB)}>B</GlassButton>
          <GlassButton variant="subtle" size="xs" active={snap.displayS} onClick={() => setOpt('displayS', !snap.displayS)}>S</GlassButton>
          <GlassButton variant="icon" title="计数计时器" onClick={() => invoke('rankas.map', { action: 'open-counter' }).catch(() => {})}>
            <Timer className="size-3.5" />
          </GlassButton>
          <GlassButton variant="icon" title="刷新点录制" onClick={() => invoke('rankas.map', { action: 'open-spawns' }).catch(() => {})}>
            <Compass className="size-3.5" />
          </GlassButton>
          <GlassButton variant="icon" active={optionsOpen} title="地图设置" onClick={() => setOptionsOpen(true)}>
            <Settings2 className="size-3.5" />
          </GlassButton>
        </div>
      }
      footerLeft={
        <span className="inline-flex items-center gap-2 font-mono text-[10.5px]">
          {shoutToast ? (
            <span className="text-emerald-300">{shoutToast}</span>
          ) : hoverCoord ? (
            `(${hoverCoord.x.toFixed(1)}, ${hoverCoord.y.toFixed(1)})`
          ) : (
            '悬停查看坐标 · 单击标点 · 双击 /sh 喊话'
          )}
          {snap.imageStatus && <span className="text-sky-300">{snap.imageStatus}</span>}
        </span>
      }
      footerRight={
        <div className="flex items-center gap-1">
          <GlassBadge tone="a">A {snap.stats.a}</GlassBadge>
          <GlassBadge tone="b">B {snap.stats.b}</GlassBadge>
          <GlassBadge tone="s">S {snap.stats.s}</GlassBadge>
        </div>
      }
    >
      <div className="flex min-h-0 flex-1 flex-col items-center justify-center overflow-hidden">
        <div
          data-dalamud-interactive=""
          onMouseMove={(e) => {
            const rect = e.currentTarget.getBoundingClientRect();
            const x = 1 + ((e.clientX - rect.left) / Math.max(1, rect.width)) * snap.maxCoord;
            const y = 1 + ((e.clientY - rect.top) / Math.max(1, rect.height)) * snap.maxCoord;
            setHoverCoord({ x, y });
          }}
          onMouseLeave={() => setHoverCoord(null)}
          className="relative aspect-square h-full max-h-full max-w-full overflow-hidden rounded-[20px] border border-[var(--lg-border)] bg-[radial-gradient(circle_at_50%_50%,rgba(56,189,248,0.12),rgba(10,14,26,0.68))] shadow-[inset_0_1px_0_rgba(255,255,255,0.3)]"
        >
          {/* Real FFXIV Map Image served via RegisterResourceHandler("maps") */}
          {snap.useMapImages && mapImgSrc && imgFailedFor !== snap.territoryId && (
            <img
              src={mapImgSrc}
              alt={snap.territoryName}
              style={{ opacity: snap.mapImageOpacity / 100 }}
              onError={() => setImgFailedFor(snap.territoryId)}
              className="pointer-events-none absolute inset-0 h-full w-full object-cover select-none"
            />
          )}

          {/* Subtle optical coordinate grid */}
          <div
            className="pointer-events-none absolute inset-0 opacity-20"
            style={{
              backgroundImage:
                'linear-gradient(to right, rgba(255,255,255,0.22) 1px, transparent 1px), linear-gradient(to bottom, rgba(255,255,255,0.22) 1px, transparent 1px)',
              backgroundSize: '10% 10%',
            }}
          />

          {/* Floating Location Pills */}
          {(snap.showWorldName || snap.showZoneName) && (
            <div className="pointer-events-none absolute top-2.5 left-2.5 z-10 flex items-center gap-1.5 rounded-full border border-white/25 bg-black/40 px-2.5 py-1 text-[11px] font-medium text-white backdrop-blur-md">
              {snap.showWorldName && <span>{snap.worldName}</span>}
              {snap.showWorldName && snap.showZoneName && <span className="opacity-45">·</span>}
              {snap.showZoneName && (
                <span>
                  {snap.territoryName}
                  {snap.instance > 0 ? ` ${snap.instance}线` : ''}
                </span>
              )}
              {snap.recording && <span className="ml-1 size-1.5 rounded-full bg-rose-400 animate-pulse" />}
            </div>
          )}

          {/* Spawn Points */}
          {snap.spawnPoints.map((sp) => {
            const dotSize = Math.max(5, 7 * snap.allRadiusModifier * snap.spawnPointRadiusModifier);
            const color = sp.taken && snap.recording ? '#ef4444' : sp.matches ? snap.colours.spawn : 'rgba(200,210,228,0.28)';
            return (
              <button
                key={sp.index}
                type="button"
                title={`刷新点 (${sp.x.toFixed(1)}, ${sp.y.toFixed(1)})${sp.taken ? ' · 已占' : ''}`}
                onClick={(e) => {
                  e.stopPropagation();
                  if (snap.recording) invoke('rankas.map', { action: 'toggle-spawn', index: sp.index }).catch(() => {});
                }}
                style={{
                  left: toPct(sp.x),
                  top: toPct(sp.y),
                  width: dotSize,
                  height: dotSize,
                  backgroundColor: color,
                }}
                className="absolute -translate-x-1/2 -translate-y-1/2 rounded-full border border-black/40 transition hover:scale-150 cursor-pointer"
              />
            );
          })}

          {/* Player Detection Circle & Facing Arrow */}
          {snap.player && (
            <div
              style={{ left: toPct(snap.player.x), top: toPct(snap.player.y) }}
              className="pointer-events-none absolute -translate-x-1/2 -translate-y-1/2"
            >
              <div
                style={{
                  width: `${(4 * snap.detectionCircleModifier / Math.max(1, snap.maxCoord)) * 280}px`,
                  height: `${(4 * snap.detectionCircleModifier / Math.max(1, snap.maxCoord)) * 280}px`,
                  borderColor: snap.colours.detection,
                  backgroundColor: `${snap.colours.player}26`,
                }}
                className="absolute top-1/2 left-1/2 -translate-x-1/2 -translate-y-1/2 rounded-full border-2 opacity-75"
              />
              <div
                style={{ transform: `rotate(${((Math.PI - snap.player.rotation) * 180) / Math.PI}deg)` }}
                className="relative flex size-5 items-center justify-center"
              >
                <svg viewBox="0 0 24 24" className="size-4 drop-shadow-[0_1px_4px_rgba(0,0,0,0.85)]">
                  <path d="M12 2L20 20L12 16L4 20Z" fill="#38bdf8" stroke="#ffffff" strokeWidth="1.8" strokeLinejoin="round" />
                </svg>
              </div>
            </div>
          )}

          {/* Active Hunt Mobs */}
          {snap.mobs.map((m) => {
            const size = Math.max(10, 12 * snap.allRadiusModifier * (m.kind === 's' || m.kind === 'ss' ? 1.2 : 1));
            const isRare = m.kind === 's' || m.kind === 'ss' || m.kind === 'ssminion';
            return (
              <div
                key={m.entityId}
                style={{ left: toPct(m.x), top: toPct(m.y) }}
                className="absolute z-20 -translate-x-1/2 -translate-y-1/2"
              >
                <GlassTooltip
                  content={`${m.name} [${m.rank}] · ${m.hpPercent}%`}
                  sub={`(${m.x.toFixed(1)}, ${m.y.toFixed(1)}) · 单击本地标点 / 双击 /sh 喊话`}
                >
                  <button
                    type="button"
                    data-dalamud-interactive=""
                    onClick={(e) => {
                      e.stopPropagation();
                      if (clickTimerRef.current !== null) window.clearTimeout(clickTimerRef.current);
                      clickTimerRef.current = window.setTimeout(() => {
                        clickTimerRef.current = null;
                        invoke('rankas.map', { action: 'flag-mob', entityId: m.entityId }).catch(() => {});
                      }, 230);
                    }}
                    onDoubleClick={async (e) => {
                      e.stopPropagation();
                      if (clickTimerRef.current !== null) {
                        window.clearTimeout(clickTimerRef.current);
                        clickTimerRef.current = null;
                      }
                      const res = await invoke<{ ok?: boolean; message?: string }>('rankas.map', {
                        action: 'shout-mob',
                        entityId: m.entityId,
                      }).catch(() => ({ ok: false, message: '喊话发送失败' }));
                      setShoutToast(res?.message || (res?.ok ? `已喊话：${m.name}` : '喊话发送失败'));
                      window.setTimeout(() => setShoutToast(''), 2600);
                    }}
                    style={{
                      width: size,
                      height: size,
                      backgroundColor: m.color,
                      boxShadow: isRare ? `0 0 14px ${m.color}` : '0 2px 6px rgba(0,0,0,0.65)',
                    }}
                    className={cn(
                      'block rounded-full border-2 border-white transition hover:scale-125 cursor-pointer',
                      isRare && 'animate-pulse',
                    )}
                  />
                </GlassTooltip>
              </div>
            );
          })}
        </div>
      </div>

      {/* Liquid Glass Options Sheet */}
      <GlassModal open={optionsOpen} title="狩猎地图设置" onClose={() => setOptionsOpen(false)}>
        <div className="mb-3 flex justify-center">
          <GlassSegmented
            id="map-opt-tab"
            value={optionsTab}
            onChange={setOptionsTab}
            options={[
              { value: 'display', label: '显示' },
              { value: 'alerts', label: '播报与指针' },
              { value: 'colours', label: '配色' },
            ]}
          />
        </div>

        {optionsTab === 'display' && (
          <div className="space-y-2 divide-y divide-[var(--lg-border-subtle)]">
            <GlassSwitch label="启用地图底图" checked={snap.useMapImages} onChange={(v) => setOpt('useMapImages', v)} />
            <GlassSwitch label="显示服务器名" checked={snap.showWorldName} onChange={(v) => setOpt('showWorldName', v)} />
            <GlassSwitch label="显示地图名" checked={snap.showZoneName} onChange={(v) => setOpt('showZoneName', v)} />
            <GlassSwitch label="后台持续扫描" checked={snap.enableBackgroundScan} onChange={(v) => setOpt('enableBackgroundScan', v)} />
            <GlassSwitch label="按等级着色怪物" checked={snap.useRankMobColours} onChange={(v) => setOpt('useRankMobColours', v)} />
            <div className="pt-2 space-y-2">
              <div className="flex justify-between text-[11px]"><span>底图透明度</span><span className="font-mono">{Math.round(snap.mapImageOpacity)}%</span></div>
              <GlassSlider min={10} max={100} step={2} value={snap.mapImageOpacity} onChange={(v) => setOpt('mapImageOpacity', v)} />
              <div className="flex justify-between text-[11px]"><span>全局图标缩放</span><span className="font-mono">{snap.allRadiusModifier.toFixed(1)}x</span></div>
              <GlassSlider min={0.5} max={2.5} step={0.1} value={snap.allRadiusModifier} onChange={(v) => setOpt('allRadiusModifier', v)} />
              <div className="flex justify-between text-[11px]"><span>探测圈大小</span><span className="font-mono">{snap.detectionCircleModifier.toFixed(1)}x</span></div>
              <GlassSlider min={0.4} max={2.5} step={0.1} value={snap.detectionCircleModifier} onChange={(v) => setOpt('detectionCircleModifier', v)} />
            </div>
            <div className="flex gap-1.5 pt-2">
              <GlassButton variant="glass" size="xs" onClick={() => invoke('rankas.map', { action: 'preset-apply', preset: 1 })}>预设 1</GlassButton>
              <GlassButton variant="subtle" size="xs" onClick={() => invoke('rankas.map', { action: 'preset-save', preset: 1 })}>存预设 1</GlassButton>
              <GlassButton variant="glass" size="xs" onClick={() => invoke('rankas.map', { action: 'preset-apply', preset: 2 })}>预设 2</GlassButton>
              <GlassButton variant="subtle" size="xs" onClick={() => invoke('rankas.map', { action: 'preset-save', preset: 2 })}>存预设 2</GlassButton>
            </div>
          </div>
        )}

        {optionsTab === 'alerts' && (
          <div className="space-y-1 divide-y divide-[var(--lg-border-subtle)]">
            <GlassSwitch label="A 怪 · TTS / 聊天 / 飘字 / 指针" checked={snap.alerts.ttsA} onChange={(v) => setOpt('ttsA', v)} />
            <GlassSwitch label="S 怪 · TTS 播报" checked={snap.alerts.ttsS} onChange={(v) => setOpt('ttsS', v)} />
            <GlassSwitch label="S 怪 · 聊天提醒" checked={snap.alerts.chatS} onChange={(v) => setOpt('chatS', v)} />
            <GlassSwitch label="A 怪 · 屏幕指针箭头" checked={snap.alerts.pointA} onChange={(v) => setOpt('pointA', v)} />
            <GlassSwitch label="B 怪 · 屏幕指针箭头" checked={snap.alerts.pointB} onChange={(v) => setOpt('pointB', v)} />
            <GlassSwitch label="S 怪 · 屏幕指针箭头" checked={snap.alerts.pointS} onChange={(v) => setOpt('pointS', v)} />
            <div className="pt-2 space-y-1.5">
              <div className="flex justify-between text-[11px]"><span>TTS 音量</span><span className="font-mono">{snap.alerts.ttsVolume}%</span></div>
              <GlassSlider min={0} max={100} step={5} value={snap.alerts.ttsVolume} onChange={(v) => setOpt('ttsVolume', v)} />
              <div className="flex justify-between text-[11px]"><span>指针箭头大小</span><span className="font-mono">{snap.alerts.pointerScale.toFixed(1)}x</span></div>
              <GlassSlider min={0.5} max={3} step={0.1} value={snap.alerts.pointerScale} onChange={(v) => setOpt('pointerScale', v)} />
            </div>
          </div>
        )}

        {optionsTab === 'colours' && (
          <div className="grid grid-cols-2 gap-2.5">
            {([
              ['spawn', '刷新点'],
              ['b', 'B 怪'],
              ['a', 'A 怪'],
              ['s', 'S 怪'],
              ['ss', 'SS 本体'],
              ['ssMinion', 'SS 前置小怪'],
            ] as const).map(([key, label]) => (
              <label key={key} className="lg-card flex items-center justify-between px-3 py-2 text-xs">
                <span>{label}</span>
                <input
                  type="color"
                  value={snap.colours[key]}
                  onChange={(e) => setOpt(`colour.${key}`, e.target.value)}
                  className="size-6 cursor-pointer rounded border-0 bg-transparent p-0"
                />
              </label>
            ))}
          </div>
        )}
      </GlassModal>
    </GlassWindowShell>
  );
}
