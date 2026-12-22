import { ClipboardCopy, Compass, Download, Upload, Video, VideoOff } from 'lucide-react';
import { useState } from 'react';
import {
  GlassBadge,
  GlassButton,
  GlassCard,
  GlassInput,
  GlassModal,
  GlassTextarea,
  GlassWindowShell,
} from '@/components/glass/GlassPrimitives';
import { invoke, useDalamudChannel } from '@/sdk/dalamud';
import { MOCK_SPAWNS } from '@/sdk/mockData';
import type { RouteId, SpawnsSnapshot, WebUiPrefs } from '@/sdk/types';

export function SpawnsView({
  prefs,
  onPrefsChange,
  onNavigate,
}: {
  prefs: WebUiPrefs;
  onPrefsChange: (p: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
}) {
  const snap = useDalamudChannel<SpawnsSnapshot>('rankas.spawns', MOCK_SPAWNS);
  const [importOpen, setImportOpen] = useState(false);
  const [importText, setImportText] = useState('');
  const [toast, setToast] = useState('');

  const act = <T = { ok: boolean; code?: string }>(action: string, extra: Record<string, unknown> = {}) =>
    invoke<T>('rankas.spawns', { action, ...extra }).catch(() => ({ ok: false } as T));

  const copyExport = async (mapId?: number) => {
    const res = await act<{ ok: boolean; code?: string }>(mapId ? 'export-map' : 'export-all', mapId ? { mapId } : {});
    if (res?.code) {
      await invoke('rankas.clipboard.copy', { text: res.code }).catch(() => {});
      setToast('已复制刷新点分享码');
      setTimeout(() => setToast(''), 1800);
    }
  };

  return (
    <GlassWindowShell
      route="spawns"
      title="刷新点查询与录制"
      subtitle={`${snap.rows.filter((r) => r.recording).length} 图录制中`}
      icon={<Compass className="size-3.5" />}
      prefs={prefs}
      onPrefsChange={onPrefsChange}
      onNavigate={onNavigate}
      headerActions={
        <div className="flex items-center gap-1">
          <GlassButton variant={snap.recordAll ? 'danger' : 'glass'} size="xs" onClick={() => act('toggle-all')}>
            {snap.recordAll ? <VideoOff className="size-3" /> : <Video className="size-3" />}
            {snap.recordAll ? '全停' : '全录'}
          </GlassButton>
          <GlassButton variant="icon" title="导出录制中的地图" onClick={() => copyExport()}>
            <Download className="size-3.5" />
          </GlassButton>
          <GlassButton variant="icon" title="导入刷新点" onClick={() => setImportOpen(true)}>
            <Upload className="size-3.5" />
          </GlassButton>
        </div>
      }
      footerLeft={toast || `共 ${snap.rows.length} 张地图`}
    >
      <div className="flex min-h-0 flex-1 flex-col gap-2">
        <GlassInput
          value={snap.filter}
          placeholder="搜索地图名称…"
          onChange={(v) => act('filter', { text: v })}
        />
        <div className="lg-card min-h-0 flex-1 overflow-y-auto p-1.5">
          <div className="space-y-1">
            {snap.rows.map((r) => (
              <div key={r.mapId} className="flex items-center justify-between gap-2 rounded-[12px] border border-white/10 bg-white/[0.04] px-3 py-2 text-xs">
                <div className="min-w-0">
                  <div className="flex items-center gap-1.5 font-semibold">
                    <span className="truncate">{r.mapName}</span>
                    {r.recording && <GlassBadge tone="danger">录制中</GlassBadge>}
                  </div>
                  <div className="font-mono text-[10.5px] text-[var(--lg-text-muted)]">
                    共 {r.pointCount} 点{r.takenCount > 0 ? ` · 已占 ${r.takenCount}` : ''}
                  </div>
                </div>
                <div className="flex items-center gap-1">
                  <GlassButton
                    variant={r.recording ? 'danger' : 'glass'}
                    size="xs"
                    onClick={() => act('toggle-map', { mapId: r.mapId })}
                  >
                    {r.recording ? <VideoOff className="size-3" /> : <Video className="size-3" />}
                    {r.recording ? '停止' : '录制'}
                  </GlassButton>
                  <GlassButton variant="icon" className="size-7" title="复制导出" onClick={() => copyExport(r.mapId)}>
                    <ClipboardCopy className="size-3" />
                  </GlassButton>
                </div>
              </div>
            ))}
          </div>
        </div>
      </div>

      <GlassModal
        open={importOpen}
        title="导入刷新点数据"
        onClose={() => { setImportOpen(false); act('import-clear'); }}
        footer={
          snap.importPreview.length > 0 ? (
            <>
              <GlassButton variant="glass" size="xs" onClick={() => { act('import-new'); setImportOpen(false); }}>仅导入新增</GlassButton>
              <GlassButton variant="danger" size="xs" onClick={() => { act('import-overwrite'); setImportOpen(false); }}>覆盖导入</GlassButton>
            </>
          ) : null
        }
      >
        <div className="space-y-2.5">
          <GlassTextarea
            rows={4}
            value={importText}
            placeholder="粘贴刷新点分享码…"
            onChange={(v) => { setImportText(v); act('import-parse', { text: v }); }}
          />
          {snap.importPreview.length > 0 && (
            <GlassCard className="space-y-1 text-[11px]">
              {snap.importPreview.map((p) => (
                <div key={p.mapId} className="flex justify-between">
                  <span>{p.mapName}</span>
                  <span className="font-mono">{p.pointCount} 点</span>
                </div>
              ))}
            </GlassCard>
          )}
        </div>
      </GlassModal>
    </GlassWindowShell>
  );
}
