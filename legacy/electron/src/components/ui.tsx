import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { Check, Info, TriangleAlert, X } from 'lucide-react';
import type { LclApi } from '../shared/types';
import { mockApi } from '../shared/mock-api';

export const api: LclApi = ((globalThis as unknown as { lcl?: LclApi }).lcl ?? mockApi) as LclApi;
export const isMock = !(globalThis as unknown as { lcl?: LclApi }).lcl;

/* ===================== 图标 ===================== */
type IconComponent = React.ElementType;

export function Icon({ as, size = 18, strokeWidth = 1.9, className }: { as: IconComponent; size?: number; strokeWidth?: number; className?: string }) {
  const C = as;
  return <C size={size} strokeWidth={strokeWidth} className={className} />;
}

/* ===================== 按钮 ===================== */
type BtnVariant = 'primary' | 'secondary' | 'ghost' | 'soft' | 'danger';

export function Button({
  variant = 'secondary',
  size = 'md',
  icon,
  iconRight,
  block,
  className = '',
  children,
  ...rest
}: React.ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: BtnVariant;
  size?: 'sm' | 'md' | 'lg';
  icon?: React.ReactNode;
  iconRight?: React.ReactNode;
  block?: boolean;
}) {
  return (
    <button
      {...rest}
      className={`btn btn--${variant} ${size !== 'md' ? `btn--${size}` : ''} ${block ? 'btn--block' : ''} ${className}`}
    >
      {icon}
      {children}
      {iconRight}
    </button>
  );
}

export function IconButton({
  icon,
  label,
  active,
  className = '',
  ...rest
}: React.ButtonHTMLAttributes<HTMLButtonElement> & { icon: React.ReactNode; label: string; active?: boolean }) {
  return (
    <button
      {...rest}
      className={`btn btn--ghost btn--icon tip ${active ? 'btn--soft' : ''} ${className}`}
      data-tip={label}
      aria-label={label}
    >
      {icon}
    </button>
  );
}

/* ===================== 卡片 / 容器 ===================== */
export function Card({
  pad,
  hover,
  glass,
  className = '',
  children,
  ...rest
}: React.HTMLAttributes<HTMLDivElement> & { pad?: boolean; hover?: boolean; glass?: boolean }) {
  return (
    <div
      {...rest}
      className={`card ${pad ? 'card--pad' : ''} ${hover ? 'card--hover lift' : ''} ${glass ? 'card--glass' : ''} ${className}`}
    >
      {children}
    </div>
  );
}

export function PageHead({
  eyebrow,
  title,
  desc,
  actions,
}: {
  eyebrow?: string;
  title: React.ReactNode;
  desc?: React.ReactNode;
  actions?: React.ReactNode;
}) {
  return (
    <div className="page-head">
      <div>
        {eyebrow && <div className="eyebrow" style={{ marginBottom: 8 }}>{eyebrow}</div>}
        <h1 className="page-title">{title}</h1>
        {desc && <p className="page-subtitle">{desc}</p>}
      </div>
      {actions && <div className="row" style={{ paddingBottom: 4 }}>{actions}</div>}
    </div>
  );
}

export function SectionHead({
  title,
  desc,
  action,
}: {
  title: React.ReactNode;
  desc?: React.ReactNode;
  action?: React.ReactNode;
}) {
  return (
    <div className="row row--between" style={{ marginBottom: 12 }}>
      <div className="row" style={{ gap: 10, alignItems: 'baseline' }}>
        <h2 className="h2">{title}</h2>
        {desc && <span className="muted" style={{ fontSize: 12 }}>{desc}</span>}
      </div>
      {action}
    </div>
  );
}

/* ===================== 徽标 ===================== */
export type Tone = 'default' | 'accent' | 'green' | 'blue' | 'purple' | 'red' | 'outline';
export function Badge({ tone = 'default', dot, children, className = '' }: { tone?: Tone; dot?: boolean; children: React.ReactNode; className?: string }) {
  return (
    <span className={`badge ${tone !== 'default' ? `badge--${tone}` : ''} ${dot ? 'badge--dot' : ''} ${className}`}>
      {children}
    </span>
  );
}

/* ===================== 开关 ===================== */
export function Toggle({
  checked,
  onChange,
  disabled,
}: {
  checked: boolean;
  onChange: (v: boolean) => void;
  disabled?: boolean;
}) {
  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      disabled={disabled}
      data-on={checked}
      className="toggle"
      onClick={() => onChange(!checked)}
      style={disabled ? { opacity: 0.5, pointerEvents: 'none' } : undefined}
    />
  );
}

/* ===================== 滑块 ===================== */
export function Slider({
  value,
  min = 0,
  max = 100,
  step = 1,
  onChange,
  suffix,
}: {
  value: number;
  min?: number;
  max?: number;
  step?: number;
  onChange: (v: number) => void;
  suffix?: string;
}) {
  const pct = ((value - min) / (max - min)) * 100;
  return (
    <div className="row" style={{ gap: 14, width: '100%' }}>
      <input
        type="range"
        className="slider"
        min={min}
        max={max}
        step={step}
        value={value}
        style={{ ['--pct' as string]: `${pct}%` }}
        onChange={(e) => onChange(Number(e.target.value))}
      />
      <span className="mono" style={{ minWidth: 62, textAlign: 'right', fontSize: 12, color: 'var(--text-2)' }}>
        {value}
        {suffix ?? ''}
      </span>
    </div>
  );
}

/* ===================== 进度 ===================== */
export function Progress({ value, indeterminate }: { value?: number; indeterminate?: boolean }) {
  return (
    <div className={`progress ${indeterminate ? 'progress--indeterminate' : ''}`}>
      <i style={{ width: `${Math.max(0, Math.min(100, value ?? 0))}%` }} />
    </div>
  );
}

/* ===================== 标签页 / 分段 ===================== */
export interface TabItem {
  id: string;
  label: React.ReactNode;
  count?: number;
}

export function Tabs({ items, value, onChange }: { items: TabItem[]; value: string; onChange: (id: string) => void }) {
  return (
    <div className="tabs">
      {items.map((t) => (
        <button key={t.id} data-active={t.id === value} onClick={() => onChange(t.id)}>
          {t.label}
          {typeof t.count === 'number' && <span className="tabs__count">{t.count}</span>}
        </button>
      ))}
    </div>
  );
}

export function Segmented({
  items,
  value,
  onChange,
  solid,
}: {
  items: { id: string; label: React.ReactNode }[];
  value: string;
  onChange: (id: string) => void;
  solid?: boolean;
}) {
  return (
    <div className={`segmented ${solid ? 'segmented--solid' : ''}`}>
      {items.map((i) => (
        <button key={i.id} data-active={i.id === value} onClick={() => onChange(i.id)}>
          {i.label}
        </button>
      ))}
    </div>
  );
}

/* ===================== 输入 ===================== */
export function SearchInput({
  value,
  onChange,
  placeholder = '搜索',
  onEnter,
  style,
}: {
  value: string;
  onChange: (v: string) => void;
  placeholder?: string;
  onEnter?: () => void;
  style?: React.CSSProperties;
}) {
  return (
    <div className="search" style={{ flex: 1, ...style }}>
      <span style={{ position: 'absolute', left: 11, color: 'var(--text-4)', display: 'flex' }}>
        <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round">
          <circle cx="11" cy="11" r="7" />
          <path d="m20 20-3.5-3.5" />
        </svg>
      </span>
      <input
        className="input input--search"
        value={value}
        placeholder={placeholder}
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => e.key === 'Enter' && onEnter?.()}
      />
    </div>
  );
}

export function Field({
  label,
  desc,
  children,
  inline,
}: {
  label: React.ReactNode;
  desc?: React.ReactNode;
  children: React.ReactNode;
  inline?: boolean;
}) {
  return (
    <div
      style={{
        display: 'flex',
        alignItems: inline ? 'center' : 'flex-start',
        justifyContent: 'space-between',
        gap: 24,
        padding: '13px 0',
        borderBottom: '1px solid var(--border)',
      }}
    >
      <div style={{ minWidth: 0 }}>
        <div style={{ fontSize: 13, fontWeight: 600 }}>{label}</div>
        {desc && <div className="muted" style={{ fontSize: 12, marginTop: 3, lineHeight: 1.55 }}>{desc}</div>}
      </div>
      <div style={{ flex: 'none', display: 'flex', alignItems: 'center', gap: 10, justifyContent: 'flex-end' }}>{children}</div>
    </div>
  );
}

/* ===================== 其它 ===================== */
export function Notice({ tone = 'info', icon, children }: { tone?: 'info' | 'warn' | 'danger' | 'accent'; icon?: React.ReactNode; children: React.ReactNode }) {
  const cls = tone === 'warn' ? 'notice--warn' : tone === 'danger' ? 'notice--danger' : tone === 'accent' ? 'notice--accent' : '';
  return (
    <div className={`notice ${cls}`}>
      <span style={{ flex: 'none', display: 'flex', marginTop: 1 }}>
        {icon ?? <Info size={15} />}
      </span>
      <div>{children}</div>
    </div>
  );
}

export function EmptyState({
  icon,
  title,
  desc,
  action,
}: {
  icon?: React.ReactNode;
  title: React.ReactNode;
  desc?: React.ReactNode;
  action?: React.ReactNode;
}) {
  return (
    <div className="empty">
      {icon && <div className="empty__icon">{icon}</div>}
      <div className="empty__title">{title}</div>
      {desc && <div style={{ fontSize: 12.5, maxWidth: 340 }}>{desc}</div>}
      {action && <div style={{ marginTop: 8 }}>{action}</div>}
    </div>
  );
}

export function Tile({ tone = 'default', children, size = 36 }: { tone?: 'default' | 'accent' | 'blue' | 'green' | 'purple'; children: React.ReactNode; size?: number }) {
  return (
    <div className={`tile ${tone !== 'default' ? `tile--${tone}` : ''}`} style={{ width: size, height: size, borderRadius: size * 0.28 }}>
      {children}
    </div>
  );
}

export function Stat({ value, label, accent }: { value: React.ReactNode; label: React.ReactNode; accent?: boolean }) {
  return (
    <div>
      <div className="stat__value" style={accent ? { color: 'var(--accent-text)' } : undefined}>
        {value}
      </div>
      <div className="stat__label">{label}</div>
    </div>
  );
}

/* ===================== 弹窗 ===================== */
export function Modal({
  open,
  onClose,
  title,
  desc,
  footer,
  width = 560,
  children,
}: {
  open: boolean;
  onClose: () => void;
  title: React.ReactNode;
  desc?: React.ReactNode;
  footer?: React.ReactNode;
  width?: number;
  children: React.ReactNode;
}) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open) return null;
  return (
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="modal" style={{ width }} role="dialog" aria-modal="true">
        <div className="modal__head">
          <div className="row row--between" style={{ alignItems: 'flex-start' }}>
            <h3 className="modal__title">{title}</h3>
            <IconButton icon={<X size={16} />} label="关闭" onClick={onClose} style={{ margin: -6 }} />
          </div>
          {desc && <p className="modal__desc">{desc}</p>}
        </div>
        <div className="modal__body">{children}</div>
        {footer && <div className="modal__foot">{footer}</div>}
      </div>
    </div>
  );
}

/* ===================== Toast ===================== */
interface ToastItem {
  id: number;
  text: string;
  tone: 'ok' | 'error' | 'info';
}

const ToastCtx = createContext<{ push: (text: string, tone?: ToastItem['tone']) => void }>({ push: () => {} });
export const useToast = () => useContext(ToastCtx);

export function ToastProvider({ children }: { children: React.ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const seq = useRef(0);
  const push = useCallback((text: string, tone: ToastItem['tone'] = 'ok') => {
    const id = ++seq.current;
    setItems((prev) => [...prev, { id, text, tone }]);
    setTimeout(() => setItems((prev) => prev.filter((t) => t.id !== id)), 3200);
  }, []);
  const value = useMemo(() => ({ push }), [push]);
  return (
    <ToastCtx.Provider value={value}>
      {children}
      <div className="toast-host">
        {items.map((t) => (
          <div key={t.id} className="toast">
            <span style={{ color: t.tone === 'ok' ? 'var(--green)' : t.tone === 'error' ? 'var(--red)' : 'var(--blue)', display: 'flex' }}>
              {t.tone === 'ok' ? <Check size={15} /> : t.tone === 'error' ? <TriangleAlert size={15} /> : <Info size={15} />}
            </span>
            <span>{t.text}</span>
          </div>
        ))}
      </div>
    </ToastCtx.Provider>
  );
}

/* ===================== 皮肤渲染 ===================== */
export function SkinAvatar({ src, size = 32, radius }: { src?: string; size?: number; radius?: number }) {
  const r = radius ?? Math.max(6, size * 0.26);
  if (!src) {
    return (
      <div className="avatar" style={{ width: size, height: size, borderRadius: r, color: 'var(--text-3)', fontSize: size * 0.4, fontWeight: 700 }}>
        ?
      </div>
    );
  }
  return (
    <div className="avatar" style={{ width: size, height: size, borderRadius: r }}>
      <img src={src} alt="" style={{ width: '100%', height: '100%', objectFit: 'cover', imageRendering: 'pixelated' }} draggable={false} />
    </div>
  );
}

export function IconCube({ size = 20 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="none" aria-hidden>
      <path d="M12 2.6 21 7.3v9.4L12 21.4 3 16.7V7.3L12 2.6Z" fill="currentColor" opacity="0.22" />
      <path d="M12 2.6 21 7.3v9.4L12 21.4 3 16.7V7.3L12 2.6Z" stroke="currentColor" strokeWidth="1.4" />
      <path d="M3.2 7.4 12 12l8.8-4.6M12 12v9.2" stroke="currentColor" strokeWidth="1.1" opacity="0.75" />
    </svg>
  );
}

export function LogoMark({ size = 26 }: { size?: number }) {
  return (
    <div
      style={{
        width: size,
        height: size,
        display: 'grid',
        placeItems: 'center',
        color: '#fff',
        borderRadius: size * 0.3,
        background: 'linear-gradient(140deg, #ff9a4d, #f2541b)',
        boxShadow: '0 6px 16px -6px rgba(255,122,47,.8)',
      }}
    >
      <IconCube size={size * 0.72} />
    </div>
  );
}
