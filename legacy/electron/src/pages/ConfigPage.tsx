import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  ArrowDown,
  ArrowUp,
  Check,
  FolderTree,
  Image as ImageIcon,
  Keyboard,
  Layers,
  Monitor,
  Plus,
  RefreshCw,
  RotateCcw,
  ScrollText,
  SlidersHorizontal,
  Trash2,
  Users,
} from 'lucide-react';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import {
  api,
  Badge,
  Button,
  Card,
  EmptyState,
  Field,
  IconButton,
  Modal,
  PageHead,
  Segmented,
  Slider,
  Tabs,
  Tile,
  Toggle,
  useToast,
} from '../components/ui';
import { loaderLabel } from '../shared/format';
import './ConfigPage.css';

/* ============================================================
   默认配置页 · ConfigPage
   「配置一次，随版本同行」：游戏选项 / 按键 / 资源包顺序
   ============================================================ */

const TABS = [
  { id: 'game', label: '游戏选项' },
  { id: 'keys', label: '按键设置' },
  { id: 'packs', label: '资源包' },
];

type Graphics = 'fast' | 'fancy' | 'fabulous';
type GuiScale = 'auto' | 'small' | 'medium' | 'large';
type Clouds = 'off' | 'fast' | 'fancy';

interface PackEntry {
  id: string;
  name: string;
  desc: string;
  enabled: boolean;
}

interface ProfileState {
  fov: number;
  sensitivity: number;
  renderDistance: number;
  simulationDistance: number;
  maxFramerate: number;
  graphics: Graphics;
  guiScale: GuiScale;
  clouds: Clouds;
  viewBobbing: boolean;
  autoJump: boolean;
  /** 0–1，与 options.txt 一致；界面以百分比显示。 */
  gamma: number;
  fullscreen: boolean;
  keybinds: Record<string, string>;
  keybindsSecondary: Record<string, string>;
  resourcePacks: PackEntry[];
}

type Apply = (change: (profile: ProfileState) => ProfileState) => void;
type BindSlot = 'primary' | 'secondary';
interface Binding {
  actionId: string;
  slot: BindSlot;
}

const GRAPHICS: { id: Graphics; label: string }[] = [
  { id: 'fast', label: '流畅' },
  { id: 'fancy', label: '高品质' },
  { id: 'fabulous', label: '极佳' },
];

const CLOUDS: { id: Clouds; label: string }[] = [
  { id: 'off', label: '关闭' },
  { id: 'fast', label: '流畅' },
  { id: 'fancy', label: '高品质' },
];

const GUI_SCALES: { value: GuiScale; label: string }[] = [
  { value: 'auto', label: '自动' },
  { value: 'small', label: '小' },
  { value: 'medium', label: '中' },
  { value: 'large', label: '大' },
];

const KEYBIND_ACTIONS: { id: string; label: string; hint: string }[] = [
  { id: 'forward', label: '前进', hint: '向前移动' },
  { id: 'back', label: '后退', hint: '向后移动' },
  { id: 'left', label: '左移', hint: '向左平移' },
  { id: 'right', label: '右移', hint: '向右平移' },
  { id: 'jump', label: '跳跃', hint: '跳跃 / 上浮' },
  { id: 'sneak', label: '潜行', hint: '潜行 / 下潜' },
  { id: 'sprint', label: '疾跑', hint: '按住加速移动' },
  { id: 'attack', label: '攻击 / 破坏', hint: '攻击生物与破坏方块' },
  { id: 'use', label: '使用 / 放置', hint: '使用物品与放置方块' },
  { id: 'inventory', label: '打开背包', hint: '查看物品栏' },
  { id: 'drop', label: '丢弃物品', hint: '丢弃当前手中的物品' },
  { id: 'perspective', label: '切换视角', hint: '第一 / 第三人称切换' },
  { id: 'screenshot', label: '截图', hint: '保存到 screenshots 目录' },
  { id: 'zoom', label: '放大（Zoom）', hint: '按住缩放视野（需模组支持）' },
];

const DEFAULT_KEYBINDS: Record<string, string> = {
  forward: 'W',
  back: 'S',
  left: 'A',
  right: 'D',
  jump: '空格',
  sneak: 'Shift 左',
  sprint: 'Ctrl 左',
  attack: '鼠标左键',
  use: '鼠标右键',
  inventory: 'E',
  drop: 'Q',
  perspective: 'F5',
  screenshot: 'F2',
  zoom: 'C',
};

const PACK_INFO: Record<string, string> = {
  'Fresh Animations': '为原版生物添加流畅动画，兼容主流光影。',
  'Stay True': '保持原版风格，同时细化方块与物品材质。',
  'Vanilla Tweaks': '原版微调合集：更清晰的界面与更柔和的音效。',
  'Better Leaves': '更茂密的树叶模型，几乎不损失性能。',
  'Complementary Reimagined': '均衡向光影包，画面与性能兼顾。',
};

const DEFAULT_PACKS: { name: string; desc: string }[] = [
  { name: 'Fresh Animations', desc: '为原版生物添加流畅动画，兼容主流光影。' },
  { name: 'Stay True', desc: '保持原版风格，同时细化方块与物品材质。' },
  { name: 'Vanilla Tweaks', desc: '原版微调合集：更清晰的界面与更柔和的音效。' },
];

/* ===================== 解析 / 序列化 ===================== */

function readNum(value: unknown, fallback: number): number {
  return typeof value === 'number' && Number.isFinite(value) ? value : fallback;
}

function readBool(value: unknown, fallback: boolean): boolean {
  return typeof value === 'boolean' ? value : fallback;
}

function readEnum<T extends string>(value: unknown, allowed: readonly T[], fallback: T): T {
  if (typeof value === 'string' && (allowed as readonly string[]).indexOf(value) >= 0) return value as T;
  return fallback;
}

function readStringMap(value: unknown): Record<string, string> {
  const source: Record<string, unknown> =
    value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : {};
  const out: Record<string, string> = {};
  for (const [key, val] of Object.entries(source)) {
    if (typeof val === 'string') out[key] = val;
  }
  return out;
}

function parsePacks(value: unknown): PackEntry[] {
  if (!Array.isArray(value)) {
    return DEFAULT_PACKS.map((pack, index) => ({
      id: `pack-${index}`,
      name: pack.name,
      desc: pack.desc,
      enabled: true,
    }));
  }
  const list: unknown[] = value;
  return list.map((item, index) => {
    if (typeof item === 'string') {
      return {
        id: `pack-${index}`,
        name: item,
        desc: PACK_INFO[item] ?? '继承自默认配置的资源包，启用后覆盖同名材质。',
        enabled: true,
      };
    }
    if (item && typeof item === 'object') {
      const obj = item as Record<string, unknown>;
      const name = typeof obj.name === 'string' ? obj.name : `资源包 ${index + 1}`;
      return {
        id: typeof obj.id === 'string' ? obj.id : `pack-${index}`,
        name,
        desc: typeof obj.desc === 'string' ? obj.desc : (PACK_INFO[name] ?? '继承自默认配置的资源包。'),
        enabled: obj.enabled !== false,
      };
    }
    return { id: `pack-${index}`, name: `资源包 ${index + 1}`, desc: '未知资源包条目。', enabled: true };
  });
}

function clampInt(value: number, min: number, max: number): number {
  return Math.round(Math.min(max, Math.max(min, value)));
}

function parseProfile(raw: Record<string, unknown>): ProfileState {
  return {
    fov: clampInt(readNum(raw.fov, 85), 30, 110),
    sensitivity: clampInt(readNum(raw.sensitivity, 54), 0, 200),
    renderDistance: clampInt(readNum(raw.renderDistance, 12), 2, 32),
    simulationDistance: clampInt(readNum(raw.simulationDistance, 10), 2, 32),
    maxFramerate: clampInt(readNum(raw.maxFramerate, 144), 30, 260),
    graphics: readEnum<Graphics>(raw.graphics, ['fast', 'fancy', 'fabulous'], 'fancy'),
    guiScale: readEnum<GuiScale>(raw.guiScale, ['auto', 'small', 'medium', 'large'], 'auto'),
    clouds: readEnum<Clouds>(raw.clouds, ['off', 'fast', 'fancy'], 'fast'),
    viewBobbing: readBool(raw.viewBobbing, true),
    autoJump: readBool(raw.autoJump, false),
    gamma: Math.min(1, Math.max(0, readNum(raw.gamma, 0.5))),
    fullscreen: readBool(raw.fullscreen, false),
    keybinds: { ...DEFAULT_KEYBINDS, ...readStringMap(raw.keybinds) },
    keybindsSecondary: readStringMap(raw.keybindsSecondary),
    resourcePacks: parsePacks(raw.resourcePacks),
  };
}

function toPatch(profile: ProfileState): Record<string, unknown> {
  return {
    fov: profile.fov,
    sensitivity: profile.sensitivity,
    renderDistance: profile.renderDistance,
    simulationDistance: profile.simulationDistance,
    maxFramerate: profile.maxFramerate,
    graphics: profile.graphics,
    guiScale: profile.guiScale,
    clouds: profile.clouds,
    viewBobbing: profile.viewBobbing,
    autoJump: profile.autoJump,
    gamma: profile.gamma,
    fullscreen: profile.fullscreen,
    keybinds: profile.keybinds,
    keybindsSecondary: profile.keybindsSecondary,
    resourcePacks: profile.resourcePacks.map((pack) => pack.name),
  };
}

function baseName(path: string): string {
  const parts = path.split(/[\\/]/);
  return parts[parts.length - 1] ?? path;
}

/** 把键盘事件格式化为 Minecraft 风格的按键名称；无法识别时返回 null。 */
function formatKey(e: KeyboardEvent): string | null {
  const code = e.code;
  const key = e.key;
  if (code === 'ShiftLeft') return 'Shift 左';
  if (code === 'ShiftRight') return 'Shift 右';
  if (code === 'ControlLeft') return 'Ctrl 左';
  if (code === 'ControlRight') return 'Ctrl 右';
  if (code === 'AltLeft') return 'Alt 左';
  if (code === 'AltRight') return 'Alt 右';
  if (key === ' ') return '空格';
  if (key === 'Enter') return '回车';
  if (key === 'Backspace') return '退格';
  if (key === 'Tab') return 'Tab';
  if (key === 'Delete') return 'Delete';
  if (key === 'ArrowUp') return '↑';
  if (key === 'ArrowDown') return '↓';
  if (key === 'ArrowLeft') return '←';
  if (key === 'ArrowRight') return '→';
  if (/^F([1-9]|1[0-2])$/.test(key)) return key;
  if (key === 'Escape' || key === 'CapsLock' || key === 'Meta' || key === 'ContextMenu') return null;
  if (key.length === 1) return key.toUpperCase();
  return null;
}

/** 自绘滑块：最大帧率需要把 260 显示为「无限制」。 */
function Range({
  value,
  min,
  max,
  step,
  display,
  onChange,
  ariaLabel,
}: {
  value: number;
  min: number;
  max: number;
  step: number;
  display: string;
  onChange: (v: number) => void;
  ariaLabel: string;
}) {
  const pct = ((value - min) / (max - min)) * 100;
  return (
    <div className="cfg-range">
      <input
        type="range"
        className="slider"
        aria-label={ariaLabel}
        min={min}
        max={max}
        step={step}
        value={value}
        style={{ ['--pct' as string]: `${pct}%` }}
        onChange={(e) => onChange(Number(e.target.value))}
      />
      <span className="mono cfg-range__val">{display}</span>
    </div>
  );
}

/* ===================== 页面 ===================== */

export function ConfigPage({ instanceId }: { instanceId?: string }) {
  const { instances, activeInstance, isMock } = useApp();
  const { route, navigate } = useRouter();
  const { push } = useToast();

  const fallbackId = instanceId ?? activeInstance?.id ?? instances[0]?.id;
  const [instId, setInstId] = useState<string | undefined>(fallbackId);
  const [tab, setTab] = useState<string>(() => {
    const candidate = route.tab;
    return candidate && TABS.some((t) => t.id === candidate) ? candidate : 'game';
  });
  const [profile, setProfile] = useState<ProfileState | null>(null);
  const [loading, setLoading] = useState(true);
  const [dirty, setDirty] = useState(false);
  const [saveState, setSaveState] = useState<'idle' | 'saving' | 'saved'>('idle');
  const [binding, setBinding] = useState<Binding | null>(null);
  const [syncOpen, setSyncOpen] = useState(false);
  const [syncIds, setSyncIds] = useState<string[]>([]);
  const [syncing, setSyncing] = useState(false);

  const profileOwnerRef = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (instanceId) setInstId(instanceId);
  }, [instanceId]);

  /* 让地址栏中的 tab 与本地状态保持一致（直接打开 #/config/<id>/keys 也能落位） */
  useEffect(() => {
    if (route.page !== 'config') return;
    const next = route.tab;
    if (next && TABS.some((t) => t.id === next)) setTab(next);
  }, [route.page, route.tab]);

  /* 读取默认配置 */
  useEffect(() => {
    if (!instId) {
      profileOwnerRef.current = undefined;
      setProfile(null);
      setLoading(false);
      return;
    }
    const id = instId;
    let alive = true;
    setLoading(true);
    setProfile(null);
    setDirty(false);
    profileOwnerRef.current = undefined;
    api.config
      .getProfile(id)
      .then((raw) => {
        if (!alive) return;
        profileOwnerRef.current = id;
        setProfile(parseProfile(raw));
        setSaveState('idle');
      })
      .catch(() => {
        if (alive) push('读取默认配置失败，请稍后重试', 'error');
      })
      .finally(() => {
        if (alive) setLoading(false);
      });
    return () => {
      alive = false;
    };
  }, [instId, push]);

  /* 600ms 防抖保存 */
  useEffect(() => {
    if (!dirty || !profile || !instId || profileOwnerRef.current !== instId) return;
    const owner = instId;
    const snapshot = toPatch(profile);
    setSaveState('saving');
    const timer = window.setTimeout(() => {
      void api.config
        .saveProfile(owner, snapshot)
        .then(() => {
          if (profileOwnerRef.current !== owner) return;
          setSaveState('saved');
          setDirty(false);
        })
        .catch(() => {
          if (profileOwnerRef.current !== owner) return;
          setSaveState('idle');
          push('默认配置保存失败，请重试', 'error');
        });
    }, 600);
    return () => window.clearTimeout(timer);
  }, [profile, dirty, instId, push]);

  const apply = useCallback((change: (profile: ProfileState) => ProfileState) => {
    setProfile((prev) => (prev ? change(prev) : prev));
    setDirty(true);
  }, []);

  /* 按键录制：捕获阶段监听，Esc 取消 */
  const bindLabel = binding ? (KEYBIND_ACTIONS.find((a) => a.id === binding.actionId)?.label ?? '按键') : '';
  useEffect(() => {
    if (!binding) return;
    const target = binding;
    const onKey = (e: KeyboardEvent) => {
      e.preventDefault();
      e.stopPropagation();
      if (e.key === 'Escape') {
        setBinding(null);
        return;
      }
      const nextKey = formatKey(e);
      if (!nextKey) return;
      const { actionId, slot } = target;
      setProfile((prev) => {
        if (!prev) return prev;
        if (slot === 'primary') {
          return { ...prev, keybinds: { ...prev.keybinds, [actionId]: nextKey } };
        }
        return { ...prev, keybindsSecondary: { ...prev.keybindsSecondary, [actionId]: nextKey } };
      });
      setDirty(true);
      setBinding(null);
      push(`按键已设置为「${nextKey}」`);
    };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, [binding, push]);

  const changeTab = (id: string) => {
    setTab(id);
    if (instId) navigate('config', { instanceId: instId, tab: id });
  };

  const changeInstance = (id: string) => {
    // 切换实例前先把未落盘的修改写入旧实例，避免 600ms 防抖窗口内丢失编辑。
    if (dirty && profile && instId) {
      void api.config.saveProfile(instId, toPatch(profile)).catch(() => undefined);
    }
    setInstId(id);
    navigate('config', { instanceId: id, tab });
  };

  const restoreKeys = () => {
    setProfile((prev) =>
      prev ? { ...prev, keybinds: { ...DEFAULT_KEYBINDS }, keybindsSecondary: {} } : prev
    );
    setDirty(true);
    push('已恢复默认按键');
  };

  const addPacks = async () => {
    const files = await api.shell.pickFiles([{ name: '资源包', extensions: ['zip'] }]);
    if (!files || files.length === 0) {
      if (isMock) {
        const demo: PackEntry = {
          id: `pack-demo-${Date.now()}`,
          name: 'Better Leaves',
          desc: PACK_INFO['Better Leaves'] ?? '更茂密的树叶模型。',
          enabled: true,
        };
        setProfile((prev) => {
          if (!prev || prev.resourcePacks.some((pack) => pack.name === demo.name)) return prev;
          return { ...prev, resourcePacks: [demo, ...prev.resourcePacks] };
        });
        setDirty(true);
        push('演示模式：已添加示例资源包「Better Leaves」', 'info');
      } else {
        push('未选择任何资源包文件', 'info');
      }
      return;
    }
    const added: PackEntry[] = files.map((path, index) => {
      const name = baseName(path).replace(/\.zip$/i, '');
      return {
        id: `pack-${Date.now()}-${index}`,
        name,
        desc: PACK_INFO[name] ?? '本地导入的资源包，启用后覆盖同名材质。',
        enabled: true,
      };
    });
    setProfile((prev) => (prev ? { ...prev, resourcePacks: [...added, ...prev.resourcePacks] } : prev));
    setDirty(true);
    push(`已添加 ${added.length} 个资源包`);
  };

  const openSync = () => {
    setSyncIds(instances.filter((i) => i.id !== instId).map((i) => i.id));
    setSyncOpen(true);
  };

  const doSync = async () => {
    if (syncIds.length === 0) {
      push('请至少选择一个实例', 'info');
      return;
    }
    setSyncing(true);
    try {
      const count = await api.config.syncTo(syncIds);
      push(`已同步到 ${count} 个实例`);
      setSyncOpen(false);
    } catch {
      push('同步失败，请稍后重试', 'error');
    } finally {
      setSyncing(false);
    }
  };

  const instanceName = instances.find((i) => i.id === instId)?.name ?? '当前实例';
  const otherInstances = instances.filter((i) => i.id !== instId);

  return (
    <div className="page page-enter">
      <PageHead
        eyebrow="DEFAULT PROFILE"
        title="默认配置"
        desc="配置一次，随版本同行。新实例会自动继承这里的游戏选项、按键与资源包顺序。"
        actions={
          <>
            <select
              className="select cfg-instpick"
              aria-label="选择实例"
              value={instId ?? ''}
              onChange={(e) => changeInstance(e.target.value)}
            >
              {instances.map((instance) => (
                <option key={instance.id} value={instance.id}>
                  {instance.name}
                </option>
              ))}
            </select>
            <Button
              variant="secondary"
              icon={<Users size={14} />}
              disabled={otherInstances.length === 0}
              onClick={openSync}
            >
              同步到其他实例
            </Button>
          </>
        }
      />

      <div className="cfg-toolbar">
        <Tabs items={TABS} value={tab} onChange={changeTab} />
        <div className="cfg-status">
          <span className="cfg-savestate" data-state={saveState}>
            {saveState === 'saving' ? '保存中…' : saveState === 'saved' ? '已保存' : '自动保存已开启'}
          </span>
        </div>
      </div>

      {!instId ? (
        <EmptyState
          icon={<FolderTree size={20} />}
          title="还没有游戏实例"
          desc="默认配置会作为新实例的模板，创建实例后即可调整。"
          action={
            <Button variant="primary" size="sm" onClick={() => navigate('instances', { tab: 'create' })}>
              新建实例
            </Button>
          }
        />
      ) : loading && !profile ? (
        <Card pad className="cfg-loading">
          <RefreshCw size={16} className="cfg-spin" />
          <span className="muted">正在读取「{instanceName}」的默认配置…</span>
        </Card>
      ) : profile ? (
        <>
          {tab === 'game' && <GameTab profile={profile} apply={apply} />}
          {tab === 'keys' && <KeysTab profile={profile} onBind={setBinding} onRestore={restoreKeys} />}
          {tab === 'packs' && <PacksTab profile={profile} apply={apply} onAdd={() => void addPacks()} />}
        </>
      ) : (
        <EmptyState
          icon={<RefreshCw size={20} />}
          title="默认配置读取失败"
          desc="请稍后重试，或切换到其他实例再切回来。"
          action={
            <Button variant="secondary" size="sm" onClick={() => changeTab(tab)}>
              重新加载
            </Button>
          }
        />
      )}

      {/* 同步到其他实例 */}
      <Modal
        open={syncOpen}
        onClose={() => setSyncOpen(false)}
        width={520}
        title="同步默认配置"
        desc="将当前实例的游戏选项、按键与资源包顺序写入选中的实例，覆盖它们已有的默认配置。"
        footer={
          <>
            <Button variant="ghost" onClick={() => setSyncOpen(false)}>
              取消
            </Button>
            <Button variant="primary" disabled={syncing || syncIds.length === 0} onClick={() => void doSync()}>
              {syncing ? '同步中…' : `同步到 ${syncIds.length} 个实例`}
            </Button>
          </>
        }
      >
        <div className="cfg-sync">
          {otherInstances.map((instance) => {
            const on = syncIds.indexOf(instance.id) >= 0;
            return (
              <button
                key={instance.id}
                type="button"
                className="cfg-sync__row"
                data-active={on}
                onClick={() =>
                  setSyncIds((prev) =>
                    prev.indexOf(instance.id) >= 0
                      ? prev.filter((id) => id !== instance.id)
                      : [...prev, instance.id]
                  )
                }
              >
                <span className="cfg-sync__check">{on && <Check size={11} />}</span>
                {instance.icon ? (
                  <img src={instance.icon} alt="" className="cfg-sync__icon" />
                ) : (
                  <span className="cfg-sync__icon" />
                )}
                <span className="grow" style={{ minWidth: 0 }}>
                  <span className="cfg-sync__name truncate">{instance.name}</span>
                  <span className="cfg-sync__meta truncate">
                    {instance.version} · {instance.modCount} 个模组
                  </span>
                </span>
                <Badge tone="outline">{loaderLabel[instance.loader] ?? instance.loader}</Badge>
              </button>
            );
          })}
        </div>
      </Modal>

      {/* 按键录制 */}
      <Modal
        open={!!binding}
        onClose={() => setBinding(null)}
        width={420}
        title="按下新的按键…"
        desc="支持字母、数字、F1–F12、方向键与 Shift / Ctrl / Alt；按 Esc 取消。"
        footer={
          <Button variant="ghost" onClick={() => setBinding(null)}>
            取消
          </Button>
        }
      >
        <div className="cfg-bind">
          <div className="cfg-bind__key">
            <Keyboard size={22} />
          </div>
          <div className="cfg-bind__hint">
            正在为「{bindLabel}」设置{binding?.slot === 'secondary' ? '次' : '主'}按键，按下键盘上的按键…
          </div>
          <div className="cfg-bind__sub">修改后自动保存到默认配置，新实例会自动继承</div>
        </div>
      </Modal>
    </div>
  );
}

/* ===================== 游戏选项 ===================== */

function GameTab({ profile, apply }: { profile: ProfileState; apply: Apply }) {
  const graphicsLabel = GRAPHICS.find((g) => g.id === profile.graphics)?.label ?? '高品质';
  const framerateLabel = profile.maxFramerate >= 260 ? '无限制' : `${profile.maxFramerate} FPS`;
  const brightness = Math.round(profile.gamma * 100);

  const previewLines: [string, string][] = [
    ['fov', String(profile.fov)],
    ['sensitivity', (profile.sensitivity / 100).toFixed(2)],
    ['renderDistance', String(profile.renderDistance)],
    ['simulationDistance', String(profile.simulationDistance)],
    ['maxFramerate', String(profile.maxFramerate)],
    ['graphics', profile.graphics],
    ['clouds', profile.clouds],
    ['gamma', profile.gamma.toFixed(2)],
  ];

  return (
    <div className="cfg-grid">
      <div className="cfg-col">
        <Card pad>
          <div className="cfg-cardhead">
            <Tile tone="blue" size={28}>
              <SlidersHorizontal size={14} />
            </Tile>
            <span className="cfg-cardhead__title">视角与性能</span>
            <span className="cfg-cardhead__sub">同步到所有新实例</span>
          </div>

          <Field label="视场角" desc="默认 85°；视场角越大看到的范围越广，也更容易眩晕。">
            <div className="cfg-slider">
              <Slider
                value={profile.fov}
                min={30}
                max={110}
                suffix="°"
                onChange={(v) => apply((p) => ({ ...p, fov: v }))}
              />
            </div>
          </Field>

          <Field label="鼠标灵敏度" desc="对应 options.txt 的 sensitivity，54% 约等于 0.54。">
            <div className="cfg-sliderrow">
              <div className="cfg-slider cfg-slider--narrow">
                <Slider
                  value={profile.sensitivity}
                  min={0}
                  max={200}
                  suffix="%"
                  onChange={(v) => apply((p) => ({ ...p, sensitivity: v }))}
                />
              </div>
              <Button
                variant="ghost"
                size="sm"
                icon={<RotateCcw size={12} />}
                onClick={() => apply((p) => ({ ...p, sensitivity: 54 }))}
              >
                恢复默认
              </Button>
            </div>
          </Field>

          <Field label="渲染距离" desc="以区块为单位；调高视野更远，同时更吃显卡与内存。">
            <div className="cfg-slider">
              <Slider
                value={profile.renderDistance}
                min={2}
                max={32}
                suffix=" 区块"
                onChange={(v) => apply((p) => ({ ...p, renderDistance: v }))}
              />
            </div>
          </Field>

          <Field label="模拟距离" desc="实体与方块的模拟范围，通常不高于渲染距离。">
            <div className="cfg-slider">
              <Slider
                value={profile.simulationDistance}
                min={2}
                max={32}
                suffix=" 区块"
                onChange={(v) => apply((p) => ({ ...p, simulationDistance: v }))}
              />
            </div>
          </Field>

          <Field label="最大帧率" desc="260 表示「无限制」；帧率上限对齐显示器刷新率更省电。">
            <div className="cfg-slider">
              <Range
                ariaLabel="最大帧率"
                value={profile.maxFramerate}
                min={30}
                max={260}
                step={1}
                display={framerateLabel}
                onChange={(v) => apply((p) => ({ ...p, maxFramerate: v }))}
              />
            </div>
          </Field>

          <Field label="图形" desc="「极佳」会开启半透明与高级光照，需要较强的显卡。">
            <Segmented
              items={GRAPHICS.map((g) => ({ id: g.id, label: g.label }))}
              value={profile.graphics}
              onChange={(id) => {
                const next = GRAPHICS.find((g) => g.id === id);
                if (next) apply((p) => ({ ...p, graphics: next.id }));
              }}
            />
          </Field>

          <Field label="视角摇晃" desc="行走时画面轻微起伏；容易晕 3D 的玩家建议关闭。" inline>
            <Toggle checked={profile.viewBobbing} onChange={(v) => apply((p) => ({ ...p, viewBobbing: v }))} />
          </Field>

          <Field label="自动跳跃" desc="遇到一格高的障碍自动跳起，移动更顺滑。" inline>
            <Toggle checked={profile.autoJump} onChange={(v) => apply((p) => ({ ...p, autoJump: v }))} />
          </Field>

          <Field label="亮度" desc="对应 gamma，最高亮度适合深夜挖矿，但会削弱氛围。">
            <div className="cfg-slider">
              <Slider
                value={brightness}
                min={0}
                max={100}
                suffix="%"
                onChange={(v) => apply((p) => ({ ...p, gamma: v / 100 }))}
              />
            </div>
          </Field>
        </Card>

        <Card pad>
          <div className="cfg-cardhead">
            <Tile tone="purple" size={28}>
              <Monitor size={14} />
            </Tile>
            <span className="cfg-cardhead__title">界面与显示</span>
            <span className="cfg-cardhead__sub">影响所有新实例</span>
          </div>

          <Field label="界面尺寸" desc="对应 GUI Scale；高分屏建议「自动」或「大」，避免界面过小。">
            <select
              className="select cfg-select"
              aria-label="界面尺寸"
              value={profile.guiScale}
              onChange={(e) => {
                const next = GUI_SCALES.find((item) => item.value === e.target.value);
                if (next) apply((p) => ({ ...p, guiScale: next.value }));
              }}
            >
              {GUI_SCALES.map((item) => (
                <option key={item.value} value={item.value}>
                  {item.label}
                </option>
              ))}
            </select>
          </Field>

          <Field label="云" desc="「高品质」为体积云替代效果，对帧率影响更明显。">
            <Segmented
              items={CLOUDS.map((c) => ({ id: c.id, label: c.label }))}
              value={profile.clouds}
              onChange={(id) => {
                const next = CLOUDS.find((c) => c.id === id);
                if (next) apply((p) => ({ ...p, clouds: next.id }));
              }}
            />
          </Field>

          <Field label="全屏" desc="实例首次启动时直接进入全屏；可在游戏内按 F11 切换。" inline>
            <Toggle checked={profile.fullscreen} onChange={(v) => apply((p) => ({ ...p, fullscreen: v }))} />
          </Field>
        </Card>
      </div>

      <aside className="cfg-side">
        <Card pad className="cfg-preview">
          <div className="row row--between" style={{ marginBottom: 10 }}>
            <div className="row" style={{ gap: 7 }}>
              <ScrollText size={14} />
              <span className="cfg-preview__title">最终 options.txt</span>
            </div>
            <Badge tone="outline">预览</Badge>
          </div>

          <div className="cfg-glance">
            <div className="cfg-glance__cell">
              <span className="cfg-glance__label">视场角</span>
              <span className="cfg-glance__value">{profile.fov}°</span>
            </div>
            <div className="cfg-glance__cell">
              <span className="cfg-glance__label">渲染距离</span>
              <span className="cfg-glance__value">{profile.renderDistance} 区块</span>
            </div>
            <div className="cfg-glance__cell">
              <span className="cfg-glance__label">图形</span>
              <span className="cfg-glance__value">{graphicsLabel}</span>
            </div>
            <div className="cfg-glance__cell">
              <span className="cfg-glance__label">帧率</span>
              <span className="cfg-glance__value">{framerateLabel}</span>
            </div>
          </div>

          <div className="cfg-code">
            {previewLines.map(([key, value]) => (
              <div key={key} className="cfg-code__row">
                <span className="cfg-code__k">{key}</span>
                <span className="cfg-code__eq">=</span>
                <span className="cfg-code__v">{value}</span>
              </div>
            ))}
          </div>

          <div className="cfg-preview__foot">
            默认配置会在实例首次启动时写入 <span className="mono">options.txt</span>
            。修改后自动保存，连续调整只写入一次。
          </div>
        </Card>
      </aside>
    </div>
  );
}

/* ===================== 按键设置 ===================== */

function KeysTab({
  profile,
  onBind,
  onRestore,
}: {
  profile: ProfileState;
  onBind: (binding: Binding) => void;
  onRestore: () => void;
}) {
  return (
    <Card pad>
      <div className="cfg-cardhead">
        <Tile tone="blue" size={28}>
          <Keyboard size={14} />
        </Tile>
        <span className="cfg-cardhead__title">按键设置</span>
        <span className="cfg-cardhead__sub">
          {KEYBIND_ACTIONS.length} 个动作 · 修改后自动保存
        </span>
      </div>

      <div className="cfg-kb">
        <div className="cfg-kb__head">
          <span>动作</span>
          <span>主按键</span>
          <span>次按键</span>
          <span style={{ textAlign: 'right' }}>操作</span>
        </div>

        {KEYBIND_ACTIONS.map((action) => {
          const primary = profile.keybinds[action.id] ?? '未设置';
          const secondary = profile.keybindsSecondary[action.id];
          return (
            <div key={action.id} className="cfg-kb__row">
              <div className="cfg-kb__name">
                <span className="cfg-kb__label">{action.label}</span>
                <span className="cfg-kb__hint truncate">{action.hint}</span>
              </div>
              <div>
                <span className="kbd">{primary}</span>
              </div>
              <div>
                {secondary ? (
                  <button
                    type="button"
                    className="cfg-kb__cap"
                    title="点击修改次按键"
                    onClick={() => onBind({ actionId: action.id, slot: 'secondary' })}
                  >
                    <span className="kbd">{secondary}</span>
                  </button>
                ) : (
                  <button
                    type="button"
                    className="cfg-kb__add"
                    onClick={() => onBind({ actionId: action.id, slot: 'secondary' })}
                  >
                    + 添加
                  </button>
                )}
              </div>
              <div className="row" style={{ justifyContent: 'flex-end' }}>
                <Button
                  size="sm"
                  variant="ghost"
                  onClick={() => onBind({ actionId: action.id, slot: 'primary' })}
                >
                  修改
                </Button>
              </div>
            </div>
          );
        })}
      </div>

      <div className="cfg-kbfoot">
        <span className="cfg-kbfoot__note">按键会写入 options.txt，新旧版本通用。修改后同步到默认配置，新实例自动继承。</span>
        <Button variant="secondary" size="sm" icon={<RotateCcw size={13} />} onClick={onRestore}>
          恢复默认按键
        </Button>
      </div>
    </Card>
  );
}

/* ===================== 资源包 ===================== */

function PacksTab({
  profile,
  apply,
  onAdd,
}: {
  profile: ProfileState;
  apply: Apply;
  onAdd: () => void;
}) {
  const enabledCount = profile.resourcePacks.filter((pack) => pack.enabled).length;

  const move = (index: number, delta: number) => {
    apply((p) => {
      const target = index + delta;
      if (target < 0 || target >= p.resourcePacks.length) return p;
      const list = [...p.resourcePacks];
      const current = list[index];
      const swapped = list[target];
      if (!current || !swapped) return p;
      list[index] = swapped;
      list[target] = current;
      return { ...p, resourcePacks: list };
    });
  };

  return (
    <div className="cfg-grid">
      <Card pad>
        <div className="cfg-cardhead">
          <Tile tone="accent" size={28}>
            <ImageIcon size={14} />
          </Tile>
          <span className="cfg-cardhead__title">资源包顺序</span>
          <span className="cfg-cardhead__sub">
            已启用 {enabledCount} / {profile.resourcePacks.length} · 越靠上优先级越高
          </span>
          <Button
            variant="secondary"
            size="sm"
            icon={<Plus size={13} />}
            style={{ marginLeft: 12, flex: 'none' }}
            onClick={onAdd}
          >
            添加资源包
          </Button>
        </div>

        <div className="cfg-packs">
          {profile.resourcePacks.map((pack, index) => (
            <div key={pack.id} className="cfg-pack" data-enabled={pack.enabled}>
              <Toggle
                checked={pack.enabled}
                onChange={(v) =>
                  apply((p) => ({
                    ...p,
                    resourcePacks: p.resourcePacks.map((item) =>
                      item.id === pack.id ? { ...item, enabled: v } : item
                    ),
                  }))
                }
              />
              <Tile size={34} tone={pack.enabled ? 'accent' : 'default'}>
                <ImageIcon size={15} />
              </Tile>
              <div className="grow" style={{ minWidth: 0 }}>
                <div className="row" style={{ gap: 8 }}>
                  <span className="cfg-pack__name truncate">{pack.name}</span>
                  <Badge tone="outline">#{index + 1}</Badge>
                </div>
                <div className="cfg-pack__desc truncate">{pack.desc}</div>
              </div>
              <div className="row" style={{ gap: 2, flex: 'none' }}>
                <IconButton
                  icon={<ArrowUp size={14} />}
                  label="上移"
                  disabled={index === 0}
                  onClick={() => move(index, -1)}
                />
                <IconButton
                  icon={<ArrowDown size={14} />}
                  label="下移"
                  disabled={index === profile.resourcePacks.length - 1}
                  onClick={() => move(index, 1)}
                />
                <IconButton
                  icon={<Trash2 size={14} />}
                  label="删除"
                  onClick={() =>
                    apply((p) => ({
                      ...p,
                      resourcePacks: p.resourcePacks.filter((item) => item.id !== pack.id),
                    }))
                  }
                />
              </div>
            </div>
          ))}
          {profile.resourcePacks.length === 0 && (
            <EmptyState
              icon={<ImageIcon size={20} />}
              title="还没有资源包"
              desc="添加 zip 资源包后会出现在这里，顺序决定覆盖优先级。"
              action={
                <Button variant="primary" size="sm" icon={<Plus size={13} />} onClick={onAdd}>
                  添加资源包
                </Button>
              }
            />
          )}
        </div>
      </Card>

      <aside className="cfg-side">
        <Card pad>
          <div className="row" style={{ gap: 8, marginBottom: 9 }}>
            <Tile tone="accent" size={28}>
              <Layers size={14} />
            </Tile>
            <span style={{ fontSize: 12.5, fontWeight: 700 }}>顺序即优先级</span>
          </div>
          <p className="cfg-note">
            越靠上的资源包优先级越高，同名材质会被上方资源包覆盖。默认配置会随版本继承，新实例无需重复调整。
          </p>
          <hr className="hr" style={{ margin: '12px 0' }} />
          <p className="cfg-note">
            启用状态会写入 options.txt 的 <span className="mono">resourcePacks</span> 列表；被禁用的资源包仍保留在默认配置中。
          </p>
        </Card>
      </aside>
    </div>
  );
}
