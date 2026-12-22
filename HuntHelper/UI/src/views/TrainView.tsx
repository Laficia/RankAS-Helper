import {
  CheckCircle2,
  ClipboardCopy,
  ClipboardPaste,
  Crosshair,
  Download,
  Flame,
  GripVertical,
  Heart,
  History,
  MapPin,
  Navigation,
  Pause,
  Play,
  Radio,
  RefreshCw,
  RotateCcw,
  Send,
  Settings2,
  ShieldCheck,
  SkipForward,
  Skull,
  Sparkles,
  Square,
  Trash2,
  Users,
  Zap,
} from 'lucide-react';
import { motion } from 'motion/react';
import { useEffect, useRef, useState } from 'react';
import {
  GlassBadge,
  GlassButton,
  GlassCard,
  GlassEmpty,
  GlassInput,
  GlassModal,
  GlassSegmented,
  GlassSwitch,
  GlassTextarea,
  GlassTooltip,
  GlassWindowShell,
  SPRING_LIQUID,
  WheelchairNavIcon,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, resourceUrl, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_TRAIN_A, MOCK_TRAIN_S } from '@/sdk/mockData';
import type { RouteId, TrainRow, TrainSnapshot, WebUiPrefs } from '@/sdk/types';

export function TrainView({
  rank,
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  rank: 'A' | 'S';
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const isS = rank === 'S';
  const channelName = isS ? 'rankas.trainS' : 'rankas.trainA';
  const snap = useDalamudChannel<TrainSnapshot>(channelName, isS ? MOCK_TRAIN_S : MOCK_TRAIN_A);

  const [settingsOpen, setSettingsOpen] = useState(false);
  const [transferOpen, setTransferOpen] = useState(false);
  const [backupsOpen, setBackupsOpen] = useState(false);
  const [queueOpen, setQueueOpen] = useState(false);
  const [importText, setImportText] = useState('');
  const [importMessage, setImportMessage] = useState('');
  const [queueInput, setQueueInput] = useState('');
  const [copied, setCopied] = useState(false);

  // Pointer-based drag-and-drop reordering (reliable in CEF off-screen WebView)
  const [dragState, setDragState] = useState<{ key: string; worldId: number } | null>(null);
  const [dropTarget, setDropTarget] = useState<{ key: string; after: boolean } | null>(null);
  const dragPendingRef = useRef<{ key: string; worldId: number; startY: number; pointerId: number; active: boolean } | null>(null);
  const dropTargetRef = useRef<{ key: string; after: boolean } | null>(null);
  const suppressClickRef = useRef(false);
  const listScrollRef = useRef<HTMLDivElement>(null);
  const snapRef = useRef(snap);
  snapRef.current = snap;

  useEffect(() => {
    const onMove = (e: PointerEvent) => {
      const pending = dragPendingRef.current;
      if (!pending || e.pointerId !== pending.pointerId) return;
      if (!pending.active) {
        if (Math.abs(e.clientY - pending.startY) < 5) return;
        pending.active = true;
        suppressClickRef.current = true;
        setDragState({ key: pending.key, worldId: pending.worldId });
      }

      // Auto-scroll when dragging close to top/bottom edge of list
      const scroller = listScrollRef.current;
      if (scroller) {
        const sRect = scroller.getBoundingClientRect();
        if (e.clientY < sRect.top + 32) scroller.scrollTop -= 10;
        else if (e.clientY > sRect.bottom - 32) scroller.scrollTop += 10;
      }

      const el = document.elementFromPoint(e.clientX, e.clientY)?.closest('[data-row-key]') as HTMLElement | null;
      if (!el) {
        dropTargetRef.current = null;
        setDropTarget(null);
        return;
      }
      const targetKey = el.dataset.rowKey || '';
      const targetWorldId = Number(el.dataset.rowWorld || '0');
      const curSnap = snapRef.current;
      const canCrossWorld = isS && curSnap.allWorlds;
      if (!targetKey || targetKey === pending.key || (!canCrossWorld && targetWorldId !== pending.worldId)) {
        dropTargetRef.current = null;
        setDropTarget(null);
        return;
      }
      const rect = el.getBoundingClientRect();
      const after = e.clientY >= rect.top + rect.height / 2;
      const next = { key: targetKey, after };
      if (!dropTargetRef.current || dropTargetRef.current.key !== next.key || dropTargetRef.current.after !== next.after) {
        dropTargetRef.current = next;
        setDropTarget(next);
      }
    };

    const onUp = (e: PointerEvent) => {
      const pending = dragPendingRef.current;
      if (!pending || e.pointerId !== pending.pointerId) return;
      const drop = dropTargetRef.current;
      dragPendingRef.current = null;
      dropTargetRef.current = null;
      setDragState(null);
      setDropTarget(null);

      if (pending.active && drop) {
        const curSnap = snapRef.current;
        const selectedVer = curSnap.versions.find((v) => v.selected)?.id ?? 4294967295;
        invoke('rankas.train', {
          rank,
          action: 'ReorderRow',
          world: curSnap.world,
          key: pending.key,
          target: drop.key,
          value: drop.after,
          versionTab: selectedVer,
        }).catch(() => {});
      }
      if (pending.active) {
        setTimeout(() => { suppressClickRef.current = false; }, 0);
      }
    };

    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', onUp);
    window.addEventListener('pointercancel', onUp);
    return () => {
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('pointerup', onUp);
      window.removeEventListener('pointercancel', onUp);
    };
  }, [isS, rank]);

  const act = (action: string, params: { world?: number; key?: string; target?: string; value?: boolean; versionTab?: number } = {}) =>
    invoke('rankas.train', { rank, action, ...params }).catch(() => {});

  const extra = (action: string, text = '', flag = false) =>
    invoke('rankas.train.extra', { rank, action, text, flag }).catch(() => {});

  const setOpt = (key: string, value: boolean) =>
    invoke('rankas.train.settings', { rank, key, value }).catch(() => {});

  const copyExport = async () => {
    await invoke('rankas.clipboard.copy', { text: snap.exportCode }).catch(() => {});
    setCopied(true);
    setTimeout(() => setCopied(false), 1600);
  };

  const aliveCount = snap.rows.filter((r) => !r.missing && !r.dead).length;
  const deadCount = snap.rows.filter((r) => !r.missing && r.dead).length;

  return (
    <GlassWindowShell
      route={isS ? 'train-s' : 'train-a'}
      title={isS ? 'S 怪车序 · 带车' : 'A 怪车序'}
      subtitle={snap.currentWorld}
      icon={isS ? <Flame className="size-3.5" /> : <Crosshair className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <div className="flex items-center gap-1">
          {snap.nearbyPlayers && (
            <GlassBadge tone="neutral" className="hidden sm:inline-flex">
              <Users className="size-2.5" />
              {snap.nearbyPlayers}
            </GlassBadge>
          )}
          <GlassButton
            variant={snap.recording ? 'danger' : 'glass'}
            size="xs"
            onClick={() => act('Recording', { value: !snap.recording })}
          >
            <Radio className={cn('size-3', snap.recording && 'animate-pulse')} />
            {snap.recording ? '录制中' : '录制'}
          </GlassButton>
          {isS && (
            <GlassButton
              variant="glass"
              size="xs"
              title="触发实时同步 Sonar/雀巢"
              onClick={() => extra('sync-live')}
            >
              <RefreshCw className={cn('size-3', snap.verifying && 'animate-spin')} />
            </GlassButton>
          )}
          <GlassButton
            variant="icon"
            title="导出 / 导入分享码"
            onClick={() => setTransferOpen(true)}
          >
            <Download className="size-3.5" />
          </GlassButton>
          <GlassButton
            variant="icon"
            title="备份快照撤销"
            onClick={() => setBackupsOpen(true)}
          >
            <History className="size-3.5" />
          </GlassButton>
          <GlassButton
            variant="icon"
            title="设置"
            active={settingsOpen}
            onClick={() => setSettingsOpen(true)}
          >
            <Settings2 className="size-3.5" />
          </GlassButton>
        </div>
      }
      footerLeft={
        <span className="inline-flex items-center gap-1.5">
          <span className={cn('size-1.5 rounded-full', snap.recording ? 'bg-emerald-400 shadow-[0_0_6px_#34d399]' : 'bg-white/30')} />
          {snap.status || snap.recordingSummary || `存活 ${aliveCount} · 已击杀 ${deadCount}`}
        </span>
      }
      footerRight={
        <div className="flex items-center gap-1.5">
          {snap.moving && (
            <GlassButton variant="danger" size="xs" onClick={() => act('StopMovement')}>
              <Square className="size-2.5" />
              停止移动
            </GlassButton>
          )}
          {isS && snap.queueEstimate && (
            <button
              type="button"
              data-dalamud-interactive=""
              onClick={() => setQueueOpen(true)}
              className="rounded-full border border-amber-300/35 bg-amber-500/20 px-2 py-0.5 text-[10.5px] font-medium text-amber-100 hover:bg-amber-500/30 cursor-pointer"
            >
              {snap.queueEstimate}
            </button>
          )}
          <span className="font-mono text-[10px]">
            {aliveCount}/{aliveCount + deadCount}
          </span>
        </div>
      }
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2">
        {/* S-Rank Conductor Bar */}
        {isS && snap.leader && (
          <GlassCard className="flex shrink-0 flex-wrap items-center justify-between gap-2 rounded-[16px] border-amber-300/25 bg-gradient-to-r from-amber-500/14 via-fuchsia-500/8 to-sky-500/12 px-3 py-2">
            <div className="min-w-0 flex-1">
              <div className="flex items-center gap-1.5">
                <GlassBadge tone="s">带车</GlassBadge>
                <span className="truncate text-xs font-semibold text-[var(--lg-text)]">
                  {snap.leader.current || '未选择当前站'}
                </span>
                <span className="font-mono text-[10.5px] text-amber-200">{snap.leader.clock}</span>
                {snap.leader.countdown && (
                  <GlassBadge tone="warn" className="font-mono">{snap.leader.countdown}</GlassBadge>
                )}
              </div>
              {snap.leader.next && (
                <div className="mt-0.5 truncate text-[10.5px] text-[var(--lg-text-muted)]">
                  下一站：{snap.leader.next} · {snap.leader.progress}
                </div>
              )}
            </div>
            <div className="flex shrink-0 flex-wrap items-center gap-1">
              <GlassButton variant={snap.leader.enabled ? 'primary' : 'glass'} size="xs" onClick={() => act('LeaderToggle')}>
                <Sparkles className="size-3" />
                {snap.leader.enabled ? '带车中' : '开启带车'}
              </GlassButton>
              {snap.leader.enabled && (
                <>
                  <GlassButton variant="glass" size="xs" disabled={!snap.leader.canReport} onClick={() => act('LeaderReport')}>
                    <Send className="size-3" />报点
                  </GlassButton>
                  <GlassButton variant="glass" size="xs" disabled={!snap.leader.canNext} onClick={() => act('LeaderNext')}>
                    下一站
                  </GlassButton>
                  <GlassButton variant="success" size="xs" onClick={() => act('LeaderAdvance')}>
                    推进
                  </GlassButton>
                  {snap.leader.canThank && (
                    <GlassButton variant="glass" size="xs" onClick={() => act('LeaderThank')}>
                      <Heart className="size-3 text-rose-300" />感谢
                    </GlassButton>
                  )}
                  <GlassButton variant="subtle" size="xs" disabled={!snap.leader.canUndo} onClick={() => act('LeaderUndo')}>
                    <RotateCcw className="size-3" />
                  </GlassButton>
                </>
              )}
            </div>
          </GlassCard>
        )}

        {/* World & Version Glass Pill Tabs */}
        <div className="flex shrink-0 flex-wrap items-center justify-between gap-1.5">
          <div className="flex flex-wrap items-center gap-1">
            <button
              type="button"
              data-dalamud-interactive=""
              onClick={() => act('AllWorlds')}
              className={cn(
                'rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                snap.allWorlds
                  ? 'lg-lens-active border-white/40'
                  : 'border-[var(--lg-border-subtle)] bg-[var(--lg-inset-bg)] text-[var(--lg-text-secondary)] hover:bg-white/12',
              )}
            >
              全部服务器
            </button>
            {snap.worlds.map((w) => (
              <button
                key={w.id}
                type="button"
                data-dalamud-interactive=""
                onClick={() => act('World', { world: w.id })}
                className={cn(
                  'rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                  !snap.allWorlds && w.selected
                    ? 'lg-lens-active border-white/40'
                    : 'border-[var(--lg-border-subtle)] bg-[var(--lg-inset-bg)] text-[var(--lg-text-secondary)] hover:bg-white/12',
                )}
              >
                {w.text}
              </button>
            ))}
          </div>

          <div className="flex items-center gap-1">
            {snap.versions.length > 0 && (
              <GlassSegmented
                id={`ver-${rank}`}
                options={snap.versions.map((v) => ({ value: v.id, label: v.text }))}
                value={snap.versions.find((v) => v.selected)?.id ?? snap.versions[0].id}
                onChange={(id) => act('Version', { world: snap.world, key: String(id) })}
              />
            )}
          </div>
        </div>

        {/* S-All Filter Pills + Quick Actions Toolbar */}
        <div className="flex shrink-0 flex-wrap items-center justify-between gap-1.5">
          <div className="flex flex-wrap items-center gap-1">
            {isS && snap.sAllFilters && snap.allWorlds && (
              <GlassSegmented
                id="s-all-filter"
                options={snap.sAllFilters.map((f) => ({ value: f.id, label: f.text }))}
                value={snap.sAllFilters.find((f) => f.selected)?.id ?? 0}
                onChange={(id) => act('AllFilter', { key: String(id) })}
              />
            )}
            <GlassButton variant="subtle" size="xs" onClick={() => act('Revive', { world: snap.world })}>
              <CheckCircle2 className="size-3" />恢复存活
            </GlassButton>
            <GlassButton variant="subtle" size="xs" onClick={() => act('ClearDead', { value: isS })}>
              {isS ? <ShieldCheck className="size-3" /> : <Trash2 className="size-3" />}
              {isS ? '核验已击杀' : '清已击杀'}
            </GlassButton>
            <GlassButton variant="subtle" size="xs" onClick={() => act('Clear', { world: snap.world })}>
              <Trash2 className="size-3" />清空本页
            </GlassButton>
          </div>
          <div className="flex items-center gap-1">
            {!isS && (
              <>
                <GlassTooltip
                  content={snap.crystalConductor?.active ? '停止水晶带车' : '开启水晶带车（原地喊话）'}
                  sub="首播当前怪 → 开怪掉血1s确认后 /sh 喊话血量与标点 → 低于25%预告下一只 → 本图清空自动水晶传送下一图"
                >
                  <GlassButton
                    variant={snap.crystalConductor?.active ? 'danger' : 'primary'}
                    size="xs"
                    onClick={() => extra(snap.crystalConductor?.active ? 'conductor-stop' : 'conductor-start')}
                  >
                    <Radio className={cn('size-3', snap.crystalConductor?.active && !snap.crystalConductor?.paused && 'animate-pulse')} />
                    {snap.crystalConductor?.active ? '停止带车' : '水晶带车'}
                  </GlassButton>
                </GlassTooltip>
                <GlassButton variant="glass" size="xs" onClick={() => act('Finder')}>
                  <Navigation className="size-3" />自动巡点
                </GlassButton>
              </>
            )}
            {isS && (
              <GlassButton variant="glass" size="xs" onClick={() => act('NarrowRift')}>
                <Zap className="size-3" />点位中心
              </GlassButton>
            )}
            <GlassButton variant="glass" size="xs" onClick={() => act('Macros')}>报点宏</GlassButton>
            <GlassButton variant="glass" size="xs" onClick={() => extra('next-mob')}>下一站</GlassButton>
          </div>
        </div>

        {/* A-Rank Stationary Crystal Conductor Live Card */}
        {!isS && snap.crystalConductor && (snap.crystalConductor.active || snap.crystalConductor.phase === 'completed') && (() => {
          const cc = snap.crystalConductor;
          const isLow = cc.currentSeen && cc.currentHpPercent < 25;
          const badgeTone =
            cc.phase === 'completed' ? 'success'
              : cc.paused ? 'warn'
                : cc.phase === 'teleporting' ? 'accent'
                  : cc.nextAnnounced || isLow ? 'danger'
                    : cc.phase === 'confirmingdamage' ? 'warn'
                      : 'a';
          return (
            <GlassCard className="shrink-0 space-y-2 border-sky-300/30 bg-gradient-to-r from-sky-500/14 via-indigo-500/10 to-fuchsia-500/12 px-3 py-2">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
                  <GlassBadge tone={badgeTone}>
                    <Radio className={cn('size-2.5', cc.active && !cc.paused && 'animate-pulse')} />
                    {cc.phaseLabel}
                  </GlassBadge>
                  {cc.currentName && (
                    <span className="truncate text-xs font-semibold text-[var(--lg-text)]">
                      {cc.currentName}
                    </span>
                  )}
                  {cc.currentMap && (
                    <span className="rounded-full bg-white/10 px-2 py-0.5 text-[10px] text-[var(--lg-text-secondary)]">
                      {cc.currentMap}
                    </span>
                  )}
                  {cc.totalCount > 0 && (
                    <span className="font-mono text-[10.5px] text-[var(--lg-text-muted)]">
                      剩余 {cc.remainingCount}/{cc.totalCount}
                    </span>
                  )}
                </div>
                <div className="flex shrink-0 items-center gap-1">
                  {cc.active && (
                    <>
                      <GlassTooltip content="立即补发喊话" sub="发送当前目标实时血量与坐标">
                        <GlassButton variant="glass" size="xs" onClick={() => extra('conductor-shout')}>
                          <Send className="size-3" />喊话
                        </GlassButton>
                      </GlassTooltip>
                      <GlassTooltip content={cc.paused ? '继续带车' : '暂停监控'}>
                        <GlassButton variant="glass" size="xs" onClick={() => extra('conductor-pause')}>
                          {cc.paused ? <Play className="size-3" /> : <Pause className="size-3" />}
                          {cc.paused ? '继续' : '暂停'}
                        </GlassButton>
                      </GlassTooltip>
                      <GlassTooltip content="跳过当前怪" sub="标记为已击杀并切换下一只">
                        <GlassButton variant="subtle" size="xs" onClick={() => extra('conductor-skip')}>
                          <SkipForward className="size-3" />跳过
                        </GlassButton>
                      </GlassTooltip>
                    </>
                  )}
                  <GlassButton variant={cc.active ? 'danger' : 'glass'} size="xs" onClick={() => extra('conductor-stop')}>
                    {cc.active ? '停止' : '收起'}
                  </GlassButton>
                </div>
              </div>

              {/* Live HP Progress Bar */}
              {cc.active && cc.currentName && (
                <div className="space-y-1">
                  <div className="flex items-center justify-between text-[10.5px]">
                    <span className="truncate text-[var(--lg-text-secondary)]">{cc.status}</span>
                    <span className={cn('ml-2 shrink-0 font-mono font-semibold', isLow ? 'text-rose-300' : 'text-sky-200')}>
                      {cc.currentSeen ? `${cc.currentHpPercent.toFixed(1)}%` : '等待全图可见'}
                    </span>
                  </div>
                  <div className="relative h-2 w-full overflow-hidden rounded-full bg-white/10">
                    <motion.div
                      initial={false}
                      animate={{ width: `${cc.currentSeen ? Math.max(0, Math.min(100, cc.currentHpPercent)) : 0}%` }}
                      transition={{ duration: 0.25 }}
                      className={cn(
                        'h-full rounded-full',
                        isLow
                          ? 'bg-gradient-to-r from-rose-500 to-amber-400 shadow-[0_0_10px_rgba(244,63,94,0.6)]'
                          : 'bg-gradient-to-r from-sky-400 to-emerald-400 shadow-[0_0_8px_rgba(56,189,248,0.45)]',
                      )}
                    />
                    <span
                      title="25% 预告线"
                      className="pointer-events-none absolute top-0 bottom-0 left-1/4 w-[1.5px] bg-white/55"
                    />
                  </div>
                  {cc.nextName && (
                    <div className="truncate text-[10px] text-[var(--lg-text-muted)]">
                      下一站：{cc.nextMap ? `【${cc.nextMap}】` : ''}{cc.nextName}
                      {cc.nextAnnounced && <span className="ml-1.5 text-amber-200">· 已预告</span>}
                    </div>
                  )}
                </div>
              )}
              {cc.phase === 'completed' && (
                <div className="text-[11px] text-emerald-200">{cc.status}</div>
              )}
            </GlassCard>
          );
        })()}

        {/* Inline Clear Confirmation Banner */}
        {snap.clear && (
          <GlassCard className="flex shrink-0 items-center justify-between gap-2 border-rose-400/40 bg-rose-500/18 px-3 py-2 text-xs">
            <span>
              确认清空 <strong>{snap.clear.scope}</strong>（共 {snap.clear.count} 条记录 / {snap.clear.worldCount} 服）？可从备份撤销。
            </span>
            <div className="flex items-center gap-1.5">
              <GlassButton variant="danger" size="xs" onClick={() => act('ConfirmClear', { key: snap.clear!.token })}>确认清空</GlassButton>
              <GlassButton variant="glass" size="xs" onClick={() => act('CancelClear', { key: snap.clear!.token })}>取消</GlassButton>
            </div>
          </GlassCard>
        )}

        {/* Roster List */}
        <div className="lg-card flex min-h-0 flex-1 flex-col overflow-hidden p-0">
          {snap.rows.length === 0 ? (
            <GlassEmpty
              icon={isS ? <Flame className="size-5" /> : <Crosshair className="size-5" />}
              title={`暂无${rank}怪记录`}
              desc="开启上方「录制」同步 Sonar/雀巢播报，或导入分享码。"
            />
          ) : (
            <div ref={listScrollRef} className="lg-scroll-fade min-h-0 flex-1 overflow-y-auto p-1.5">
              <div className={cn('space-y-1', dragState && 'select-none')}>
                {snap.rows.map((row: TrainRow) => {
                  const isSS = row.name.startsWith('[SS]');
                  const isDragging = dragState?.key === row.key;
                  const showLineBefore = dropTarget?.key === row.key && !dropTarget.after;
                  const showLineAfter = dropTarget?.key === row.key && dropTarget.after;
                  return (
                    <motion.div
                      key={row.key || `miss-${row.territory}-${row.name}`}
                      layout={!dragState}
                      transition={SPRING_LIQUID}
                      title={row.tooltip}
                      data-dalamud-interactive=""
                      data-row-key={row.missing ? '' : row.key}
                      data-row-world={row.worldId}
                      onPointerDown={(e) => {
                        if (row.missing || e.button !== 0) return;
                        if ((e.target as HTMLElement).closest('button')) return;
                        dragPendingRef.current = {
                          key: row.key,
                          worldId: row.worldId,
                          startY: e.clientY,
                          pointerId: e.pointerId,
                          active: false,
                        };
                      }}
                      onClick={() => {
                        if (suppressClickRef.current || row.missing) return;
                        act('SelectOnly', { world: snap.world, key: row.key });
                      }}
                      onDoubleClick={() => {
                        if (suppressClickRef.current || row.missing) return;
                        act('Select', { world: snap.world, key: row.key });
                      }}
                      className={cn(
                        'group relative flex items-center gap-2 rounded-[13px] border px-2 py-1.5 text-xs transition',
                        row.missing
                          ? 'border-dashed border-white/12 bg-white/[0.02] opacity-55 cursor-default'
                          : isDragging
                            ? 'z-20 scale-[1.01] border-[var(--lg-accent)] bg-[var(--lg-accent-soft)] opacity-80 shadow-[0_10px_28px_rgba(0,0,0,0.42)] cursor-grabbing'
                            : row.selected
                              ? 'border-[var(--lg-accent)] bg-[var(--lg-accent-soft)] shadow-[inset_0_1px_0_rgba(255,255,255,0.28)] cursor-grab'
                              : row.isLeaderCurrent
                                ? 'border-amber-300/45 bg-amber-500/16 cursor-grab'
                                : 'border-white/10 bg-white/[0.04] hover:border-white/24 hover:bg-white/[0.09] cursor-grab',
                        row.dead && !isDragging && 'opacity-50',
                      )}
                    >
                      {showLineBefore && (
                        <div className="pointer-events-none absolute -top-[3px] right-2 left-2 z-30 flex items-center">
                          <span className="size-2 rounded-full bg-sky-300 shadow-[0_0_8px_#7dd3fc]" />
                          <span className="h-[2px] flex-1 rounded-full bg-gradient-to-r from-sky-300 via-sky-400 to-sky-300/30 shadow-[0_0_10px_rgba(56,189,248,0.85)]" />
                        </div>
                      )}
                      {showLineAfter && (
                        <div className="pointer-events-none absolute right-2 -bottom-[3px] left-2 z-30 flex items-center">
                          <span className="size-2 rounded-full bg-sky-300 shadow-[0_0_8px_#7dd3fc]" />
                          <span className="h-[2px] flex-1 rounded-full bg-gradient-to-r from-sky-300 via-sky-400 to-sky-300/30 shadow-[0_0_10px_rgba(56,189,248,0.85)]" />
                        </div>
                      )}

                      {/* Drag Handle Indicator */}
                      {!row.missing ? (
                        <span
                          aria-hidden="true"
                          className="flex shrink-0 items-center text-white/25 transition group-hover:text-white/65"
                        >
                          <GripVertical className="size-3.5" />
                        </span>
                      ) : (
                        <span className="w-3.5 shrink-0" />
                      )}

                      {/* Dead / Status Toggle */}
                      <button
                        type="button"
                        disabled={row.missing}
                        title={row.dead ? '标记为存活' : '标记为已击杀'}
                        onClick={(e) => {
                          e.stopPropagation();
                          act('Dead', { world: snap.world, key: row.key, value: !row.dead });
                        }}
                        className={cn(
                          'flex size-5 shrink-0 items-center justify-center rounded-full border transition cursor-pointer',
                          row.missing
                            ? 'border-white/15'
                            : row.dead
                              ? 'border-rose-400/50 bg-rose-500/28 text-rose-200'
                              : 'border-emerald-400/45 bg-emerald-500/20 text-emerald-200 hover:bg-emerald-500/35',
                        )}
                      >
                        {row.dead ? <Skull className="size-3" /> : !row.missing && <span className="size-1.5 rounded-full bg-emerald-300" />}
                      </button>

                      {/* Main Info */}
                      <div className="min-w-0 flex-1">
                        <div className="flex items-center gap-1.5">
                          <span className={cn('truncate font-semibold', row.dead && 'line-through')}>
                            {row.name}
                          </span>
                          {isSS && <GlassBadge tone="ss">SS</GlassBadge>}
                          {row.useRiftMacro && <GlassBadge tone="minion">狭缝</GlassBadge>}
                          {snap.allWorlds && row.worldName && (
                            <GlassBadge tone="neutral">{row.worldName}</GlassBadge>
                          )}
                          {row.instance > 0 && (
                            <span className="rounded bg-white/10 px-1 font-mono text-[9.5px] text-[var(--lg-text-secondary)]">
                              {row.instance}线
                            </span>
                          )}
                          {row.originIcon !== 'none' && (
                            <img
                              src={resourceUrl(`static/${row.originIcon}.png`)}
                              alt={row.originIcon}
                              className="size-3.5 rounded-sm opacity-85"
                              onError={(e) => { (e.currentTarget as HTMLImageElement).style.display = 'none'; }}
                            />
                          )}
                        </div>
                        <div className="flex items-center gap-2 text-[10.5px] text-[var(--lg-text-muted)]">
                          <span className="truncate">{row.map}</span>
                          {isS && row.trigger && (
                            <span className="truncate text-amber-200/90">触发：{row.trigger}</span>
                          )}
                          {row.missing && <span>尚未发现</span>}
                        </div>
                      </div>

                      {/* Row Action Pills */}
                      {!row.missing && (
                        <div className="flex shrink-0 items-center gap-1 opacity-90 transition group-hover:opacity-100">
                          <GlassTooltip content="打开地图标点" sub="在游戏地图中定位并标旗">
                            <GlassButton
                              variant="icon"
                              className="size-8"
                              onClick={(e) => { e.stopPropagation(); act('Map', { world: snap.world, key: row.key }); }}
                            >
                              <MapPin className="size-4" />
                            </GlassButton>
                          </GlassTooltip>
                          <GlassTooltip
                            content={row.canTeleport ? '传送最近水晶' : '暂不可传送'}
                            sub={row.teleportTooltip || undefined}
                            tone={row.canTeleport ? 'default' : 'warn'}
                          >
                            <GlassButton
                              variant="icon"
                              className="size-8"
                              disabled={!row.canTeleport}
                              onClick={(e) => { e.stopPropagation(); act('Teleport', { world: snap.world, key: row.key }); }}
                            >
                              <Zap className="size-4" />
                            </GlassButton>
                          </GlassTooltip>
                          <GlassTooltip
                            content={row.canMove ? '自动前往（轮椅寻路）' : '自动前往 · 当前不可用'}
                            sub={row.canMove ? '调用 Navex / vnavmesh 自动飞行前往该坐标' : (row.moveReason || '请确认在同一服/图/分线且已启用 Navex 或 vnavmesh')}
                            tone={row.canMove ? 'default' : 'warn'}
                          >
                            <GlassButton
                              variant="icon"
                              disabled={!row.canMove}
                              className={cn(
                                'size-8 rounded-[10px] border transition',
                                row.canMove
                                  ? '!border-sky-200/60 !bg-[linear-gradient(180deg,#3b9eff_0%,#0b63e5_60%,#084bb8_100%)] !text-white !shadow-[0_4px_14px_rgba(10,115,255,0.48),inset_0_1.5px_1px_rgba(255,255,255,0.65),inset_0_-1.5px_2px_rgba(0,25,85,0.35)] hover:brightness-110'
                                  : '!border-sky-300/20 !bg-[linear-gradient(180deg,rgba(40,98,175,0.38)_0%,rgba(16,52,115,0.38)_100%)] !text-sky-100/60',
                              )}
                              onClick={(e) => { e.stopPropagation(); act('Move', { world: snap.world, key: row.key }); }}
                            >
                              <WheelchairNavIcon className="size-[18px]" />
                            </GlassButton>
                          </GlassTooltip>
                          <GlassTooltip content="发送坐标宏" sub="向聊天频道发送预设报点宏">
                            <GlassButton
                              variant="icon"
                              className="size-8"
                              onClick={(e) => { e.stopPropagation(); act('Coordinates', { world: snap.world, key: row.key }); }}
                            >
                              <Send className="size-4" />
                            </GlassButton>
                          </GlassTooltip>
                          {isS && (
                            <GlassTooltip content="编辑 / 感谢触发人">
                              <GlassButton
                                variant="icon"
                                className="size-8"
                                onClick={(e) => { e.stopPropagation(); act('EditTrigger', { world: snap.world, key: row.key }); }}
                              >
                                <Heart className="size-4 text-rose-300" />
                              </GlassButton>
                            </GlassTooltip>
                          )}
                          <GlassTooltip content="删除此条记录" sub="可通过备份快照恢复">
                            <GlassButton
                              variant="icon"
                              className="size-8 hover:!bg-rose-500/75 hover:!text-white"
                              onClick={(e) => { e.stopPropagation(); act('RemoveRow', { world: snap.world, key: row.key }); }}
                            >
                              <Trash2 className="size-4" />
                            </GlassButton>
                          </GlassTooltip>
                        </div>
                      )}
                    </motion.div>
                  );
                })}
              </div>
            </div>
          )}
        </div>
      </div>

      {/* Settings Modal */}
      <GlassModal open={settingsOpen} title={`${rank} 车设置`} onClose={() => setSettingsOpen(false)}>
        <div className="divide-y divide-[var(--lg-border-subtle)]">
          <GlassSwitch label="显示未发现占位" description="在已有记录的版本下补齐缺失怪" checked={snap.settings.showMissingRoster} onChange={(v) => setOpt('missing', v)} />
          <GlassSwitch label="聊天栏显示下一站坐标" checked={snap.settings.showInChat} onChange={(v) => setOpt('show-in-chat', v)} />
          <GlassSwitch label="发送时转换文字坐标为地图链接" checked={snap.settings.convertCoords} onChange={(v) => setOpt('convert-coords', v)} />
          <GlassSwitch label="屏蔽词自动加点保护" checked={snap.settings.separateNames} onChange={(v) => setOpt('separate-names', v)} />
          <GlassSwitch label={`录制 Sonar ${rank} 怪`} checked={snap.settings.captureSonar} onChange={(v) => setOpt('capture-sonar', v)} />
          <GlassSwitch label={`录制雀巢存活 ${rank} 怪`} checked={snap.settings.captureNest} onChange={(v) => setOpt('capture-nest', v)} />
          <GlassSwitch label={`同步 Sonar ${rank} 怪击杀标记`} checked={snap.settings.syncKills} onChange={(v) => setOpt('sync-kills', v)} />
          <GlassSwitch label={`自动监测 ${rank} 怪死亡`} checked={snap.settings.deathMonitor} onChange={(v) => setOpt('death-monitor', v)} />
          <GlassSwitch label="下一站命令打开地图" checked={snap.settings.openMap} onChange={(v) => setOpt('open-map', v)} />
          <GlassSwitch label="下一站命令自动传送水晶" checked={snap.settings.teleportCmd} onChange={(v) => setOpt('teleport-cmd', v)} />
          {!isS && <GlassSwitch label="外部 IPC 导入时自动弹出" checked={snap.settings.ipcOpen} onChange={(v) => setOpt('ipc-open', v)} />}
        </div>
      </GlassModal>

      {/* Export / Import Modal */}
      <GlassModal open={transferOpen} title={`${rank} 车分享码导出与导入`} onClose={() => setTransferOpen(false)}>
        <div className="space-y-3">
          <div>
            <div className="mb-1 flex items-center justify-between text-[11px] font-medium text-[var(--lg-text-secondary)]">
              <span>当前车序分享码</span>
              <GlassButton variant="glass" size="xs" onClick={copyExport}>
                <ClipboardCopy className="size-3" />
                {copied ? '已复制' : '复制'}
              </GlassButton>
            </div>
            <GlassTextarea rows={3} value={snap.exportCode} onChange={() => {}} />
          </div>
          <div>
            <div className="mb-1 flex items-center justify-between text-[11px] font-medium text-[var(--lg-text-secondary)]">
              <span>粘贴分享码导入</span>
              <GlassButton
                variant="subtle"
                size="xs"
                onClick={async () => {
                  const res = await invoke<{ text?: string }>('rankas.clipboard.read').catch(() => ({ text: '' }));
                  if (res?.text) {
                    setImportText(res.text);
                    extra('import-parse', res.text);
                  }
                }}
              >
                <ClipboardPaste className="size-3" />读取剪贴板
              </GlassButton>
            </div>
            <GlassTextarea
              rows={3}
              value={importText}
              placeholder="在此粘贴分享码…"
              onChange={(v) => {
                setImportText(v);
                setImportMessage('');
                extra('import-parse', v);
              }}
            />
            {importMessage && (
              <div className="mt-1.5 text-[11px] text-amber-200">{importMessage}</div>
            )}
            {snap.importCount > 0 && (
              <div className="mt-2 flex items-center justify-between rounded-xl border border-emerald-300/30 bg-emerald-500/12 px-2.5 py-1.5 text-[11px]">
                <span>已解析 {snap.importCount} 条记录</span>
                <div className="flex gap-1.5">
                  <GlassButton
                    variant="primary"
                    size="xs"
                    onClick={async () => {
                      const res = await invoke<{ ok?: boolean; message?: string }>('rankas.train.extra', { rank, action: 'import-new', text: '', flag: true }).catch(() => ({ ok: false, message: '导入请求失败' }));
                      if (res?.ok) {
                        setImportText('');
                        setImportMessage('');
                        setTransferOpen(false);
                      } else {
                        setImportMessage(res?.message || '导入失败');
                      }
                    }}
                  >
                    合并新记录
                  </GlassButton>
                  <GlassButton
                    variant="danger"
                    size="xs"
                    onClick={async () => {
                      const res = await invoke<{ ok?: boolean; message?: string }>('rankas.train.extra', { rank, action: 'import-all', text: '', flag: false }).catch(() => ({ ok: false, message: '导入请求失败' }));
                      if (res?.ok) {
                        setImportText('');
                        setImportMessage('');
                        setTransferOpen(false);
                      } else {
                        setImportMessage(res?.message || '导入失败');
                      }
                    }}
                  >
                    覆盖导入
                  </GlassButton>
                </div>
              </div>
            )}
          </div>
        </div>
      </GlassModal>

      {/* Backups Modal */}
      <GlassModal open={backupsOpen} title="备份快照撤销" onClose={() => setBackupsOpen(false)}>
        {snap.backups.length === 0 ? (
          <GlassEmpty icon={<History className="size-5" />} title="暂无备份快照" desc="执行清空或导入前会自动保留最近 10 次记录。" />
        ) : (
          <div className="space-y-1.5">
            {snap.backups.map((b) => (
              <div key={b.id} className="lg-card flex items-center justify-between gap-2 px-3 py-2">
                <div className="min-w-0">
                  <div className="truncate font-medium">{b.operation}</div>
                  <div className="font-mono text-[10.5px] text-[var(--lg-text-muted)]">
                    {b.createdUtc} · {b.worldCount} 服 / {b.recordCount} 条
                  </div>
                </div>
                <GlassButton
                  variant="glass"
                  size="xs"
                  onClick={() => {
                    extra('backup-restore', b.id);
                    setBackupsOpen(false);
                  }}
                >
                  恢复
                </GlassButton>
              </div>
            ))}
          </div>
        )}
      </GlassModal>

      {/* S-Rank Queue Tail Modal */}
      <GlassModal open={queueOpen} title="跨服排队人数估算" onClose={() => setQueueOpen(false)}>
        <div className="space-y-3">
          <div className="text-[11px] text-[var(--lg-text-secondary)]">
            当前估算：<strong>{snap.queueEstimate}</strong>
          </div>
          <GlassInput type="number" value={queueInput} placeholder="手动校准队尾人数（例如 45）" onChange={setQueueInput} />
          <div className="flex flex-wrap gap-1.5">
            <GlassButton variant="primary" size="xs" onClick={() => { extra('queue-set-tail', queueInput); setQueueOpen(false); }}>应用人数</GlassButton>
            <GlassButton variant="glass" size="xs" onClick={() => { extra('queue-clear-tail'); setQueueOpen(false); }}>清除手动值</GlassButton>
            <GlassButton variant="subtle" size="xs" onClick={() => { extra('queue-reset-samples'); setQueueOpen(false); }}>重置样本</GlassButton>
          </div>
        </div>
      </GlassModal>
    </GlassWindowShell>
  );
}
