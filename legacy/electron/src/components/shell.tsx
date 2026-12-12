import React, { useEffect, useRef, useState } from 'react';
import {
  ArrowDownToLine,
  Boxes,
  Check,
  ChevronDown,
  CircleHelp,
  Coffee,
  Copy,
  Download,
  FolderTree,
  LayoutDashboard,
  LayoutGrid,
  Minus,
  Moon,
  Palette,
  Server,
  Settings as SettingsIcon,
  SlidersHorizontal,
  Square,
  Star,
  Sun,
  UserRound,
  Wifi,
  Wrench,
  X,
} from 'lucide-react';
import { Icon, IconButton, LogoMark, SkinAvatar, api } from './ui';
import type { TaskProgress } from '../shared/types';
import { useApp } from '../state/app';
import { PageId, useRouter } from '../state/router';
import './shell.css';

type IconType = React.ElementType;

interface SubItem {
  key: string;
  label: string;
  icon?: IconType;
  /** 跳到别的页面（例如实例 → 默认配置） */
  page?: PageId;
}

interface NavEntry {
  page: PageId;
  label: string;
  icon: IconType;
  subs?: SubItem[];
}

export const NAV: NavEntry[] = [
  { page: 'home', label: '主页', icon: LayoutDashboard },
  {
    page: 'instances',
    label: '实例',
    icon: FolderTree,
    subs: [
      { key: 'all', label: '全部实例', icon: LayoutGrid },
      { key: 'favorite', label: '收藏', icon: Star },
      { key: 'broken', label: '需要修复', icon: Wrench },
      { key: 'config', label: '默认配置', icon: SlidersHorizontal, page: 'config' },
    ],
  },
  {
    page: 'download',
    label: '下载',
    icon: ArrowDownToLine,
    subs: [
      { key: 'release', label: '正式版', icon: Check },
      { key: 'snapshot', label: '快照', icon: Coffee },
      { key: 'all', label: '全部版本', icon: Boxes },
    ],
  },
  {
    page: 'resources',
    label: '资源',
    icon: Boxes,
    subs: [
      { key: 'mod', label: '模组', icon: Boxes },
      { key: 'resourcepack', label: '资源包', icon: LayoutGrid },
      { key: 'shader', label: '光影', icon: Palette },
      { key: 'world', label: '世界', icon: FolderTree },
      { key: 'modpack', label: '整合包', icon: Download },
    ],
  },
  {
    page: 'servers',
    label: '服务器',
    icon: Server,
    subs: [
      { key: 'servers', label: '服务器列表', icon: Server },
      { key: 'join', label: '联机', icon: Wifi },
    ],
  },
  {
    page: 'accounts',
    label: '账户',
    icon: UserRound,
    subs: [
      { key: 'accounts', label: '账户列表', icon: UserRound },
      { key: 'skins', label: '皮肤库', icon: Palette },
    ],
  },
  {
    page: 'settings',
    label: '设置',
    icon: SettingsIcon,
    subs: [
      { key: 'launch', label: '启动', icon: SettingsIcon },
      { key: 'download', label: '下载', icon: Download },
      { key: 'appearance', label: '外观', icon: Sun },
      { key: 'account', label: '账户', icon: UserRound },
      { key: 'join', label: '联机', icon: Wifi },
      { key: 'data', label: '数据', icon: Boxes },
      { key: 'about', label: '关于', icon: CircleHelp },
    ],
  },
];

/** 某个路由下，顶部导航与左侧子菜单的激活项 */
export function resolveActive(route: { page: PageId; tab?: string }): { top: PageId; sub?: string; entry?: NavEntry } {
  if (route.page === 'config') {
    const entry = NAV.find((n) => n.page === 'instances');
    return { top: 'instances', sub: 'config', entry };
  }
  const entry = NAV.find((n) => n.page === route.page);
  const sub = entry?.subs ? (route.tab && entry.subs.some((s) => s.key === route.tab) ? route.tab : entry.subs[0].key) : undefined;
  return { top: route.page, sub, entry };
}

export function TopNav() {
  const { route, navigate } = useRouter();
  const { settings, theme } = useApp();
  const active = resolveActive(route);

  return (
    <header className="topnav">
      <div className="topnav__brand drag">
        <LogoMark size={24} />
        <div className="topnav__brandtext">
          <span className="topnav__title">Lively Craft</span>
          <span className="topnav__sub">Launcher</span>
        </div>
      </div>
      <nav className="topnav__items">
        {NAV.map((item) => {
          const isActive = active.top === item.page;
          return (
            <button
              key={item.page}
              className="topnav__item"
              data-active={isActive}
              onClick={() => {
                if (item.page === 'home') {
                  navigate('home');
                  return;
                }
                const first = item.subs?.[0];
                if (first?.page) navigate(first.page);
                else navigate(item.page, first ? { tab: first.key } : undefined);
              }}
            >
              <Icon as={item.icon} size={15} strokeWidth={isActive ? 2.1 : 1.8} />
              <span>{item.label}</span>
            </button>
          );
        })}
      </nav>
      <div className="topnav__right">
        <IconButton
          icon={settings.theme === 'dark' ? <Sun size={16} /> : <Moon size={16} />}
          label={settings.theme === 'dark' ? '切换浅色' : '切换深色'}
          onClick={() => theme(settings.theme === 'dark' ? 'light' : 'dark')}
        />
      </div>
    </header>
  );
}

export function SubNav() {
  const { route, navigate } = useRouter();
  const { instances, activeInstanceId } = useApp();
  const active = resolveActive(route);
  const entry = active.entry;
  if (!entry?.subs) return null;

  return (
    <aside className="subnav">
      <div className="subnav__head">
        <span className="subnav__kicker">{entry.label}</span>
        <span className="subnav__count">
          {entry.page === 'instances' ? `${instances.length} 个实例` : entry.subs.length + ' 项'}
        </span>
      </div>
      <div className="subnav__list">
        {entry.subs.map((sub) => {
          const isActive = active.sub === sub.key;
          return (
            <button
              key={sub.key}
              className="subnav__item"
              data-active={isActive}
              onClick={() => {
                if (sub.page) {
                  navigate(sub.page, { instanceId: activeInstanceId });
                  return;
                }
                navigate(entry.page, { tab: sub.key });
              }}
            >
              {sub.icon && <Icon as={sub.icon} size={15} />}
              <span className="grow truncate" style={{ textAlign: 'left' }}>{sub.label}</span>
            </button>
          );
        })}
      </div>
    </aside>
  );
}

export function TitleBar() {
  const { route, navigate } = useRouter();
  const { activeInstance, instances, setActiveInstance, setActiveAccount, activeAccount, accounts } = useApp();
  const [openInstance, setOpenInstance] = useState(false);
  const [openAccount, setOpenAccount] = useState(false);
  const popRef = useRef<HTMLDivElement>(null);
  const [maximized, setMaximized] = useState(false);
  /** 正在运行的下载任务数量（用于下载按钮上的小红点） */
  const [runningTasks, setRunningTasks] = useState(0);

  useEffect(() => {
    void api.window.isMaximized().then(setMaximized);
    return api.window.onMaximizeChange(setMaximized);
  }, []);

  useEffect(() => {
    let alive = true;
    const tasks = new Map<string, TaskProgress>();
    const recount = () => {
      if (!alive) return;
      let running = 0;
      tasks.forEach((t) => {
        if (t.status === 'running') running += 1;
      });
      setRunningTasks(running);
    };

    void api.tasks
      .list()
      .then((list) => {
        list.forEach((t) => tasks.set(t.id, t));
        recount();
      })
      .catch(() => {
        /* 任务列表读取失败时保持静默，红点按后续推送更新 */
      });

    const off = api.tasks.onUpdate((t) => {
      tasks.set(t.id, t);
      recount();
    });

    return () => {
      alive = false;
      off();
    };
  }, []);

  useEffect(() => {
    const onDoc = (e: MouseEvent) => {
      if (!popRef.current?.contains(e.target as Node)) {
        setOpenInstance(false);
        setOpenAccount(false);
      }
    };
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);

  const active = resolveActive(route);
  const crumb = active.entry?.subs?.find((s) => s.key === active.sub)?.label;
  const pageLabel = route.page === 'home' ? '主页' : active.entry?.label ?? '主页';

  return (
    <header
      className="titlebar drag"
      onDoubleClick={(e) => {
        // 只响应标题栏空白处，避免双击标题栏内的按钮 / 芯片时切换窗口状态
        if (e.target === e.currentTarget) api.window.toggleMaximize();
      }}
    >
      <div className="titlebar__left no-drag">
        <span className="titlebar__page">{pageLabel}</span>
        {crumb && (
          <>
            <span className="titlebar__dot" />
            <span className="titlebar__crumb">{crumb}</span>
          </>
        )}
        {activeInstance && (
          <>
            <span className="titlebar__dot" />
            <button className="instchip" onClick={() => setOpenInstance((v) => !v)}>
              {activeInstance.icon ? (
                <img src={activeInstance.icon} alt="" className="instchip__icon" />
              ) : (
                <span className="instchip__icon instchip__icon--fallback" />
              )}
              <span className="truncate" style={{ maxWidth: 220 }}>{activeInstance.name}</span>
              <ChevronDown size={13} style={{ opacity: 0.6 }} />
            </button>
          </>
        )}
      </div>

      <div className="titlebar__right no-drag" ref={popRef}>
        <button className="acctchip" onClick={() => setOpenAccount((v) => !v)} title="切换账户">
          <SkinAvatar src={activeAccount?.avatarUrl} size={22} />
          <span>{activeAccount?.name ?? '未登录'}</span>
          <ChevronDown size={12} style={{ opacity: 0.6 }} />
        </button>
        <span className="titlebar__sep" />
        <span className="titlebar__taskwrap">
          <IconButton icon={<Download size={16} />} label="下载任务" onClick={() => navigate('download')} />
          {runningTasks > 0 && (
            <span className="titlebar__taskbadge" title={`${runningTasks} 个下载任务进行中`}>
              {runningTasks > 99 ? '99+' : runningTasks}
            </span>
          )}
        </span>
        <IconButton icon={<CircleHelp size={16} />} label="帮助与反馈" onClick={() => navigate('settings', { tab: 'about' })} />
        <span className="titlebar__sep" />
        <div className="wincontrols">
          <button onClick={() => api.window.minimize()} aria-label="最小化">
            <Minus size={15} />
          </button>
          <button
            onClick={() => api.window.toggleMaximize()}
            aria-label={maximized ? '还原' : '最大化'}
            title={maximized ? '还原' : '最大化'}
          >
            {maximized ? <Copy size={13} strokeWidth={1.8} /> : <Square size={12} />}
          </button>
          <button onClick={() => api.window.close()} aria-label="关闭" className="wincontrols__close">
            <X size={15} />
          </button>
        </div>

        {openInstance && (
          <div className="popover" style={{ right: 120, top: 46, width: 300 }}>
            <div className="popover__title">快速切换实例</div>
            {instances.map((i) => (
              <button
                key={i.id}
                className="popover__row"
                data-active={i.id === activeInstance?.id}
                onClick={() => {
                  setActiveInstance(i.id);
                  setOpenInstance(false);
                }}
              >
                {i.icon ? <img src={i.icon} alt="" className="instchip__icon" /> : <span className="instchip__icon" />}
                <span className="grow truncate" style={{ textAlign: 'left' }}>{i.name}</span>
                <span className="dim" style={{ fontSize: 11 }}>{i.loader === 'vanilla' ? '原版' : i.loader}</span>
                {i.id === activeInstance?.id && <Check size={14} style={{ color: 'var(--accent)' }} />}
              </button>
            ))}
            <div className="popover__foot">
              <button
                onClick={() => {
                  navigate('instances');
                  setOpenInstance(false);
                }}
              >
                管理全部实例
              </button>
            </div>
          </div>
        )}

        {openAccount && (
          <div className="popover" style={{ right: 150, top: 46, width: 280 }}>
            <div className="popover__title">切换账户</div>
            {accounts.map((a) => (
              <button
                key={a.id}
                className="popover__row"
                data-active={a.id === activeAccount?.id}
                onClick={() => {
                  setActiveAccount(a.id);
                  setOpenAccount(false);
                }}
              >
                <SkinAvatar src={a.avatarUrl} size={24} />
                <span className="grow truncate" style={{ textAlign: 'left' }}>{a.name}</span>
                <span className="dim" style={{ fontSize: 11 }}>
                  {a.type === 'microsoft' ? '正版' : a.type === 'thirdparty' ? '第三方' : '离线'}
                </span>
                {a.id === activeAccount?.id && <Check size={14} style={{ color: 'var(--accent)' }} />}
              </button>
            ))}
            <div className="popover__foot">
              <button
                onClick={() => {
                  navigate('accounts');
                  setOpenAccount(false);
                }}
              >
                管理账户与皮肤
              </button>
            </div>
          </div>
        )}
      </div>
    </header>
  );
}

export function StatusBar() {
  const { java, settings, version, isMock } = useApp();
  const javaMajor = java.find((j) => j.supported)?.major ?? 21;
  return (
    <footer className="statusbar">
      <span className="statusbar__dot" />
      <span>全部系统运行正常</span>
      <span className="statusbar__sep" />
      <span className="dim">Java {javaMajor}</span>
      <span className="statusbar__sep" />
      <span className="dim">下载源 {settings.downloadSource === 'bmclapi' ? 'BMCLAPI' : settings.downloadSource === 'official' ? '官方' : '镜像'}</span>
      <span className="grow" />
      {isMock && <span className="statusbar__mode">演示数据</span>}
      <span className="dim">Lively Craft Launcher v{version}</span>
    </footer>
  );
}
