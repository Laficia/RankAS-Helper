import { CloudFog, Radio, RefreshCw, Send, Sparkles } from 'lucide-react';
import { useState } from 'react';
import {
  GlassBadge,
  GlassButton,
  GlassCard,
  GlassEmpty,
  GlassSegmented,
  GlassSwitch,
  GlassTextarea,
  GlassWindowShell,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, resourceUrl, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_POINTS } from '@/sdk/mockData';
import type { PointsSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

function stageTone(stage: string): 'danger' | 'success' | 'neutral' | 'warn' {
  if (stage === 'forced') return 'danger';
  if (stage === 'open') return 'success';
  if (stage === 'soon') return 'warn';
  return 'neutral';
}

export function PointsView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<PointsSnapshot>('rankas.points', MOCK_POINTS);
  const [riftMacroDraft, setRiftMacroDraft] = useState<string | null>(null);
  const [ssDraft, setSsDraft] = useState<string | null>(null);

  const act = (action: string, extra: Record<string, unknown> = {}) =>
    invoke('rankas.points', { action, ...extra }).catch(() => {});

  return (
    <GlassWindowShell
      route="points"
      title="点位中心"
      subtitle="狭缝 · 挂机S · 奇里格 · SS"
      icon={<Radio className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <GlassSegmented
          id="pts-tab"
          value={snap.activeTab}
          onChange={(tab) => act('tab', { tab })}
          options={[
            { value: 'rift', label: '狭缝' },
            { value: 'afk', label: '挂机S' },
            { value: 'kirlirger', label: '奇里格' },
            { value: 'ss', label: 'SS播报' },
          ]}
        />
      }
      footerLeft={snap.riftStatus || '三模块共享 5 分钟熊站 + 雀巢缓存'}
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-hidden">
        {/* ── Tab 1: Narrow Rift ── */}
        {snap.activeTab === 'rift' && (
          <div className="flex min-h-0 flex-1 flex-col gap-2">
            <div className="flex shrink-0 flex-wrap items-center justify-between gap-2">
              <div className="flex flex-wrap items-center gap-1.5">
                <GlassBadge tone="accent">6.0 天外天垓 · 狭缝</GlassBadge>
                {snap.rift && (
                  <>
                    <GlassBadge tone={snap.rift.totalForced > 0 ? 'danger' : 'neutral'}>强制 {snap.rift.totalForced}</GlassBadge>
                    <GlassBadge tone="success">进闸 {snap.rift.totalOpen}</GlassBadge>
                    <GlassBadge tone="neutral">{snap.rift.fetchedAt}</GlassBadge>
                  </>
                )}
              </div>
              <div className="flex items-center gap-1">
                <GlassButton size="xs" variant={snap.riftDc === '' ? 'primary' : 'subtle'} onClick={() => act('rift-dc', { dc: '' })}>四大区</GlassButton>
                {snap.dataCenters.map((dc) => (
                  <GlassButton key={dc} size="xs" variant={snap.riftDc === dc ? 'primary' : 'subtle'} onClick={() => act('rift-dc', { dc })}>{dc}</GlassButton>
                ))}
                <GlassButton size="xs" variant="glass" disabled={snap.riftLoading || snap.riftCooldown > 0} onClick={() => act('rift-refresh')}>
                  <RefreshCw className={cn('size-3', snap.riftLoading && 'animate-spin')} />
                  {snap.riftCooldown > 0 ? `${snap.riftCooldown}s` : '刷新'}
                </GlassButton>
              </div>
            </div>

            {snap.riftError && <div className="text-[11px] text-rose-300">{snap.riftError}</div>}

            <div className="lg-card min-h-0 flex-1 overflow-y-auto p-2">
              {!snap.rift ? (
                <GlassEmpty icon={<Radio className="size-5" />} title={snap.riftLoading ? '正在拉取狭缝排点…' : '暂无狭缝数据'} desc="点击右上角刷新同步熊站与雀巢数据。" />
              ) : (
                <div className="space-y-1.5">
                  {snap.rift.stops.map((s) => (
                    <div key={s.key} className="flex items-center justify-between gap-2 rounded-[13px] border border-white/10 bg-white/[0.04] px-3 py-2 text-xs">
                      <div className="min-w-0">
                        <div className="flex items-center gap-1.5">
                          <GlassBadge tone={stageTone(s.stage)}>{s.tag}</GlassBadge>
                          <span className="font-semibold">{s.worldName}{s.instance > 0 ? ` ${s.instance}线` : ''}</span>
                          <span className="font-mono text-[10.5px] text-[var(--lg-text-muted)]">({s.x.toFixed(1)}, {s.y.toFixed(1)})</span>
                        </div>
                        <div className="mt-0.5 text-[10.5px] text-[var(--lg-text-muted)]">{s.detail} · 进度 {s.percent}%</div>
                      </div>
                      <GlassButton variant="glass" size="xs" onClick={() => act('rift-send', { key: s.key })}>
                        <Send className="size-3" />报点
                      </GlassButton>
                    </div>
                  ))}
                  {snap.rift.cooling.length > 0 && (
                    <div className="pt-2">
                      <div className="mb-1 text-[10.5px] font-medium text-[var(--lg-text-muted)]">未进闸冷却 ({snap.rift.cooling.length})</div>
                      <div className="flex flex-wrap gap-1">
                        {snap.rift.cooling.map((w, i) => (
                          <GlassBadge key={i} tone="neutral">
                            {w.worldName}{w.instance > 0 ? w.instance : ''} · {w.percent}%
                          </GlassBadge>
                        ))}
                      </div>
                    </div>
                  )}
                </div>
              )}
            </div>

            <div className="flex shrink-0 items-center gap-2">
              <GlassTextarea
                rows={1}
                className="py-1.5 text-[11px]"
                value={riftMacroDraft ?? snap.riftMacro}
                onChange={setRiftMacroDraft}
              />
              <GlassButton variant="primary" size="xs" onClick={() => act('rift-macro-save', { text: riftMacroDraft ?? snap.riftMacro })}>
                保存宏
              </GlassButton>
            </div>
          </div>
        )}

        {/* ── Tab 2: AFK S-Rank Spots ── */}
        {snap.activeTab === 'afk' && (
          <div className="flex min-h-0 flex-1 flex-col gap-2">
            <div className="flex shrink-0 flex-wrap items-center justify-between gap-2">
              <div className="flex flex-wrap items-center gap-1">
                {snap.dataCenters.map((dc) => (
                  <GlassButton key={dc} size="xs" variant={snap.afkDc === dc ? 'primary' : 'subtle'} onClick={() => act('afk-dc', { dc })}>{dc}</GlassButton>
                ))}
              </div>
              <div className="flex items-center gap-2">
                <GlassSwitch label="含即将开闸" checked={snap.afkIncludeSoon} onChange={(v) => act('afk-soon', { value: v })} />
                <GlassButton size="xs" variant="glass" disabled={snap.afkLoading || snap.afkCooldown > 0} onClick={() => act('afk-refresh')}>
                  <RefreshCw className={cn('size-3', snap.afkLoading && 'animate-spin')} />刷新
                </GlassButton>
              </div>
            </div>
            {!snap.afk || snap.afk.blocks.length === 0 ? (
              <GlassEmpty icon={<Sparkles className="size-5" />} title={snap.afkLoading ? '加载挂机 S 点位…' : '暂无挂机 S 数据'} />
            ) : (
              <>
                <div className="flex shrink-0 flex-wrap gap-1.5">
                  {snap.afk.blocks.map((b) => (
                    <button
                      key={b.index}
                      type="button"
                      data-dalamud-interactive=""
                      onClick={() => act('afk-zone', { index: b.index })}
                      className={cn(
                        'flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                        snap.afkSelectedZone === b.index
                          ? 'lg-lens-active border-white/40'
                          : 'border-white/12 bg-white/5 text-[var(--lg-text-secondary)]',
                      )}
                    >
                      <span>{b.expansion} {b.zone}</span>
                      <span className="font-mono text-[9.5px] opacity-80">强{b.forcedCount}/开{b.openCount}</span>
                    </button>
                  ))}
                </div>
                {(() => {
                  const blk = snap.afk.blocks[snap.afkSelectedZone] ?? snap.afk.blocks[0];
                  return (
                    <GlassCard className="min-h-0 flex-1 overflow-y-auto space-y-2">
                      <div className="flex items-center justify-between text-xs">
                        <span className="font-semibold">{blk.name} · {blk.zone}</span>
                        <span className="text-[10.5px] text-[var(--lg-text-muted)]">冷却 {blk.coolingCount} 服</span>
                      </div>
                      <div className="grid grid-cols-1 gap-1.5 sm:grid-cols-2">
                        {blk.activePoints.map((ap) => (
                          <div key={ap.id} className="rounded-xl border border-white/10 bg-white/[0.04] p-2.5 text-xs">
                            <div className="mb-1 flex items-center justify-between font-mono text-[10.5px] text-[var(--lg-text-secondary)]">
                              <span>点 #{ap.id}</span>
                              <span>({ap.x.toFixed(1)}, {ap.y.toFixed(1)})</span>
                            </div>
                            <div className="flex flex-wrap gap-1">
                              {ap.worlds.map((w, i) => (
                                <GlassBadge key={i} tone={stageTone(w.stage)}>
                                  {w.worldName} · {w.shortTag}
                                </GlassBadge>
                              ))}
                            </div>
                          </div>
                        ))}
                      </div>
                    </GlassCard>
                  );
                })()}
              </>
            )}
          </div>
        )}

        {/* ── Tab 3: Kirlirger Weather & Progress ── */}
        {snap.activeTab === 'kirlirger' && (
          <div className="flex min-h-0 flex-1 flex-col gap-2">
            <div className="flex shrink-0 flex-wrap items-center justify-between gap-2">
              <div className="flex flex-wrap items-center gap-1.5">
                <GlassBadge tone="accent"><CloudFog className="size-3" />7.0 奇里格</GlassBadge>
                {snap.kirl && (
                  <>
                    <GlassBadge tone={snap.kirl.totalForced > 0 ? 'danger' : 'neutral'}>强制 {snap.kirl.totalForced}</GlassBadge>
                    <GlassBadge tone="success">可触 {snap.kirl.totalOpenOrForced}/{snap.kirl.totalWorlds}</GlassBadge>
                  </>
                )}
              </div>
              <div className="flex items-center gap-1">
                {snap.dataCenters.map((dc) => (
                  <GlassButton key={dc} size="xs" variant={snap.kirlDc === dc ? 'primary' : 'subtle'} onClick={() => act('kirl-dc', { dc })}>{dc}</GlassButton>
                ))}
                <GlassButton size="xs" variant="glass" disabled={snap.kirlLoading || snap.kirlCooldown > 0} onClick={() => act('kirl-refresh')}>
                  <RefreshCw className={cn('size-3', snap.kirlLoading && 'animate-spin')} />刷新
                </GlassButton>
              </div>
            </div>
            {!snap.kirl ? (
              <GlassEmpty icon={<CloudFog className="size-5" />} title={snap.kirlLoading ? '计算薄雾天气窗口…' : '暂无奇里格数据'} />
            ) : (
              <div className="min-h-0 flex-1 space-y-2 overflow-y-auto pr-0.5">
                <GlassCard className="flex flex-wrap items-center gap-2 text-xs">
                  <span className="font-semibold text-sky-200">新月薄雾窗口：</span>
                  {snap.kirl.nextWindows.map((w, i) => (
                    <GlassBadge key={i} tone={w.active ? 'success' : 'neutral'} className="font-mono">
                      {w.begin}–{w.end} ({w.durationMin}m)
                    </GlassBadge>
                  ))}
                </GlassCard>
                {snap.kirl.dcs.map((dc) => (
                  <GlassCard key={dc.name} className="space-y-2">
                    <div className="flex items-center justify-between text-xs font-semibold">
                      <span>{dc.name}</span>
                      <span className="text-[10.5px] text-[var(--lg-text-muted)]">强制 {dc.forced} · 可触 {dc.open}</span>
                    </div>
                    <div className="flex flex-wrap gap-1.5">
                      {dc.worlds.map((w) => (
                        <GlassBadge key={w.worldName} tone={stageTone(w.stage)}>
                          {w.worldName} · {w.windowPercent}% {w.tag}
                        </GlassBadge>
                      ))}
                    </div>
                  </GlassCard>
                ))}
              </div>
            )}
          </div>
        )}

        {/* ── Tab 4: SS Minion & Boss Broadcast ── */}
        {snap.activeTab === 'ss' && (
          <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto pr-0.5">
            <GlassCard className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex flex-wrap items-center gap-3">
                <GlassSwitch label="监听 SS 触发" checked={snap.ss.listenEnabled} onChange={(v) => act('ss-listen', { value: v })} />
                <GlassSwitch label="自动播报小怪" checked={snap.ss.autoBroadcast} onChange={(v) => act('ss-auto', { value: v })} />
                <GlassSwitch label="自动播报本体" checked={snap.ss.bossAutoBroadcast} onChange={(v) => act('ss-boss-auto', { value: v })} />
              </div>
              <GlassButton size="xs" variant={snap.ss.followCurrentZone ? 'primary' : 'glass'} onClick={() => act('ss-zone', { territoryId: 0 })}>
                跟随当前图
              </GlassButton>
            </GlassCard>

            <div className="flex flex-wrap gap-1">
              {snap.ss.zones.map((z) => (
                <button
                  key={z.territoryId}
                  type="button"
                  data-dalamud-interactive=""
                  onClick={() => act('ss-zone', { territoryId: z.territoryId })}
                  className={cn(
                    'rounded-full border px-2.5 py-0.5 text-[10.5px] font-medium transition cursor-pointer',
                    snap.ss.selectedTerritory === z.territoryId
                      ? 'lg-lens-active border-white/40'
                      : 'border-white/10 bg-white/5 text-[var(--lg-text-secondary)]',
                  )}
                >
                  {z.expansion} {z.zoneName}
                </button>
              ))}
            </div>

            {snap.ss.selectedZone ? (
              <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                <GlassCard className="relative aspect-square overflow-hidden p-0">
                  <img
                    src={resourceUrl(`maps/${snap.ss.selectedZone.territoryId}`)}
                    alt={snap.ss.selectedZone.zoneName}
                    className="h-full w-full object-cover opacity-85"
                    onError={(e) => { (e.currentTarget as HTMLImageElement).style.display = 'none'; }}
                  />
                  {snap.ss.selectedZone.points.map((p) => (
                    <div
                      key={p.index}
                      style={{ left: `${((p.x - 1) / 41) * 100}%`, top: `${((p.y - 1) / 41) * 100}%` }}
                      className="absolute flex size-5 -translate-x-1/2 -translate-y-1/2 items-center justify-center rounded-full border border-white bg-violet-600/90 font-mono text-[10px] font-bold text-white shadow-lg"
                    >
                      {p.index}
                    </div>
                  ))}
                  <div
                    style={{
                      left: `${((snap.ss.selectedZone.bossPoint.x - 1) / 41) * 100}%`,
                      top: `${((snap.ss.selectedZone.bossPoint.y - 1) / 41) * 100}%`,
                    }}
                    className="absolute flex size-6 -translate-x-1/2 -translate-y-1/2 items-center justify-center rounded-full border-2 border-white bg-fuchsia-500 font-mono text-[9px] font-bold text-white shadow-[0_0_16px_#e879f9]"
                  >
                    SS
                  </div>
                </GlassCard>
                <GlassCard className="flex flex-col gap-2">
                  <div className="text-xs font-semibold">
                    {snap.ss.selectedZone.zoneName} · {snap.ss.selectedZone.bossName}
                  </div>
                  <div className="space-y-1 font-mono text-[11px] text-[var(--lg-text-secondary)]">
                    {snap.ss.selectedZone.points.map((p) => (
                      <div key={p.index} className="flex justify-between rounded-lg bg-white/5 px-2.5 py-1">
                        <span>{p.index} 号前置：{snap.ss.selectedZone!.minionName}</span>
                        <span>({p.x.toFixed(1)}, {p.y.toFixed(1)})</span>
                      </div>
                    ))}
                    <div className="flex justify-between rounded-lg border border-fuchsia-400/35 bg-fuchsia-500/15 px-2.5 py-1 text-fuchsia-100">
                      <span>SS 本体固定位置</span>
                      <span>({snap.ss.selectedZone.bossPoint.x.toFixed(1)}, {snap.ss.selectedZone.bossPoint.y.toFixed(1)})</span>
                    </div>
                  </div>
                  <GlassTextarea rows={3} value={ssDraft ?? snap.ss.minionMacro} onChange={setSsDraft} />
                  <GlassButton variant="primary" size="xs" onClick={() => act('ss-macro-save', { text: ssDraft ?? snap.ss.minionMacro })}>
                    保存前置播报宏
                  </GlassButton>
                </GlassCard>
              </div>
            ) : (
              <GlassEmpty icon={<Sparkles className="size-5" />} title="当前地图无 SS 刷新" desc="可在上方切换 5.0–7.0 任意野外地图预览点位。" />
            )}
          </div>
        )}
      </div>
    </GlassWindowShell>
  );
}
