import clsx, { type ClassValue } from 'clsx';
import {
  Compass,
  Crosshair,
  Flame,
  Map as MapIcon,
  MessageSquareCode,
  Minus,
  Moon,
  Navigation,
  Palette,
  Pin,
  PinOff,
  Plus,
  Radio,
  Sun,
  Timer,
  X,
} from 'lucide-react';
import { AnimatePresence, motion } from 'motion/react';
import { type ReactNode, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { twMerge } from 'tailwind-merge';
import { invoke, syncDalamudRegions, useDalamudWindow } from '@/sdk/dalamud';
import type { AccentPreset, RouteId, ThemeMode, WebUiPrefs } from '@/sdk/types';

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

export const SPRING_LIQUID = { type: 'spring' as const, stiffness: 420, damping: 32, mass: 0.78 };
export const SPRING_SHEET = { type: 'spring' as const, stiffness: 320, damping: 30, mass: 0.88 };

const NAV_ITEMS: { id: RouteId; label: string; icon: typeof Flame }[] = [
  { id: 'train-a', label: 'A车', icon: Crosshair },
  { id: 'train-s', label: 'S车', icon: Flame },
  { id: 'map', label: '地图', icon: MapIcon },
  { id: 'finder', label: '巡点', icon: Navigation },
  { id: 'points', label: '点位', icon: Radio },
  { id: 'macro', label: '报点宏', icon: MessageSquareCode },
  { id: 'counter', label: '计数', icon: Timer },
  { id: 'spawns', label: '刷新点', icon: Compass },
];

const ACCENTS: { id: AccentPreset; label: string; swatch: string }[] = [
  { id: 'glacier', label: '冰川蓝', swatch: 'linear-gradient(135deg,#5ac8fa,#0a84ff)' },
  { id: 'aurora', label: '极光紫', swatch: 'linear-gradient(135deg,#bf5af2,#5e5ce6)' },
  { id: 'amber', label: '琥珀金', swatch: 'linear-gradient(135deg,#ffd60a,#ff9f0a)' },
  { id: 'rose', label: '玫瑰粉', swatch: 'linear-gradient(135deg,#ff6482,#ff375f)' },
  { id: 'graphite', label: '石墨银', swatch: 'linear-gradient(135deg,#b8c4d8,#64748b)' },
];

export function GlassWindowShell({
  route,
  title,
  subtitle,
  icon,
  prefs,
  onPrefsChange,
  onNavigate,
  headerActions,
  footerLeft,
  footerRight,
  showNav = true,
  children,
}: {
  route: RouteId;
  title: string;
  subtitle?: string;
  icon?: ReactNode;
  prefs: WebUiPrefs;
  onPrefsChange: (patch: Partial<WebUiPrefs>) => void;
  onNavigate: (r: RouteId) => void;
  headerActions?: ReactNode;
  footerLeft?: ReactNode;
  footerRight?: ReactNode;
  showNav?: boolean;
  children: ReactNode;
}) {
  const win = useDalamudWindow();
  const [folded, setFolded] = useState(false);
  const [themeOpen, setThemeOpen] = useState(false);

  const closeWindow = () => {
    window.dalamud?.window?.close();
  };

  return (
    <div
      data-dalamud-window=""
      className="flex h-full w-full flex-col gap-2 overflow-hidden p-2 sm:p-2.5"
    >
      {/* Floating Liquid Glass Title Chrome */}
      <motion.header
        layout
        transition={SPRING_SHEET}
        data-dalamud-drag=""
        data-dalamud-material="acrylic"
        data-dalamud-blur={(3.4 * prefs.blurScale).toFixed(2)}
        data-dalamud-blur-noise="0.08"
        data-dalamud-refraction="14"
        data-dalamud-chroma="1.8"
        data-dalamud-edge="20"
        onUpdate={syncDalamudRegions}
        onAnimationComplete={syncDalamudRegions}
        className="lg-header relative z-20 flex shrink-0 cursor-move items-center justify-between gap-2 rounded-[20px] px-3 py-2"
      >
        <div className="flex min-w-0 items-center gap-2.5">
          {icon && (
            <div className="lg-lens-active flex size-7 shrink-0 items-center justify-center rounded-full">
              {icon}
            </div>
          )}
          <div className="min-w-0">
            <div className="flex items-center gap-1.5">
              <span className="truncate text-[13.5px] font-semibold tracking-tight text-[var(--lg-text)]">
                {title}
              </span>
              {subtitle && (
                <span className="hidden truncate rounded-full border border-[var(--lg-border-subtle)] bg-[var(--lg-inset-bg)] px-2 py-0.5 text-[10px] font-medium text-[var(--lg-text-muted)] sm:inline-block">
                  {subtitle}
                </span>
              )}
            </div>
          </div>
        </div>

        <div className="flex shrink-0 items-center gap-1.5" data-dalamud-no-drag="">
          {headerActions}

          {/* Liquid Glass Theme Popover */}
          <div className="relative">
            <GlassButton
              variant="icon"
              active={themeOpen}
              title="液态玻璃外观设置"
              onClick={() => setThemeOpen((v) => !v)}
            >
              <Palette className="size-3.5" />
            </GlassButton>
            <AnimatePresence>
              {themeOpen && (
                <motion.div
                  initial={{ opacity: 0, scale: 0.92, y: -6 }}
                  animate={{ opacity: 1, scale: 1, y: 0 }}
                  exit={{ opacity: 0, scale: 0.92, y: -6 }}
                  transition={SPRING_LIQUID}
                  className="lg-popover absolute top-9 right-0 z-50 w-60 p-3 text-xs"
                  data-dalamud-interactive=""
                >
                  <div className="mb-2 flex items-center justify-between font-semibold text-[var(--lg-text)]">
                    <span>液态玻璃外观</span>
                    <button
                      type="button"
                      className="rounded-full p-0.5 text-[var(--lg-text-muted)] hover:text-[var(--lg-text)]"
                      onClick={() => setThemeOpen(false)}
                    >
                      <X className="size-3.5" />
                    </button>
                  </div>
                  <div className="mb-2.5 grid grid-cols-3 gap-1 rounded-full bg-[var(--lg-inset-bg)] p-1">
                    {(['auto', 'dark', 'light'] as ThemeMode[]).map((m) => (
                      <button
                        key={m}
                        type="button"
                        onClick={() => onPrefsChange({ themeMode: m })}
                        className={cn(
                          'flex items-center justify-center gap-1 rounded-full py-1 text-[11px] font-medium transition',
                          prefs.themeMode === m
                            ? 'bg-[var(--lg-thumb-bg)] text-slate-900 shadow-sm'
                            : 'text-[var(--lg-text-secondary)] hover:text-[var(--lg-text)]',
                        )}
                      >
                        {m === 'dark' ? <Moon className="size-3" /> : m === 'light' ? <Sun className="size-3" /> : null}
                        {m === 'auto' ? '跟随' : m === 'dark' ? '深色' : '浅色'}
                      </button>
                    ))}
                  </div>
                  <div className="mb-1 text-[10.5px] font-medium text-[var(--lg-text-muted)]">晶体折射色系</div>
                  <div className="mb-3 flex items-center justify-between gap-1.5">
                    {ACCENTS.map((a) => (
                      <button
                        key={a.id}
                        type="button"
                        title={a.label}
                        onClick={() => onPrefsChange({ accentPreset: a.id })}
                        className={cn(
                          'size-7 rounded-full border transition hover:scale-110',
                          prefs.accentPreset === a.id
                            ? 'scale-110 border-white ring-2 ring-[var(--lg-accent)]'
                            : 'border-white/30',
                        )}
                        style={{ background: a.swatch }}
                      />
                    ))}
                  </div>
                  <div className="space-y-1.5">
                    <div className="flex items-center justify-between text-[11px] text-[var(--lg-text-secondary)]">
                      <span>毛玻璃折射强度</span>
                      <span className="font-mono">{prefs.blurScale.toFixed(1)}x</span>
                    </div>
                    <GlassSlider
                      min={0.3}
                      max={1.8}
                      step={0.1}
                      value={prefs.blurScale}
                      onChange={(v) => onPrefsChange({ blurScale: v })}
                    />
                  </div>
                </motion.div>
              )}
            </AnimatePresence>
          </div>

          <GlassButton
            variant="icon"
            active={win.isPinned}
            title={win.isPinned ? '取消锁定位置' : '锁定位置'}
            onClick={() => window.dalamud?.window?.setPinned(!win.isPinned)}
          >
            {win.isPinned ? <Pin className="size-3.5" /> : <PinOff className="size-3.5" />}
          </GlassButton>

          <GlassButton
            variant="icon"
            title={folded ? '展开窗口' : '折叠为悬浮胶囊'}
            onClick={() => setFolded((v) => !v)}
          >
            {folded ? <Plus className="size-3.5" /> : <Minus className="size-3.5" />}
          </GlassButton>

          <GlassButton
            variant="icon"
            title="关闭窗口"
            className="hover:!bg-rose-500/80 hover:!text-white"
            onClick={closeWindow}
          >
            <X className="size-3.5" />
          </GlassButton>
        </div>
      </motion.header>

      <AnimatePresence initial={false} mode="popLayout">
        {!folded ? (
          <motion.div
            key="body"
            initial={{ opacity: 0, scaleY: 0.94, y: -6 }}
            animate={{ opacity: 1, scaleY: 1, y: 0 }}
            exit={{ opacity: 0, scaleY: 0.9, y: -10 }}
            transition={SPRING_SHEET}
            style={{ originY: 0 }}
            data-dalamud-material="glass"
            data-dalamud-blur={(2.8 * prefs.blurScale).toFixed(2)}
            data-dalamud-refraction="18"
            data-dalamud-chroma="2.4"
            data-dalamud-edge="26"
            data-dalamud-warp="1.2"
            data-dalamud-tint="#ffffff18"
            data-dalamud-tint-strength="0.08"
            onAnimationStart={syncDalamudRegions}
            onUpdate={syncDalamudRegions}
            onAnimationComplete={syncDalamudRegions}
            className="lg-shell flex min-h-0 flex-1 flex-col overflow-hidden"
          >
            {/* Optional Quick-Switch Glass Pill Bar */}
            {showNav && (
              <div className="flex shrink-0 items-center gap-1 overflow-x-auto border-b border-[var(--lg-border-subtle)] px-2.5 py-1.5">
                {NAV_ITEMS.map((item) => {
                  const Icon = item.icon;
                  const active = item.id === route;
                  return (
                    <button
                      key={item.id}
                      type="button"
                      data-dalamud-interactive=""
                      onClick={() => {
                        onNavigate(item.id);
                        invoke('rankas.openRoute', { route: item.id, toggle: false }).catch(() => {});
                      }}
                      className={cn(
                        'relative flex shrink-0 items-center gap-1 rounded-full px-2.5 py-1 text-[11px] font-medium transition',
                        active
                          ? 'text-[var(--lg-accent-ink)]'
                          : 'text-[var(--lg-text-secondary)] hover:bg-white/10 hover:text-[var(--lg-text)]',
                      )}
                    >
                      {active && (
                        <motion.span
                          layoutId={`nav-pill-${route}`}
                          transition={SPRING_LIQUID}
                          className="lg-lens-active absolute inset-0 rounded-full"
                        />
                      )}
                      <Icon className="relative z-10 size-3" />
                      <span className="relative z-10">{item.label}</span>
                    </button>
                  );
                })}
              </div>
            )}

            <div className="@container flex min-h-0 flex-1 flex-col overflow-hidden p-2.5 sm:p-3">
              {children}
            </div>

            {/* Subtle Liquid Glass Footer */}
            <footer className="relative flex shrink-0 items-center justify-between gap-2 border-t border-[var(--lg-border-subtle)] bg-[var(--lg-inset-bg)] px-3 py-1.5 text-[11px] text-[var(--lg-text-muted)]">
              <div className="min-w-0 flex-1 truncate">{footerLeft}</div>
              <div className="flex shrink-0 items-center gap-2 pr-4">
                {footerRight}
              </div>
              <div
                data-dalamud-resize="se"
                data-dalamud-interactive=""
                title="拖动右下角调整大小"
                className="absolute right-1 bottom-1 flex size-4 cursor-nwse-resize items-end justify-end p-0.5 text-[var(--lg-text-muted)] opacity-60 transition hover:opacity-100"
              >
                <svg viewBox="0 0 12 12" className="size-3" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round">
                  <path d="M10.5 3.5L3.5 10.5" />
                  <path d="M10.5 7.5L7.5 10.5" />
                </svg>
              </div>
            </footer>
          </motion.div>
        ) : (
          <motion.div
            key="passthrough"
            data-dalamud-passthrough=""
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            onAnimationComplete={syncDalamudRegions}
            className="flex-1 bg-transparent"
          />
        )}
      </AnimatePresence>
    </div>
  );
}

export function GlassCard({
  className,
  interactive,
  children,
  onClick,
}: {
  className?: string;
  interactive?: boolean;
  children: ReactNode;
  onClick?: () => void;
}) {
  return (
    <div
      data-dalamud-interactive={interactive ? '' : undefined}
      onClick={onClick}
      className={cn(
        'lg-card p-3 transition',
        interactive && 'lg-card-hover cursor-pointer',
        className,
      )}
    >
      {children}
    </div>
  );
}

export type GlassButtonVariant = 'glass' | 'primary' | 'subtle' | 'danger' | 'success' | 'icon';

export function GlassButton({
  variant = 'glass',
  active,
  size = 'sm',
  className,
  children,
  disabled,
  title,
  onClick,
  type = 'button',
}: {
  variant?: GlassButtonVariant;
  active?: boolean;
  size?: 'xs' | 'sm' | 'md';
  className?: string;
  children: ReactNode;
  disabled?: boolean;
  title?: string;
  onClick?: (e: React.MouseEvent<HTMLButtonElement>) => void;
  type?: 'button' | 'submit';
}) {
  const base =
    'inline-flex shrink-0 items-center justify-center gap-1.5 rounded-full font-medium transition active:scale-[0.95] disabled:pointer-events-none disabled:opacity-40 cursor-pointer';
  const sizes = {
    xs: 'px-2.5 py-0.5 text-[11px]',
    sm: 'px-3 py-1 text-[11.5px]',
    md: 'px-4 py-1.5 text-xs',
  };
  const styles: Record<GlassButtonVariant, string> = {
    glass: active
      ? 'lg-lens-active border'
      : 'lg-lens text-[var(--lg-text)] hover:brightness-110',
    primary: 'lg-lens-active border',
    subtle: active
      ? 'border border-[var(--lg-accent)] bg-[var(--lg-accent-soft)] text-[var(--lg-text)]'
      : 'border border-transparent bg-white/6 text-[var(--lg-text-secondary)] hover:bg-white/14 hover:text-[var(--lg-text)]',
    danger:
      'border border-rose-300/35 bg-gradient-to-b from-rose-500/80 to-rose-600/85 text-white shadow-[0_4px_14px_rgba(244,63,94,0.35),inset_0_1px_0_rgba(255,255,255,0.4)] hover:brightness-110',
    success:
      'border border-emerald-300/35 bg-gradient-to-b from-emerald-500/80 to-emerald-600/85 text-white shadow-[0_4px_14px_rgba(16,185,129,0.32),inset_0_1px_0_rgba(255,255,255,0.4)] hover:brightness-110',
    icon: active
      ? 'lg-lens-active size-7 rounded-full border p-0'
      : 'lg-lens size-7 rounded-full p-0 text-[var(--lg-text-secondary)] hover:text-[var(--lg-text)] hover:brightness-110',
  };
  return (
    <button
      type={type}
      title={title}
      disabled={disabled}
      data-dalamud-interactive=""
      onClick={onClick}
      className={cn(base, variant === 'icon' ? '' : sizes[size], styles[variant], className)}
    >
      {children}
    </button>
  );
}

export function GlassSegmented<T extends string | number>({
  id,
  options,
  value,
  onChange,
  className,
}: {
  id: string;
  options: { value: T; label: string; badge?: string | number }[];
  value: T;
  onChange: (v: T) => void;
  className?: string;
}) {
  return (
    <div
      className={cn(
        'inline-flex items-center gap-0.5 rounded-full border border-[var(--lg-border-subtle)] bg-[var(--lg-inset-bg)] p-0.5',
        className,
      )}
    >
      {options.map((opt) => {
        const active = opt.value === value;
        return (
          <button
            key={String(opt.value)}
            type="button"
            data-dalamud-interactive=""
            onClick={() => onChange(opt.value)}
            className={cn(
              'relative flex shrink-0 items-center gap-1 rounded-full px-2.5 py-1 text-[11px] font-medium transition cursor-pointer',
              active ? 'text-slate-900' : 'text-[var(--lg-text-secondary)] hover:text-[var(--lg-text)]',
            )}
          >
            {active && (
              <motion.span
                layoutId={`seg-${id}`}
                transition={SPRING_LIQUID}
                className="absolute inset-0 rounded-full"
                style={{ background: 'var(--lg-thumb-bg)', boxShadow: 'var(--lg-thumb-shadow)' }}
              />
            )}
            <span className="relative z-10 whitespace-nowrap">{opt.label}</span>
            {opt.badge !== undefined && (
              <span
                className={cn(
                  'relative z-10 rounded-full px-1.5 py-px font-mono text-[9.5px]',
                  active ? 'bg-slate-900/12 text-slate-800' : 'bg-white/10 text-[var(--lg-text-muted)]',
                )}
              >
                {opt.badge}
              </span>
            )}
          </button>
        );
      })}
    </div>
  );
}

export function GlassSwitch({
  checked,
  onChange,
  disabled,
  label,
  description,
}: {
  checked: boolean;
  onChange: (next: boolean) => void;
  disabled?: boolean;
  label?: string;
  description?: string;
}) {
  return (
    <label
      data-dalamud-interactive=""
      className={cn(
        'flex items-center justify-between gap-3 py-1',
        disabled ? 'opacity-45' : 'cursor-pointer',
      )}
    >
      {(label || description) && (
        <div className="min-w-0">
          {label && <div className="text-xs font-medium text-[var(--lg-text)]">{label}</div>}
          {description && <div className="text-[10.5px] leading-snug text-[var(--lg-text-muted)]">{description}</div>}
        </div>
      )}
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        disabled={disabled}
        onClick={() => onChange(!checked)}
        className={cn(
          'relative inline-flex h-[22px] w-10 shrink-0 items-center rounded-full border transition duration-200 cursor-pointer',
          checked
            ? 'border-white/40 bg-gradient-to-r from-[var(--lg-accent)] to-[var(--lg-accent-2)] shadow-[0_0_12px_var(--lg-accent-glow)]'
            : 'border-[var(--lg-border)] bg-[var(--lg-inset-bg)]',
        )}
      >
        <motion.span
          layout
          transition={SPRING_LIQUID}
          className="block size-[16px] rounded-full"
          style={{
            marginLeft: checked ? '20px' : '2px',
            background: 'var(--lg-thumb-bg)',
            boxShadow: 'var(--lg-thumb-shadow)',
          }}
        />
      </button>
    </label>
  );
}

export function GlassBadge({
  tone = 'neutral',
  children,
  className,
}: {
  tone?: 'neutral' | 'accent' | 'a' | 'b' | 's' | 'ss' | 'minion' | 'success' | 'warn' | 'danger';
  children: ReactNode;
  className?: string;
}) {
  const tones = {
    neutral: 'border-white/16 bg-white/10 text-[var(--lg-text-secondary)]',
    accent: 'border-sky-300/35 bg-sky-500/22 text-sky-100',
    a: 'border-rose-300/40 bg-rose-500/24 text-rose-100',
    b: 'border-cyan-300/40 bg-cyan-500/24 text-cyan-100',
    s: 'border-amber-300/45 bg-amber-500/24 text-amber-100',
    ss: 'border-fuchsia-300/45 bg-fuchsia-500/28 text-fuchsia-100',
    minion: 'border-violet-300/40 bg-violet-500/24 text-violet-100',
    success: 'border-emerald-300/40 bg-emerald-500/24 text-emerald-100',
    warn: 'border-orange-300/40 bg-orange-500/24 text-orange-100',
    danger: 'border-red-300/45 bg-red-500/28 text-red-100',
  };
  return (
    <span
      className={cn(
        'inline-flex shrink-0 items-center gap-1 rounded-full border px-2 py-0.5 text-[10.5px] font-semibold',
        tones[tone],
        className,
      )}
    >
      {children}
    </span>
  );
}

export function GlassInput({
  value,
  onChange,
  placeholder,
  className,
  type = 'text',
}: {
  value: string | number;
  onChange: (value: string) => void;
  placeholder?: string;
  className?: string;
  type?: string;
}) {
  return (
    <input
      type={type}
      value={value}
      placeholder={placeholder}
      data-dalamud-interactive=""
      onChange={(e) => onChange(e.target.value)}
      className={cn(
        'lg-selectable w-full rounded-[11px] border border-[var(--lg-border)] bg-[var(--lg-inset-bg)] px-2.5 py-1.5 text-xs text-[var(--lg-text)] placeholder:text-[var(--lg-text-muted)] outline-none transition focus:border-[var(--lg-accent)] focus:ring-2 focus:ring-[var(--lg-accent-soft)]',
        className,
      )}
    />
  );
}

export function GlassTextarea({
  value,
  onChange,
  placeholder,
  rows = 5,
  className,
}: {
  value: string;
  onChange: (value: string) => void;
  placeholder?: string;
  rows?: number;
  className?: string;
}) {
  return (
    <textarea
      value={value}
      rows={rows}
      placeholder={placeholder}
      data-dalamud-interactive=""
      onChange={(e) => onChange(e.target.value)}
      className={cn(
        'lg-selectable w-full resize-none rounded-[12px] border border-[var(--lg-border)] bg-[var(--lg-inset-bg)] p-2.5 font-mono text-[11.5px] leading-relaxed text-[var(--lg-text)] placeholder:text-[var(--lg-text-muted)] outline-none transition focus:border-[var(--lg-accent)] focus:ring-2 focus:ring-[var(--lg-accent-soft)]',
        className,
      )}
    />
  );
}

export function GlassSlider({
  min,
  max,
  step = 0.1,
  value,
  onChange,
  className,
}: {
  min: number;
  max: number;
  step?: number;
  value: number;
  onChange: (v: number) => void;
  className?: string;
}) {
  return (
    <input
      type="range"
      min={min}
      max={max}
      step={step}
      value={value}
      data-dalamud-interactive=""
      onChange={(e) => onChange(parseFloat(e.target.value))}
      className={cn('h-1.5 w-full cursor-pointer accent-[var(--lg-accent)]', className)}
    />
  );
}

export function GlassEmpty({ icon, title, desc }: { icon: ReactNode; title: string; desc?: string }) {
  return (
    <div className="flex h-full min-h-[120px] flex-col items-center justify-center gap-1.5 p-6 text-center">
      <div className="mb-1 flex size-10 items-center justify-center rounded-2xl border border-[var(--lg-border)] bg-[var(--lg-inset-bg)] text-[var(--lg-text-muted)]">
        {icon}
      </div>
      <div className="text-xs font-semibold text-[var(--lg-text-secondary)]">{title}</div>
      {desc && <div className="max-w-xs text-[11px] text-[var(--lg-text-muted)]">{desc}</div>}
    </div>
  );
}

export function GlassModal({
  open,
  title,
  onClose,
  children,
  footer,
}: {
  open: boolean;
  title: string;
  onClose: () => void;
  children: ReactNode;
  footer?: ReactNode;
}) {
  return (
    <AnimatePresence>
      {open && (
        <motion.div
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          exit={{ opacity: 0 }}
          className="fixed inset-0 z-50 flex items-center justify-center bg-black/45 p-4 backdrop-blur-sm"
          onClick={onClose}
        >
          <motion.div
            initial={{ opacity: 0, scale: 0.92, y: 12 }}
            animate={{ opacity: 1, scale: 1, y: 0 }}
            exit={{ opacity: 0, scale: 0.92, y: 12 }}
            transition={SPRING_LIQUID}
            onClick={(e) => e.stopPropagation()}
            className="lg-popover flex max-h-[85vh] w-full max-w-md flex-col overflow-hidden"
          >
            <div className="flex items-center justify-between border-b border-[var(--lg-border-subtle)] px-4 py-2.5">
              <span className="text-sm font-semibold text-[var(--lg-text)]">{title}</span>
              <GlassButton variant="icon" onClick={onClose}>
                <X className="size-3.5" />
              </GlassButton>
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto p-4 text-xs">{children}</div>
            {footer && (
              <div className="flex items-center justify-end gap-2 border-t border-[var(--lg-border-subtle)] px-4 py-2.5">
                {footer}
              </div>
            )}
          </motion.div>
        </motion.div>
      )}
    </AnimatePresence>
  );
}

/**
 * Dynamic wheelchair silhouette inspired by the glossy blue accessible-motion icon,
 * used to distinguish auto-navigation (Navex / vnavmesh) from the coordinate send icon.
 */
export function WheelchairNavIcon({ className }: { className?: string }) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      className={cn('size-4', className)}
      aria-hidden="true"
    >
      {/* Head */}
      <circle cx="15.4" cy="4.8" r="2.05" fill="currentColor" />
      {/* Forward-leaning torso, bent knee & leg */}
      <path
        d="M12.9 7.8L9.6 10.6L13.7 11.4L15.4 16.6"
        stroke="currentColor"
        strokeWidth="2.3"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      {/* Arm reaching back to push wheel */}
      <path
        d="M11.6 8.3L8.2 7.4L6.3 9.7"
        stroke="currentColor"
        strokeWidth="2.05"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      {/* Foot */}
      <path
        d="M15.4 16.6L17.4 16.6"
        stroke="currentColor"
        strokeWidth="2.1"
        strokeLinecap="round"
      />
      {/* Open dynamic wheel arc */}
      <path
        d="M11.8 14.3A4.6 4.6 0 1 1 6.2 12.1"
        stroke="currentColor"
        strokeWidth="2.15"
        strokeLinecap="round"
      />
      <path
        d="M7.5 11.5A4.6 4.6 0 0 1 12.6 13.7"
        stroke="currentColor"
        strokeWidth="1.9"
        strokeLinecap="round"
        opacity="0.7"
      />
    </svg>
  );
}

/**
 * Floating iOS Liquid Glass tooltip rendered via Portal so overflow-y scroll lists never clip it.
 * Wraps disabled children in an inline-flex hit box so disabled buttons still show their reason.
 */
export function GlassTooltip({
  content,
  sub,
  tone = 'default',
  children,
}: {
  content: ReactNode;
  sub?: ReactNode;
  tone?: 'default' | 'warn';
  children: ReactNode;
}) {
  const anchorRef = useRef<HTMLSpanElement>(null);
  const [open, setOpen] = useState(false);
  const [pos, setPos] = useState<{ x: number; y: number; below: boolean }>({ x: 0, y: 0, below: false });

  const handleEnter = () => {
    const el = anchorRef.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    const below = rect.top < 54;
    const x = Math.min(Math.max(rect.left + rect.width / 2, 72), window.innerWidth - 72);
    const y = below ? rect.bottom + 8 : rect.top - 8;
    setPos({ x, y, below });
    setOpen(true);
  };

  return (
    <>
      <span
        ref={anchorRef}
        className="inline-flex shrink-0"
        onMouseEnter={handleEnter}
        onMouseLeave={() => setOpen(false)}
        onFocus={handleEnter}
        onBlur={() => setOpen(false)}
      >
        {children}
      </span>
      {typeof document !== 'undefined' &&
        createPortal(
          <AnimatePresence>
            {open && content && (
              <motion.div
                initial={{ opacity: 0, scale: 0.9, y: pos.below ? -4 : 4 }}
                animate={{ opacity: 1, scale: 1, y: 0 }}
                exit={{ opacity: 0, scale: 0.92, y: pos.below ? -3 : 3 }}
                transition={{ duration: 0.14, ease: [0.22, 1, 0.36, 1] }}
                style={{
                  left: pos.x,
                  top: pos.y,
                  transform: pos.below ? 'translate(-50%, 0)' : 'translate(-50%, -100%)',
                }}
                className={cn(
                  'pointer-events-none fixed z-[999] max-w-[240px] rounded-[13px] border px-2.5 py-1.5 text-center text-[11px] leading-snug shadow-[0_12px_32px_rgba(0,0,0,0.45),inset_0_1px_0.5px_rgba(255,255,255,0.45)] backdrop-blur-xl',
                  tone === 'warn'
                    ? 'border-amber-300/45 bg-slate-900/78 text-amber-100'
                    : 'border-white/28 bg-slate-900/74 text-white/95',
                )}
              >
                <div className="font-medium whitespace-pre-wrap">{content}</div>
                {sub && (
                  <div className="mt-0.5 text-[10px] font-normal text-white/68 whitespace-pre-wrap">
                    {sub}
                  </div>
                )}
              </motion.div>
            )}
          </AnimatePresence>,
          document.body,
        )}
    </>
  );
}
