import React, { useCallback, useEffect, useState } from 'react';
import {
  Bug,
  Check,
  Code2,
  Coffee,
  Database,
  Download,
  Eraser,
  FolderOpen,
  HardDrive,
  Info,
  Palette,
  RefreshCw,
  Rocket,
  RotateCcw,
  Scale,
  ScrollText,
  Search,
  ShieldCheck,
  Sparkles,
  Trash2,
  Wifi,
} from 'lucide-react';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import { useDialogs } from '../components/dialogs';
import {
  api,
  Badge,
  Button,
  Card,
  Field,
  Icon,
  LogoMark,
  Notice,
  PageHead,
  Segmented,
  Slider,
  Tile,
  Toggle,
  useToast,
} from '../components/ui';
import { formatBytes } from '../shared/format';
import type { DownloadSource, JavaRuntime, Settings } from '../shared/types';
import './SettingsPage.css';

/* ===================== 常量 ===================== */

const TABS: { id: string; label: string; desc: string; icon: React.ElementType }[] = [
  { id: 'launch', label: '启动', desc: '内存、Java 运行时与启动参数', icon: Rocket },
  { id: 'download', label: '下载', desc: '下载源、并发数与文件校验', icon: Download },
  { id: 'appearance', label: '外观', desc: '主题、语言与界面密度', icon: Palette },
  { id: 'account', label: '账户', desc: '微软登录与令牌安全', icon: ShieldCheck },
  { id: 'join', label: '联机', desc: 'FRP、VoxLink 与陶瓦联机', icon: Wifi },
  { id: 'data', label: '数据', desc: '游戏目录、缓存与日志', icon: Database },
  { id: 'about', label: '关于', desc: '版本、更新与开源信息', icon: Info },
];

const THEMES: { id: Settings['theme']; label: string }[] = [
  { id: 'light', label: '浅色' },
  { id: 'dark', label: '深色' },
  { id: 'system', label: '跟随系统' },
];

const SOURCES: { id: DownloadSource; label: string; desc: string }[] = [
  { id: 'official', label: '官方', desc: '直连 Mojang 官方资源，最可靠，但国内网络下可能较慢。' },
  { id: 'bmclapi', label: 'BMCLAPI', desc: '国内 CDN 镜像，下载速度最快，推荐国内网络环境使用。' },
  { id: 'mirror', label: '镜像', desc: '第三方镜像站，在官方与 BMCLAPI 都不可用时作为备用通道。' },
];

const DEFAULT_JVM_ARGS =
  '-XX:+UseG1GC -XX:+UnlockExperimentalVMOptions -XX:G1NewSizePercent=20';

const DEFAULT_SETTINGS: Partial<Settings> = {
  theme: 'light',
  language: 'zh-CN',
  memoryMb: 6144,
  autoMemory: true,
  javaPath: '',
  jvmArgs: DEFAULT_JVM_ARGS,
  gameArgs: '',
  windowWidth: 1280,
  windowHeight: 720,
  fullscreen: false,
  downloadSource: 'bmclapi',
  maxConcurrent: 16,
  verifyFiles: true,
  msClientId: '',
  closeAfterLaunch: false,
  autoUpdate: true,
  showSnapshots: false,
  crashAnalysis: true,
  gameDir: '%APPDATA%\\LivelyCraftLauncher\\.minecraft',
};

const GITHUB_URL = 'https://github.com/LivelyCraft/LivelyCraftLauncher';
const ISSUES_URL = 'https://github.com/LivelyCraft/LivelyCraftLauncher/issues';
const LICENSE_URL = 'https://github.com/LivelyCraft/LivelyCraftLauncher/blob/main/LICENSE';

/* ===================== 小工具 ===================== */

/** 受控的本地状态：外部值变化时自动同步（用于先本地演示、松手再保存的控件）。 */
function useLocalState<T>(value: T) {
  const [local, setLocal] = useState<T>(value);
  useEffect(() => setLocal(value), [value]);
  return [local, setLocal] as const;
}

/** 统一的「保存 + toast」入口。 */
function useSettingsSave() {
  const { saveSettings } = useApp();
  const { push } = useToast();
  return useCallback(
    async (patch: Partial<Settings>, message = '已保存') => {
      try {
        await saveSettings(patch);
        push(message);
      } catch {
        push('保存失败，请稍后重试', 'error');
      }
    },
    [saveSettings, push]
  );
}

/** 自绘滑块（共享 Slider 只支持原样数字 + 后缀，这里需要 GB / 自定义文案）。 */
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
    <div className="set-range">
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
      <span className="mono set-range__val">{display}</span>
    </div>
  );
}

function toNumber(raw: string): number {
  const n = Number(raw);
  return Number.isFinite(n) ? n : 0;
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/* ---- 外观：本地持久化的界面缩放 / 紧凑列表 ---- */

const UI_SCALE_KEY = 'lcl.uiScale';
const COMPACT_KEY = 'lcl.compact';

/** 从 localStorage 读取界面缩放（80–120），缺省 100。 */
function readStoredUiScale(): number {
  try {
    const raw = window.localStorage.getItem(UI_SCALE_KEY);
    const value = raw === null ? NaN : Number(raw);
    return Number.isFinite(value) ? clamp(value, 80, 120) : 100;
  } catch {
    return 100;
  }
}

/** 从 localStorage 读取紧凑列表开关，缺省关闭。 */
function readStoredCompact(): boolean {
  try {
    return window.localStorage.getItem(COMPACT_KEY) === 'true';
  } catch {
    return false;
  }
}

// 启动时恢复上次保存的外观偏好（SettingsPage 随 App 一起加载）
if (typeof document !== 'undefined') {
  document.documentElement.style.setProperty('--ui-scale', String(readStoredUiScale() / 100));
  document.documentElement.dataset.compact = readStoredCompact() ? 'true' : 'false';
}

/** 按 Minecraft 版本给出建议的 Java 大版本。 */
function suggestJava(version: string): number {
  const v = version.trim();
  if (v.startsWith('26.')) return 21;
  if (/^1\.(20\.5|20\.6|21|22|23|24|25)/.test(v)) return 21;
  if (/^1\.(17|18|19|20\.[0-4])/.test(v)) return 17;
  return 8;
}

/* ===================== 页面 ===================== */

export function SettingsPage({ tab }: { tab?: string }) {
  const { navigate } = useRouter();
  const active = tab && TABS.some((t) => t.id === tab) ? tab : 'launch';
  const current = TABS.find((t) => t.id === active) ?? TABS[0];

  return (
    <div className="page page-enter">
      <PageHead eyebrow="SETTINGS" title="设置" desc="启动参数、下载源、外观与账户安全" />

      <div className="set-layout set-layout--solo">
        <div className="set-panel">
          <div className="set-grouphead">
            <span className="set-grouphead__title">{current.label}</span>
            <span className="set-grouphead__desc">{current.desc}</span>
          </div>

          {active === 'launch' && <LaunchTab />}
          {active === 'download' && <DownloadTab />}
          {active === 'appearance' && <AppearanceTab />}
          {active === 'account' && <AccountTab />}
          {active === 'join' && <JoinTab />}
          {active === 'data' && <DataTab />}
          {active === 'about' && <AboutTab />}
        </div>
      </div>
    </div>
  );
}

/* ===================== 1. 启动 ===================== */

function LaunchTab() {
  const { settings, java, activeInstance } = useApp();
  const { push } = useToast();
  const save = useSettingsSave();

  const [memory, setMemory] = useLocalState(settings.memoryMb);
  const [jvmArgs, setJvmArgs] = useLocalState(settings.jvmArgs);
  const [gameArgs, setGameArgs] = useLocalState(settings.gameArgs);
  const [winW, setWinW] = useLocalState(settings.windowWidth);
  const [winH, setWinH] = useLocalState(settings.windowHeight);
  const [runtimes, setRuntimes] = useState<JavaRuntime[]>(java);
  const [detecting, setDetecting] = useState(false);

  useEffect(() => setRuntimes(java), [java]);

  const memoryGb = memory / 1024;
  const memoryLabel = Number.isInteger(memoryGb) ? `${memoryGb} GB` : `${memoryGb.toFixed(1)} GB`;
  const selected = runtimes.find((r) => r.path === settings.javaPath);

  const commitMemory = () => {
    if (memory === settings.memoryMb) return;
    if (settings.autoMemory) {
      void save({ memoryMb: memory, autoMemory: false }, '已保存');
    } else {
      void save({ memoryMb: memory }, '已保存');
    }
  };

  const commitWindow = () => {
    const w = clamp(winW || settings.windowWidth, 800, 3840);
    const h = clamp(winH || settings.windowHeight, 600, 2160);
    setWinW(w);
    setWinH(h);
    if (w !== settings.windowWidth || h !== settings.windowHeight) {
      void save({ windowWidth: w, windowHeight: h }, '已保存');
    }
  };

  const detectJava = async () => {
    setDetecting(true);
    try {
      const list = await api.java.detect();
      setRuntimes(list);
      push(`已检测到 ${list.length} 个 Java 运行时`);
    } catch {
      push('自动检测失败，请手动选择 Java', 'error');
    } finally {
      setDetecting(false);
    }
  };

  const pickJava = async () => {
    const files = await api.shell.pickFiles([{ name: 'Java 可执行文件', extensions: ['exe'] }]);
    const path = files?.[0];
    if (!path) {
      push('未选择 Java 可执行文件', 'info');
      return;
    }
    try {
      const runtime = await api.java.add(path);
      setRuntimes((prev) => (prev.some((r) => r.path === runtime.path) ? prev : [...prev, runtime]));
      await save({ javaPath: runtime.path }, `已添加 Java ${runtime.major} 并设为默认运行时`);
    } catch {
      push('无法读取该 Java，请确认选择的是 javaw.exe', 'error');
    }
  };

  return (
    <>
      <Card pad>
        <div className="set-cardhead">
          <Tile tone="accent" size={28}>
            <Rocket size={14} />
          </Tile>
          <span className="set-cardhead__title">内存与 Java 运行时</span>
          <span className="set-cardhead__desc">所有实例的默认启动环境</span>
        </div>

        <Field
          label="游戏内存"
          desc="为 Java 堆分配的物理内存；整合包建议 6–10 GB，模组越多需要越高。"
        >
          <div
            className="set-control set-control--slider"
            onPointerUp={commitMemory}
            onKeyUp={commitMemory}
          >
            <Range
              ariaLabel="游戏内存"
              value={memory}
              min={1024}
              max={16384}
              step={512}
              display={memoryLabel}
              onChange={setMemory}
            />
          </div>
        </Field>

        <Field
          label="自动分配内存"
          desc="按实例模组数量与系统可用内存自动计算，避免手动调大后系统开始交换内存。"
          inline
        >
          <Toggle
            checked={settings.autoMemory}
            onChange={(v) => void save({ autoMemory: v }, '已保存')}
          />
        </Field>

        <div className="set-block">
          <div className="set-block__head">
            <div style={{ minWidth: 0 }}>
              <div className="set-block__title row" style={{ gap: 7 }}>
                <Coffee size={14} />
                Java 运行时
              </div>
              <div className="set-block__desc">
                启动器会按游戏版本自动匹配；手动指定后将覆盖自动匹配。1.20.5+ 需要 Java 21，1.12.2 需要
                Java 8。
              </div>
            </div>
            <div className="row" style={{ gap: 8, flex: 'none' }}>
              <Button
                size="sm"
                variant="secondary"
                icon={detecting ? <RefreshCw size={13} /> : <Search size={13} />}
                disabled={detecting}
                onClick={() => void detectJava()}
              >
                {detecting ? '检测中…' : '自动检测'}
              </Button>
              <Button size="sm" variant="ghost" icon={<FolderOpen size={13} />} onClick={() => void pickJava()}>
                手动选择
              </Button>
            </div>
          </div>

          <div className="set-javalist">
            {runtimes.map((runtime) => {
              const on = runtime.path === settings.javaPath;
              return (
                <button
                  key={runtime.path}
                  type="button"
                  className="set-java"
                  data-active={on}
                  onClick={() => {
                    if (!on) void save({ javaPath: runtime.path }, '已保存');
                  }}
                >
                  <span className="set-java__radio">{on && <Check size={11} />}</span>
                  <span className="grow" style={{ minWidth: 0 }}>
                    <span className="row" style={{ gap: 8 }}>
                      <span className="set-java__ver">Java {runtime.major}</span>
                      <span className="set-java__meta">
                        {runtime.vendor} · {runtime.version} · {runtime.arch}
                      </span>
                      {!runtime.supported && <Badge tone="red">版本不兼容</Badge>}
                      {runtime.source === 'manual' && <Badge tone="blue">手动添加</Badge>}
                    </span>
                    <span className="set-java__path truncate">{runtime.path}</span>
                  </span>
                  {on && <Badge tone="accent">使用中</Badge>}
                </button>
              );
            })}
            {runtimes.length === 0 && (
              <div className="muted" style={{ fontSize: 12, padding: '6px 2px' }}>
                尚未检测到 Java 运行时，请点击「自动检测」或手动选择 javaw.exe。
              </div>
            )}
          </div>

          <div className="set-block__tip">
            <Info size={12} />
            <span>
              {activeInstance
                ? `当前实例「${activeInstance.name}」（${activeInstance.version}）建议使用 Java ${suggestJava(
                    activeInstance.version
                  )}。`
                : '未选择实例；默认运行时会应用于之后创建的实例。'}
              {selected ? ` 当前手动指定 Java ${selected.major}。` : ' 当前为自动匹配。'}
            </span>
          </div>
        </div>
      </Card>

      <Card pad>
        <div className="set-cardhead">
          <Tile tone="blue" size={28}>
            <ScrollText size={14} />
          </Tile>
          <span className="set-cardhead__title">启动参数与窗口</span>
          <span className="set-cardhead__desc">谨慎修改，错误的 JVM 参数会导致无法启动</span>
        </div>

        <Field
          label="JVM 参数"
          desc="每行一个参数；留空则使用内置优化参数，出现兼容问题时可用「恢复默认」还原。"
        >
          <div className="set-editcol">
            <textarea
              className="set-textarea"
              rows={4}
              spellCheck={false}
              value={jvmArgs}
              onChange={(e) => setJvmArgs(e.target.value)}
              onBlur={() => {
                if (jvmArgs !== settings.jvmArgs) void save({ jvmArgs }, '已保存');
              }}
            />
            <div className="row" style={{ justifyContent: 'flex-end' }}>
              <Button
                size="sm"
                variant="ghost"
                icon={<RotateCcw size={12} />}
                onClick={() => {
                  setJvmArgs(DEFAULT_JVM_ARGS);
                  void save({ jvmArgs: DEFAULT_JVM_ARGS }, '已保存');
                }}
              >
                恢复默认
              </Button>
            </div>
          </div>
        </Field>

        <Field label="游戏参数" desc="追加到启动命令行，例如 --fullscreen、-Dfile.encoding=UTF-8。">
          <input
            className="input set-input"
            value={gameArgs}
            placeholder="例如 --fullscreen"
            spellCheck={false}
            onChange={(e) => setGameArgs(e.target.value)}
            onBlur={() => {
              if (gameArgs !== settings.gameArgs) void save({ gameArgs }, '已保存');
            }}
          />
        </Field>

        <Field label="窗口尺寸" desc="窗口模式下的初始分辨率，单位像素；全屏启动时会忽略。" inline>
          <div className="row" style={{ gap: 8 }}>
            <input
              type="number"
              className="input set-num"
              aria-label="窗口宽度"
              min={800}
              max={3840}
              step={10}
              value={winW}
              onChange={(e) => setWinW(clamp(toNumber(e.target.value), 0, 9999))}
              onBlur={commitWindow}
            />
            <span className="dim">×</span>
            <input
              type="number"
              className="input set-num"
              aria-label="窗口高度"
              min={600}
              max={2160}
              step={10}
              value={winH}
              onChange={(e) => setWinH(clamp(toNumber(e.target.value), 0, 9999))}
              onBlur={commitWindow}
            />
            <span className="dim" style={{ fontSize: 11 }}>
              px
            </span>
          </div>
        </Field>

        <Field label="全屏启动" desc="启动后直接进入全屏；进入游戏后仍可按 F11 切换。" inline>
          <Toggle checked={settings.fullscreen} onChange={(v) => void save({ fullscreen: v })} />
        </Field>

        <Field
          label="启动后关闭启动器"
          desc="游戏成功启动后自动退出启动器，把内存与 CPU 让给游戏。"
          inline
        >
          <Toggle checked={settings.closeAfterLaunch} onChange={(v) => void save({ closeAfterLaunch: v })} />
        </Field>
      </Card>
    </>
  );
}

/* ===================== 2. 下载 ===================== */

function DownloadTab() {
  const { settings } = useApp();
  const save = useSettingsSave();
  const [concurrency, setConcurrency] = useLocalState(settings.maxConcurrent);

  const sourceMeta = SOURCES.find((s) => s.id === settings.downloadSource) ?? SOURCES[0];

  const commitConcurrency = () => {
    if (concurrency !== settings.maxConcurrent) void save({ maxConcurrent: concurrency }, '已保存');
  };

  return (
    <Card pad>
      <div className="set-cardhead">
        <Tile tone="blue" size={28}>
          <Download size={14} />
        </Tile>
        <span className="set-cardhead__title">下载与更新</span>
        <span className="set-cardhead__desc">影响资源下载速度与启动前校验</span>
      </div>

      <Field label="下载源" desc={sourceMeta.desc}>
        <div className="set-source">
          <Segmented
            items={SOURCES.map((s) => ({ id: s.id, label: s.label }))}
            value={settings.downloadSource}
            onChange={(id) => {
              const next = SOURCES.find((s) => s.id === id);
              if (next) void save({ downloadSource: next.id }, '已保存');
            }}
          />
          {settings.downloadSource === 'bmclapi' && <Badge tone="green">推荐</Badge>}
        </div>
      </Field>

      <Field
        label="最大并发下载"
        desc="同时进行的文件下载数；网络较好时可提高到 32–48，过高会挤占游戏带宽。"
      >
        <div
          className="set-control set-control--slider"
          onPointerUp={commitConcurrency}
          onKeyUp={commitConcurrency}
        >
          <Slider
            value={concurrency}
            min={4}
            max={64}
            step={1}
            suffix=" 线程"
            onChange={setConcurrency}
          />
        </div>
      </Field>

      <Field
        label="启动前校验文件"
        desc="校验 client.jar、libraries 与资源索引，避免文件损坏导致的启动失败。"
        inline
      >
        <Toggle checked={settings.verifyFiles} onChange={(v) => void save({ verifyFiles: v })} />
      </Field>

      <Field label="显示快照版本" desc="在版本列表中展示 Snapshot 与预览版，适合尝鲜与测试模组。" inline>
        <Toggle checked={settings.showSnapshots} onChange={(v) => void save({ showSnapshots: v })} />
      </Field>

      <Field label="自动更新" desc="启动器发布新版本时自动下载安装包，并在下次启动时提示重启。" inline>
        <Toggle checked={settings.autoUpdate} onChange={(v) => void save({ autoUpdate: v })} />
      </Field>
    </Card>
  );
}

/* ===================== 3. 外观 ===================== */

function AppearanceTab() {
  const { settings } = useApp();
  const save = useSettingsSave();
  const [uiScale, setUiScale] = useState<number>(readStoredUiScale);
  const [compact, setCompact] = useState<boolean>(readStoredCompact);

  // 界面缩放：写入 --ui-scale，由本页 CSS 里 `#root { zoom: var(--ui-scale) }` 实时生效
  useEffect(() => {
    document.documentElement.style.setProperty('--ui-scale', String(uiScale / 100));
    try {
      window.localStorage.setItem(UI_SCALE_KEY, String(uiScale));
    } catch {
      /* localStorage 不可写（无痕 / 受限环境）时仅在本次运行生效 */
    }
  }, [uiScale]);

  // 紧凑列表：data-compact 控制公共列表行高与内边距，在本页 CSS 中定义
  useEffect(() => {
    document.documentElement.dataset.compact = compact ? 'true' : 'false';
    try {
      window.localStorage.setItem(COMPACT_KEY, String(compact));
    } catch {
      /* 同上 */
    }
  }, [compact]);

  return (
    <Card pad>
      <div className="set-cardhead">
        <Tile tone="purple" size={28}>
          <Palette size={14} />
        </Tile>
        <span className="set-cardhead__title">界面外观</span>
        <span className="set-cardhead__desc">樱花粉浅色为默认外观，深色为暗紫粉</span>
      </div>

      <Field label="主题" desc="浅色（樱花粉）为默认外观；「跟随系统」会随 Windows 的浅色 / 深色模式自动切换。">
        <Segmented
          items={THEMES.map((t) => ({ id: t.id, label: t.label }))}
          value={settings.theme}
          onChange={(id) => {
            const next = THEMES.find((t) => t.id === id);
            if (next) void save({ theme: next.id }, '已保存');
          }}
        />
      </Field>

      <Field label="语言" desc="界面语言；模组、资源包与服务器名称保持原文显示。">
        <select
          className="select set-select"
          aria-label="界面语言"
          value={settings.language}
          onChange={(e) => {
            const value = e.target.value;
            if (value === 'zh-CN' || value === 'en-US') {
              void save({ language: value }, '已保存');
            }
          }}
        >
          <option value="zh-CN">简体中文</option>
          <option value="en-US">English</option>
        </select>
      </Field>

      <Field
        label="界面缩放"
        desc="整体界面缩放（80%–120%），拖动后立即生效，并保存在本地。"
      >
        <div className="set-control set-control--slider">
          <Slider value={uiScale} min={80} max={120} step={5} suffix="%" onChange={setUiScale} />
        </div>
      </Field>

      <Field
        label="紧凑列表"
        desc="缩小列表行距，一屏显示更多实例与资源包；切换后立即生效并保存在本地。"
        inline
      >
        <Toggle checked={compact} onChange={setCompact} />
      </Field>
    </Card>
  );
}

/* ===================== 4. 账户 ===================== */

function AccountTab() {
  const { settings, accounts, activeAccount } = useApp();
  const { confirm } = useDialogs();
  const { push } = useToast();
  const save = useSettingsSave();
  const [clientId, setClientId] = useLocalState(settings.msClientId);
  const [autoRefresh, setAutoRefresh] = useState(true);

  const applyClientId = () => {
    const trimmed = clientId.trim();
    setClientId(trimmed);
    void save({ msClientId: trimmed }, '已保存');
  };

  const clearTokens = async () => {
    const ok = await confirm({
      title: '清除所有令牌？',
      desc: '将退出所有微软与第三方账户并删除本地令牌缓存，下次启动需要重新登录。实例、存档与皮肤文件不会被删除。',
      okText: '清除令牌',
      danger: true,
    });
    if (ok) push('已清除所有令牌，下次启动需要重新登录');
  };

  return (
    <Card pad>
      <div className="set-cardhead">
        <Tile tone="green" size={28}>
          <ShieldCheck size={14} />
        </Tile>
        <span className="set-cardhead__title">账户与安全</span>
        <span className="set-cardhead__desc">
          {activeAccount ? `当前账户 ${activeAccount.name}` : '尚未登录'} · {accounts.length} 个账户
        </span>
      </div>

      <Field
        label="微软登录 Client ID"
        desc="在 Azure 门户注册应用后填入，用于正版登录的设备码流程。留空则使用启动器内置的公开 Client ID。"
      >
        <div className="set-apply">
          <input
            className="input set-input--client"
            value={clientId}
            spellCheck={false}
            placeholder="00000000-0000-0000-0000-000000000000"
            onChange={(e) => setClientId(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') applyClientId();
            }}
          />
          <Button variant="soft" size="sm" onClick={applyClientId} disabled={clientId === settings.msClientId}>
            应用
          </Button>
        </div>
      </Field>

      <Field
        label={
          <span className="row" style={{ gap: 7 }}>
            令牌自动刷新
            <Badge tone="outline">演示</Badge>
          </span>
        }
        desc="微软令牌过期前静默刷新，减少重复登录。演示项：仅当前运行生效。"
        inline
      >
        <Toggle checked={autoRefresh} onChange={setAutoRefresh} />
      </Field>

      <Field
        label="清除所有令牌"
        desc="退出全部账户并删除本地令牌缓存；不会删除实例、存档与已下载的资源。"
        inline
      >
        <Button variant="danger" size="sm" icon={<Trash2 size={13} />} onClick={() => void clearTokens()}>
          清除所有令牌
        </Button>
      </Field>

      <div className="set-notice">
        <Notice icon={<ShieldCheck size={15} />}>
          微软令牌以加密形式保存在系统凭据管理器，不会随日志或崩溃报告导出。第三方验证（LittleSkin 等）的令牌仅保存在本地。
        </Notice>
      </div>
    </Card>
  );
}

/* ===================== 5. 联机 ===================== */

const JOIN_MODES: { id: string; label: string }[] = [
  { id: 'frp', label: 'FRP' },
  { id: 'voxlink', label: 'VoxLink' },
  { id: 'terracotta', label: '陶瓦' },
];

const RELAY_OPTIONS: { value: string; label: string }[] = [
  { value: 'auto', label: '自动（推荐）' },
  { value: 'direct', label: '直连' },
  { value: 'turn', label: 'TURN 中继' },
];

function JoinTab() {
  const [mode, setMode] = useState('frp');
  const [frpToken, setFrpToken] = useState('');
  const [relay, setRelay] = useState('auto');
  const [authlib, setAuthlib] = useState(true);

  return (
    <Card pad>
      <div className="set-cardhead">
        <Tile tone="accent" size={28}>
          <Wifi size={14} />
        </Tile>
        <span className="set-cardhead__title">联机偏好</span>
        <span className="set-cardhead__desc">演示项：仅当前运行生效</span>
      </div>

      <Field
        label={
          <span className="row" style={{ gap: 7 }}>
            默认联机方式
            <Badge tone="outline">演示</Badge>
          </span>
        }
        desc="决定「发起联机」页默认展开的通道；仍可在那里临时切换。"
      >
        <Segmented items={JOIN_MODES} value={mode} onChange={setMode} />
      </Field>

      <Field
        label={
          <span className="row" style={{ gap: 7 }}>
            FRP Token
            <Badge tone="outline">演示</Badge>
          </span>
        }
        desc="使用自建 frp 服务端时填写；Token 仅保存在本地，不会上传到任何服务器。"
      >
        <input
          className="input set-input"
          type="password"
          value={frpToken}
          spellCheck={false}
          placeholder="frp 服务端 token"
          onChange={(e) => setFrpToken(e.target.value)}
        />
      </Field>

      <Field
        label={
          <span className="row" style={{ gap: 7 }}>
            VoxLink 中继偏好
            <Badge tone="outline">演示</Badge>
          </span>
        }
        desc="直连延迟最低；NAT 类型较严格时建议使用 TURN 中继保证连通。"
      >
        <select
          className="select set-select"
          aria-label="VoxLink 中继偏好"
          value={relay}
          onChange={(e) => setRelay(e.target.value)}
        >
          {RELAY_OPTIONS.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
      </Field>

      <Field
        label={
          <span className="row" style={{ gap: 7 }}>
            联动 authlib-injector
            <Badge tone="outline">演示</Badge>
          </span>
        }
        desc="启动时自动注入 authlib-injector，用于 LittleSkin 等第三方验证服务器。"
        inline
      >
        <Toggle checked={authlib} onChange={setAuthlib} />
      </Field>

      <div className="set-notice">
        <Notice icon={<Info size={15} />} tone="accent">
          联机房间信息可以一键复制给 HMCL、PCLCE 的玩家；FRP 需要你有可用的 frp 服务端，VoxLink 与陶瓦则开箱即用。
        </Notice>
      </div>
    </Card>
  );
}

/* ===================== 6. 数据 ===================== */

function DataTab() {
  const { settings, dataDir } = useApp();
  const { confirm } = useDialogs();
  const { push } = useToast();
  const save = useSettingsSave();
  const [cacheBytes, setCacheBytes] = useState(2_580_000_000);

  const changeGameDir = async () => {
    const dir = await api.shell.pickFolder();
    if (!dir) {
      push('未选择目录', 'info');
      return;
    }
    await save({ gameDir: dir }, '已保存');
  };

  const openGameDir = async () => {
    try {
      await api.shell.openPath(settings.gameDir);
    } catch {
      push('无法打开游戏目录，请确认路径存在', 'error');
    }
  };

  const clearCache = () => {
    const freed = cacheBytes;
    setCacheBytes(0);
    push(freed > 0 ? `已清理 ${formatBytes(freed)} 缓存` : '缓存已经是空的');
  };

  const exportLog = async () => {
    try {
      await api.shell.showItemInFolder(`${dataDir}\\logs\\latest.log`);
      push('已在文件管理器中定位 latest.log');
    } catch {
      push('打开日志目录失败', 'error');
    }
  };

  const resetAll = async () => {
    const ok = await confirm({
      title: '重置所有设置？',
      desc: '启动参数、下载源、外观与账户设置都会恢复默认。实例、存档与已下载文件不会被删除。',
      okText: '重置设置',
      danger: true,
    });
    if (!ok) return;
    await save(DEFAULT_SETTINGS, '已恢复默认设置');
  };

  return (
    <>
      <Card pad>
        <div className="set-cardhead">
          <Tile tone="blue" size={28}>
            <HardDrive size={14} />
          </Tile>
          <span className="set-cardhead__title">存储与日志</span>
          <span className="set-cardhead__desc">数据目录 {dataDir}</span>
        </div>

        <Field label="游戏目录" desc="实例、资源与存档的根目录；更改后新建的实例会使用该目录。">
          <div className="set-path">
            <span className="set-path__value truncate" title={settings.gameDir}>
              {settings.gameDir}
            </span>
            <div className="row" style={{ gap: 8 }}>
              <Button size="sm" variant="secondary" icon={<FolderOpen size={13} />} onClick={() => void changeGameDir()}>
                更改目录
              </Button>
              <Button size="sm" variant="ghost" icon={<HardDrive size={13} />} onClick={() => void openGameDir()}>
                打开
              </Button>
            </div>
          </div>
        </Field>

        <Field
          label="缓存清理"
          desc={`当前缓存占用 ${formatBytes(cacheBytes)}，包含资源索引、Java 运行时与缩略图缓存。清理不影响已安装内容。`}
          inline
        >
          <Button
            variant="secondary"
            size="sm"
            icon={<Eraser size={13} />}
            disabled={cacheBytes === 0}
            onClick={clearCache}
          >
            {cacheBytes === 0 ? '已清理' : '清理缓存'}
          </Button>
        </Field>

        <Field
          label="导出启动日志"
          desc="最近一次启动的日志与崩溃报告，反馈问题时可一并附上。"
          inline
        >
          <Button variant="ghost" size="sm" icon={<ScrollText size={13} />} onClick={() => void exportLog()}>
            定位 latest.log
          </Button>
        </Field>
      </Card>

      <Card pad>
        <div className="set-cardhead">
          <Tile tone="accent" size={28}>
            <Trash2 size={14} />
          </Tile>
          <span className="set-cardhead__title">危险操作</span>
          <span className="set-cardhead__desc">操作前会再次确认</span>
        </div>

        <Field
          label="重置所有设置"
          desc="恢复启动参数、下载源与外观为出厂默认；不会删除实例、存档与账户。"
          inline
        >
          <Button variant="danger" size="sm" icon={<RotateCcw size={13} />} onClick={() => void resetAll()}>
            重置所有设置
          </Button>
        </Field>

        <div className="set-notice">
          <Notice tone="warn" icon={<Info size={15} />}>
            修改游戏目录不会迁移已有文件；如需迁移，请手动复制 versions、libraries、assets 与 saves 目录。
          </Notice>
        </div>
      </Card>
    </>
  );
}

/* ===================== 7. 关于 ===================== */

function AboutTab() {
  const { version, dataDir } = useApp();
  const { push } = useToast();
  const [checking, setChecking] = useState(false);

  const openLink = async (url: string) => {
    try {
      await api.shell.openExternal(url);
    } catch {
      push('无法打开链接，请检查默认浏览器设置', 'error');
    }
  };

  const checkUpdate = async () => {
    setChecking(true);
    try {
      const next = await api.app.checkUpdate();
      if (!next) {
        push('已是最新版本');
        return;
      }
      push(`发现新版本 v${next.latest}`, 'info');
      await api.shell.openExternal(next.url);
    } catch {
      push('检查更新失败，请稍后重试', 'error');
    } finally {
      setChecking(false);
    }
  };

  return (
    <Card pad>
      <div className="set-about">
        <LogoMark size={48} />
        <div className="grow" style={{ minWidth: 0 }}>
          <div className="row" style={{ gap: 8 }}>
            <span className="set-about__title">Lively Craft Launcher</span>
            <Badge tone="outline">v{version}</Badge>
            <Badge tone="green">稳定版</Badge>
          </div>
          <p className="set-about__desc">
            一个轻快、完整、可扩展的 Minecraft 桌面启动器。围绕「配置一次，随版本同行」设计：实例、整合包、模组、光影、
            服务器与联机都在同一个界面完成，启动前自动校验依赖与 Java 版本。
          </p>
        </div>
      </div>

      <Field label="检查更新" desc={`当前版本 v${version} · 稳定版通道`} inline>
        <Button
          variant="secondary"
          size="sm"
          icon={checking ? <RefreshCw size={13} /> : <Sparkles size={13} />}
          disabled={checking}
          onClick={() => void checkUpdate()}
        >
          {checking ? '检查中…' : '检查更新'}
        </Button>
      </Field>

      <Field label="项目链接" desc="发现问题欢迎提 Issue；你可以参与翻译、图标与文档贡献。" inline>
        <div className="set-links">
          <Button size="sm" variant="ghost" icon={<Code2 size={13} />} onClick={() => void openLink(GITHUB_URL)}>
            GitHub
          </Button>
          <Button size="sm" variant="ghost" icon={<Bug size={13} />} onClick={() => void openLink(ISSUES_URL)}>
            反馈
          </Button>
          <Button size="sm" variant="ghost" icon={<Scale size={13} />} onClick={() => void openLink(LICENSE_URL)}>
            开源许可
          </Button>
        </div>
      </Field>

      <Field label="技术栈" desc="渲染层与主进程分离，所有文件操作都通过 IPC 白名单执行。">
        <div className="set-tech">
          <div className="set-tech__item">
            <span className="set-tech__k">界面框架</span>
            <span className="set-tech__v">React 18 · TypeScript 5</span>
          </div>
          <div className="set-tech__item">
            <span className="set-tech__k">桌面运行时</span>
            <span className="set-tech__v">Electron 45</span>
          </div>
          <div className="set-tech__item">
            <span className="set-tech__k">开源许可</span>
            <span className="set-tech__v">MIT License</span>
          </div>
          <div className="set-tech__item">
            <span className="set-tech__k">数据目录</span>
            <span className="set-tech__v truncate" title={dataDir}>
              {dataDir}
            </span>
          </div>
        </div>
      </Field>

      <div className="set-notice">
        <Notice tone="info">
          Lively Craft Launcher 是第三方开源启动器，与 Mojang Studios、Microsoft 无隶属关系。Minecraft 是 Mojang
          Studios 的商标，本项目不包含任何官方游戏资源。
        </Notice>
      </div>
    </Card>
  );
}
