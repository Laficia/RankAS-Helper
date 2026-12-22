import {
  ArrowDown,
  ArrowUp,
  ClipboardCopy,
  Clock,
  Crosshair,
  GripVertical,
  Heart,
  MessageSquareCode,
  PictureInPicture2,
  Pin,
  Plus,
  Send,
  Settings2,
  Square,
  Trash2,
  UserPlus,
  X,
} from 'lucide-react';
import { useEffect, useState } from 'react';
import {
  GlassButton,
  GlassCard,
  GlassEmpty,
  GlassInput,
  GlassModal,
  GlassSegmented,
  GlassTextarea,
  GlassTooltip,
  GlassWindowShell,
  cn,
} from '@/components/glass/GlassPrimitives';
import { invoke, syncDalamudRegions, useDalamudChannel, useDalamudWindow } from '@/sdk/dalamud';
import { MOCK_MACRO } from '@/sdk/mockData';
import type { MacroSnapshot, RouteId, WebUiPrefs } from '@/sdk/types';

function QuickMacroButtons({
  snap,
  onCmd,
  compact = false,
}: {
  snap: MacroSnapshot;
  onCmd: (key: string, value?: string, target?: string, after?: boolean) => void;
  compact?: boolean;
}) {
  const currentShout = snap.shouts.find((s) => s.id === 'current');
  return (
    <div className={cn('flex flex-wrap items-center', compact ? 'gap-1' : 'gap-1.5')}>
      {snap.collection.map((item) => (
        <GlassTooltip key={item.id} content={item.name} sub={item.preview || undefined}>
          <GlassButton
            variant={item.builtIn ? 'primary' : 'glass'}
            size="xs"
            disabled={!item.copyOnly && snap.busy}
            onClick={() => onCmd('send', item.id)}
          >
            {item.copyOnly ? <ClipboardCopy className="size-3" /> : <Send className="size-3" />}
            {item.name}
          </GlassButton>
        </GlassTooltip>
      ))}
      <GlassTooltip
        content="当前目标报点"
        sub={currentShout?.text || '发送喊话模板中的「当前目标报点」宏'}
      >
        <GlassButton
          variant="glass"
          size="xs"
          disabled={snap.busy}
          className="!border-amber-300/45 !bg-gradient-to-b !from-amber-400/32 !to-orange-500/24 !text-amber-50 hover:!brightness-115"
          onClick={() => onCmd('shout-send', '', 'current')}
        >
          <Crosshair className="size-3 text-amber-200" />
          当前目标报点
        </GlassButton>
      </GlassTooltip>
    </div>
  );
}

/**
 * Standalone floating Liquid Glass quick-macro bar that stays on top of the game UI.
 */
export function MacroBarView({ prefs }: { prefs: WebUiPrefs }) {
  const snap = useDalamudChannel<MacroSnapshot>('rankas.macro', MOCK_MACRO);
  const win = useDalamudWindow();

  const cmd = (key: string, value = '', target = '', after = false) =>
    invoke('rankas.macro', { key, value, target, after }).catch(() => {});

  useEffect(() => {
    syncDalamudRegions();
  }, [snap.collection.length, snap.busy]);

  return (
    <div data-dalamud-window="" className="flex h-full w-full items-center justify-center p-1.5">
      <div
        data-dalamud-drag=""
        data-dalamud-material="glass"
        data-dalamud-blur={(3.0 * prefs.blurScale).toFixed(2)}
        data-dalamud-refraction="18"
        data-dalamud-chroma="2.4"
        data-dalamud-edge="24"
        data-dalamud-warp="1.2"
        data-dalamud-tint="#ffffff18"
        data-dalamud-tint-strength="0.08"
        className="lg-shell relative flex h-full w-full cursor-move items-center gap-1.5 rounded-[18px] px-2 py-1.5"
      >
        {/* Left drag indicator */}
        <span
          title="拖动移动悬浮条位置"
          className="flex shrink-0 items-center text-white/40 hover:text-white/75"
        >
          <GripVertical className="size-3.5" />
        </span>

        {/* Macro pills area */}
        <div
          data-dalamud-no-drag=""
          className="flex min-w-0 flex-1 flex-wrap items-center gap-1 overflow-y-auto py-0.5 pr-1"
        >
          <QuickMacroButtons snap={snap} onCmd={cmd} compact />
        </div>

        {/* Right utility controls */}
        <div data-dalamud-no-drag="" className="flex shrink-0 items-center gap-1 pr-2">
          {snap.busy && (
            <GlassTooltip content="取消正在发送的宏">
              <GlassButton variant="danger" size="xs" onClick={() => cmd('cancel')}>
                <Square className="size-2.5" />
              </GlassButton>
            </GlassTooltip>
          )}
          <GlassTooltip content={win.isTopMost ? '取消置顶' : '始终置顶于游戏界面上方'}>
            <GlassButton
              variant="icon"
              active={win.isTopMost}
              className="size-6"
              onClick={() => window.dalamud?.window?.setTopMost(!win.isTopMost)}
            >
              <Pin className="size-3" />
            </GlassButton>
          </GlassTooltip>
          <GlassTooltip content="打开报点宏主窗口">
            <GlassButton
              variant="icon"
              className="size-6"
              onClick={() => invoke('rankas.openRoute', { route: 'macro', toggle: false }).catch(() => {})}
            >
              <Settings2 className="size-3" />
            </GlassButton>
          </GlassTooltip>
          <GlassTooltip content="关闭悬浮条">
            <GlassButton
              variant="icon"
              className="size-6 hover:!bg-rose-500/80 hover:!text-white"
              onClick={() => window.dalamud?.window?.close()}
            >
              <X className="size-3" />
            </GlassButton>
          </GlassTooltip>
        </div>

        {/* Resize corner handle */}
        <div
          data-dalamud-resize="se"
          data-dalamud-interactive=""
          title="拖动调整悬浮条尺寸"
          className="absolute right-1 bottom-1 flex size-3.5 cursor-nwse-resize items-end justify-end text-[var(--lg-text-muted)] opacity-55 transition hover:opacity-100"
        >
          <svg viewBox="0 0 12 12" className="size-2.5" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round">
            <path d="M10.5 3.5L3.5 10.5" />
            <path d="M10.5 7.5L7.5 10.5" />
          </svg>
        </div>
      </div>
    </div>
  );
}

export function MacroView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<MacroSnapshot>('rankas.macro', MOCK_MACRO);
  const [tab, setTab] = useState<'macros' | 'shouts' | 'triggers' | 'et'>('macros');
  const [shoutDrafts, setShoutDrafts] = useState<Record<string, string>>({});
  const [localName, setLocalName] = useState('');
  const [localText, setLocalText] = useState('');

  const selectedPage = snap.customPages.find((p) => p.id === snap.selectedId) ?? snap.customPages[0];

  useEffect(() => {
    if (selectedPage) {
      setLocalName(selectedPage.draftName);
      setLocalText(selectedPage.draftText);
    }
  }, [selectedPage?.id]);

  const cmd = (key: string, value = '', target = '', after = false) =>
    invoke('rankas.macro', { key, value, target, after }).catch(() => {});

  return (
    <GlassWindowShell
      route="macro"
      title="报点宏与触发人"
      subtitle={snap.selectedSMobName ? `S: ${snap.selectedSMobName}` : `${snap.sourceRank} 车`}
      icon={<MessageSquareCode className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <div className="flex items-center gap-1">
          {snap.busy && (
            <GlassButton variant="danger" size="xs" onClick={() => cmd('cancel')}>
              <Square className="size-2.5" />取消发送
            </GlassButton>
          )}
          <GlassSegmented
            id="macro-src"
            value={snap.sourceRank}
            onChange={(v) => cmd('source', v)}
            options={[
              { value: 'A', label: 'A车' },
              { value: 'S', label: 'S车' },
            ]}
          />
        </div>
      }
      footerLeft={snap.status || snap.variableHelp}
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2">
        <div className="flex shrink-0 flex-wrap items-center justify-between gap-2">
          <GlassSegmented
            id="macro-tab"
            value={tab}
            onChange={setTab}
            options={[
              { value: 'macros', label: '宏集合与自定义' },
              { value: 'shouts', label: '喊话模板' },
              { value: 'triggers', label: '触发人预填' },
              { value: 'et', label: 'ET 换算' },
            ]}
          />
        </div>

        {tab === 'macros' && (
          <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
            {/* Quick Collection Pills */}
            <GlassCard className="space-y-1.5">
              <div className="flex flex-wrap items-center justify-between gap-1.5">
                <span className="text-[11px] font-semibold text-[var(--lg-text-secondary)]">快捷宏集合（点击即发送/复制）</span>
                <div className="flex items-center gap-1.5">
                  <GlassTooltip content="弹出独立悬浮条" sub="将快捷宏集合独立悬浮于游戏界面上方（可自由拖动与置顶）">
                    <GlassButton
                      variant="glass"
                      size="xs"
                      onClick={() => invoke('rankas.openRoute', { route: 'macro-bar', toggle: true }).catch(() => {})}
                    >
                      <PictureInPicture2 className="size-3" />独立悬浮
                    </GlassButton>
                  </GlassTooltip>
                  <GlassButton variant="glass" size="xs" onClick={() => cmd('add')}>
                    <Plus className="size-3" />新增自定义宏
                  </GlassButton>
                </div>
              </div>
              <QuickMacroButtons snap={snap} onCmd={cmd} />
            </GlassCard>

            {/* Custom Page Editor */}
            {selectedPage ? (
              <GlassCard className="flex min-h-0 flex-1 flex-col gap-2">
                <div className="flex flex-wrap gap-1">
                  {snap.customPages.map((p) => (
                    <button
                      key={p.id}
                      type="button"
                      data-dalamud-interactive=""
                      onClick={() => cmd('pages', p.id)}
                      className={cn(
                        'rounded-full border px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
                        p.id === selectedPage.id
                          ? 'lg-lens-active border-white/40'
                          : 'border-white/12 bg-white/5 text-[var(--lg-text-secondary)] hover:bg-white/12',
                      )}
                    >
                      {p.tab}
                    </button>
                  ))}
                </div>
                <div className="flex items-center gap-2">
                  <GlassInput
                    value={localName}
                    placeholder="缩略名称"
                    className="max-w-[180px]"
                    onChange={(v) => {
                      setLocalName(v);
                      cmd(`name:${selectedPage.id}`, v);
                    }}
                  />
                  <GlassButton
                    variant="subtle"
                    size="xs"
                    active={selectedPage.pinned}
                    onClick={() => cmd(selectedPage.pinned ? 'unpin' : 'pin-selected', selectedPage.id)}
                  >
                    <Pin className="size-3" />
                    {selectedPage.pinned ? '已在集合中' : '加入集合'}
                  </GlassButton>
                  <GlassButton variant="danger" size="xs" onClick={() => cmd('delete', selectedPage.id)}>
                    <Trash2 className="size-3" />
                  </GlassButton>
                </div>
                <div className="flex flex-wrap gap-1">
                  {snap.quickTokens.map((tk) => (
                    <button
                      key={tk.token}
                      type="button"
                      title={tk.tip}
                      data-dalamud-interactive=""
                      onClick={() => {
                        const next = `${localText}${tk.token}`;
                        setLocalText(next);
                        cmd(`text:${selectedPage.id}`, next);
                      }}
                      className="rounded-full border border-sky-300/30 bg-sky-500/15 px-2 py-0.5 font-mono text-[10px] text-sky-100 hover:bg-sky-500/25 cursor-pointer"
                    >
                      {tk.token}
                    </button>
                  ))}
                </div>
                <GlassTextarea
                  rows={5}
                  className="min-h-[96px] flex-1"
                  value={localText}
                  onChange={(v) => {
                    setLocalText(v);
                    cmd(`text:${selectedPage.id}`, v);
                  }}
                />
                <div className="flex items-center justify-between">
                  <span className="truncate text-[10.5px] text-[var(--lg-text-muted)]">{snap.commandHelp}</span>
                  <div className="flex gap-1.5">
                    {selectedPage.copyOnly && (
                      <GlassButton variant="glass" size="xs" onClick={() => cmd('copy-text')}>
                        <ClipboardCopy className="size-3" />复制正文
                      </GlassButton>
                    )}
                    <GlassButton
                      variant="primary"
                      size="xs"
                      onClick={async () => {
                        await cmd(`name:${selectedPage.id}`, localName);
                        await cmd(`text:${selectedPage.id}`, localText);
                        await cmd('save');
                      }}
                    >
                      保存宏
                    </GlassButton>
                  </div>
                </div>
              </GlassCard>
            ) : (
              <GlassEmpty icon={<MessageSquareCode className="size-5" />} title="暂无自定义宏" desc="点击上方「新增自定义宏」创建。" />
            )}
          </div>
        )}

        {tab === 'shouts' && (
          <div className="min-h-0 flex-1 space-y-2 overflow-y-auto pr-0.5">
            {snap.shouts.map((sh) => {
              const val = shoutDrafts[sh.id] ?? sh.text;
              return (
                <GlassCard key={sh.id} className="space-y-1.5">
                  <div className="flex items-center justify-between">
                    <span className="text-xs font-semibold">{sh.label}</span>
                    <div className="flex gap-1">
                      {(sh.id === 'a' || sh.id === 's' || sh.id === 'current' || sh.id === 'split' || sh.id === 'queue') && (
                        <GlassButton variant="glass" size="xs" disabled={snap.busy} onClick={() => cmd('shout-send', '', sh.id)}>
                          <Send className="size-3" />发送
                        </GlassButton>
                      )}
                      <GlassButton variant="primary" size="xs" onClick={() => cmd('shout-save', val, sh.id)}>保存</GlassButton>
                    </div>
                  </div>
                  <GlassTextarea
                    rows={2}
                    value={val}
                    onChange={(v) => setShoutDrafts((prev) => ({ ...prev, [sh.id]: v }))}
                  />
                </GlassCard>
              );
            })}
          </div>
        )}

        {tab === 'triggers' && (
          <div className="grid min-h-0 flex-1 grid-cols-1 gap-2 overflow-y-auto sm:grid-cols-2">
            <GlassCard className="flex flex-col gap-2">
              <div className="flex items-center justify-between">
                <span className="flex items-center gap-1.5 text-xs font-semibold">
                  <Heart className="size-3.5 text-rose-300" />常用触发人预设
                </span>
                <GlassButton
                  variant="primary"
                  size="xs"
                  disabled={!snap.targetPlayer}
                  onClick={() => cmd('preset-add-target')}
                >
                  <UserPlus className="size-3" />
                  {snap.targetPlayer ? `添加 ${snap.targetPlayer.name}` : '未选中目标'}
                </GlassButton>
              </div>
              <div className="space-y-1 overflow-y-auto">
                {snap.triggerPresets.length === 0 ? (
                  <div className="py-6 text-center text-[11px] text-[var(--lg-text-muted)]">暂无预设，选中玩家后点击右上角添加</div>
                ) : (
                  snap.triggerPresets.map((p) => (
                    <div key={`${p.worldId}-${p.name}`} className="flex items-center justify-between rounded-xl border border-white/10 bg-white/5 px-2.5 py-1.5 text-xs">
                      <div className="min-w-0 truncate">
                        <span className="font-semibold">{p.name}</span>
                        <span className="ml-1.5 text-[10.5px] text-[var(--lg-text-muted)]">@{p.worldName}</span>
                      </div>
                      <div className="flex gap-0.5">
                        <GlassButton variant="icon" className="size-6" onClick={() => cmd('preset-move-index', String(p.index), '', false)}>
                          <ArrowUp className="size-3" />
                        </GlassButton>
                        <GlassButton variant="icon" className="size-6" onClick={() => cmd('preset-move-index', String(p.index), '', true)}>
                          <ArrowDown className="size-3" />
                        </GlassButton>
                        <GlassButton variant="icon" className="size-6 hover:!bg-rose-500/70" onClick={() => cmd('preset-remove-index', String(p.index))}>
                          <Trash2 className="size-3" />
                        </GlassButton>
                      </div>
                    </div>
                  ))
                )}
              </div>
            </GlassCard>

            <GlassCard className="flex flex-col gap-2">
              <div className="flex items-center justify-between">
                <span className="text-xs font-semibold">最近触发历史</span>
                <GlassButton variant="subtle" size="xs" onClick={() => cmd('history-clear')}>清空</GlassButton>
              </div>
              <div className="space-y-1 overflow-y-auto">
                {snap.triggerHistory.length === 0 ? (
                  <div className="py-6 text-center text-[11px] text-[var(--lg-text-muted)]">暂无历史记录</div>
                ) : (
                  snap.triggerHistory.map((h) => (
                    <div key={`${h.worldId}-${h.name}-${h.index}`} className="flex items-center justify-between rounded-xl border border-white/10 bg-white/5 px-2.5 py-1.5 text-xs">
                      <div className="min-w-0 truncate">
                        <span>{h.name}</span>
                        <span className="ml-1.5 text-[10.5px] text-[var(--lg-text-muted)]">@{h.worldName}</span>
                      </div>
                      <div className="flex gap-1">
                        <GlassButton variant="subtle" size="xs" onClick={() => cmd('history-promote', String(h.index))}>设预设</GlassButton>
                        <GlassButton variant="icon" className="size-6" onClick={() => cmd('history-remove', String(h.index))}>
                          <Trash2 className="size-3" />
                        </GlassButton>
                      </div>
                    </div>
                  ))
                )}
              </div>
            </GlassCard>
          </div>
        )}

        {tab === 'et' && (
          <GlassCard className="space-y-3">
            <div className="flex items-center gap-2 text-xs font-semibold">
              <Clock className="size-4 text-sky-300" />
              艾欧泽亚时间 (ET) → 本地时间换算
            </div>
            <GlassInput
              value={snap.etInput}
              placeholder="输入 ET 时间，例如 12:00、1200 或 0:30"
              onChange={(v) => cmd('et-input', v)}
            />
            {snap.etResult && (
              <div className="rounded-xl border border-sky-300/30 bg-sky-500/14 p-3 font-mono text-xs text-sky-100">
                {snap.etResult}
              </div>
            )}
          </GlassCard>
        )}
      </div>

      <GlassModal
        open={Boolean(snap.deletePendingId)}
        title="确认删除宏"
        onClose={() => cmd('delete-cancel')}
        footer={
          <>
            <GlassButton variant="glass" size="xs" onClick={() => cmd('delete-cancel')}>取消</GlassButton>
            <GlassButton variant="danger" size="xs" onClick={() => cmd('delete-confirm')}>确认删除</GlassButton>
          </>
        }
      >
        确定要删除「<strong>{snap.deletePendingName}</strong>」及其集合按钮吗？
      </GlassModal>
    </GlassWindowShell>
  );
}
