import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Boxes,
  Clock,
  Download,
  DownloadCloud,
  ExternalLink,
  Globe2,
  Package,
  Play,
  Puzzle,
  RefreshCw,
  Save,
  SearchX,
  Server,
  Sparkles,
  X,
} from 'lucide-react';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import type { Route } from '../state/router';
import { useDialogs } from '../components/dialogs';
import {
  api,
  Badge,
  Button,
  Card,
  EmptyState,
  Icon,
  IconButton,
  Modal,
  Notice,
  PageHead,
  Progress,
  SearchInput,
  Segmented,
  Tabs,
  useToast,
} from '../components/ui';
import { formatBytes, formatCount, formatRelative, formatSpeed, loaderLabel } from '../shared/format';
import type { ModpackResult, ResourceItem, ResourceKind, TaskProgress } from '../shared/types';
import './ResourcesPage.css';

/* ============================================================
   资源中心：模组 / 资源包 / 光影 / 世界 / 整合包
   数据来自 api.resources.search 与 api.modpacks.search（演示模式为 fixtures），
   页面内补充少量演示条目以让每个分类都有足够内容，不修改 shared/fixtures.ts。
   ============================================================ */

type ResourceTab = Exclude<ResourceKind, 'modpack'>;
type SourceFilter = 'all' | 'modrinth' | 'curseforge';
type SortMode = 'downloads' | 'updated';
type PackMode = 'instance' | 'server' | 'save';

interface PackEntry extends ModpackResult {
  /** 页面内的演示更新时间，用于「最近更新」排序与展示 */
  updatedAt: number;
}

const DAY = 86_400_000;
const NOW = Date.now();

const TABS: { id: ResourceKind; label: string }[] = [
  { id: 'mod', label: '模组' },
  { id: 'resourcepack', label: '资源包' },
  { id: 'shader', label: '光影' },
  { id: 'world', label: '世界' },
  { id: 'modpack', label: '整合包' },
];

const TAB_LABEL: Record<ResourceKind, string> = {
  mod: '模组',
  resourcepack: '资源包',
  shader: '光影',
  world: '世界',
  modpack: '整合包',
};

const GAME_VERSIONS = ['26.2', '1.21.4', '1.21.1', '1.20.1'];

const LOADERS: { id: string; label: string }[] = [
  { id: 'fabric', label: 'Fabric' },
  { id: 'forge', label: 'Forge' },
  { id: 'neoforge', label: 'NeoForge' },
  { id: 'quilt', label: 'Quilt' },
];

const SOURCE_ITEMS: { id: SourceFilter; label: string }[] = [
  { id: 'all', label: '全部' },
  { id: 'modrinth', label: 'Modrinth' },
  { id: 'curseforge', label: 'CurseForge' },
];

const SORT_ITEMS: { id: SortMode; label: string }[] = [
  { id: 'downloads', label: '下载量' },
  { id: 'updated', label: '最近更新' },
];

const SOURCE_LABEL: Record<string, string> = {
  modrinth: 'Modrinth',
  curseforge: 'CurseForge',
  local: '本地',
};

const KIND_ICON: Record<ResourceKind, React.ElementType> = {
  mod: Puzzle,
  resourcepack: Package,
  shader: Sparkles,
  world: Globe2,
  modpack: Boxes,
};

const PACK_MODE_LABEL: Record<PackMode, string> = {
  instance: '正在安装为新游戏',
  server: '正在部署服务端',
  save: '正在另存整合包',
};

const CURSEFORGE_PATH: Record<ResourceKind, string> = {
  mod: 'mc-mods',
  resourcepack: 'texture-packs',
  shader: 'shaders',
  world: 'worlds',
  modpack: 'modpacks',
};

/** 默认实例里演示出来的「已安装」资源 */
const DEMO_INSTALLED = ['rf-3', 'rf-5', 'rp-1', 'sh-1', 'wld-2'];

/* ---------- 页面内补充的演示资源 ---------- */

const EXTRA_MODS: ResourceItem[] = [
  {
    id: 'res-mod-create',
    kind: 'mod',
    name: 'Create 机械动力',
    slug: 'create',
    description: '齿轮、传动轴与自动化机械，几乎所有科技整合包的核心模组。',
    source: 'modrinth',
    downloads: 96_400_000,
    follows: 218_000,
    categories: ['科技', '装饰'],
    loaders: ['fabric', 'forge', 'neoforge'],
    gameVersions: ['1.21.1', '1.20.1'],
    author: 'simibubi',
    updatedAt: NOW - DAY * 2,
  },
  {
    id: 'res-mod-dh',
    kind: 'mod',
    name: 'Distant Horizons',
    slug: 'distant-horizons',
    description: '用 LOD 渲染超远视距，与 Sodium 搭配几乎不掉帧，远景终于不再是雾。',
    source: 'curseforge',
    downloads: 24_100_000,
    follows: 96_000,
    categories: ['优化', '画质'],
    loaders: ['fabric', 'neoforge'],
    gameVersions: ['26.2', '1.21.4', '1.21.1'],
    author: 'jeseibel',
    updatedAt: NOW - DAY * 6,
  },
];

const EXTRA_RESOURCE_PACKS: ResourceItem[] = [
  {
    id: 'res-rp-leaves',
    kind: 'resourcepack',
    name: 'Better Leaves',
    slug: 'better-leaves',
    description: '让树叶更蓬松自然，同时保留原版方块的整体观感。',
    source: 'curseforge',
    downloads: 6_240_000,
    categories: ['原版风', '16x'],
    gameVersions: ['26.2', '1.21.4', '1.20.1'],
    author: 'Motschen',
    updatedAt: NOW - DAY * 3,
  },
  {
    id: 'res-rp-tweaks',
    kind: 'resourcepack',
    name: 'Vanilla Tweaks',
    slug: 'vanilla-tweaks',
    description: '原版风格微调合集：界面、物品、音效与 HUD，可按需单独下载。',
    source: 'modrinth',
    downloads: 12_800_000,
    categories: ['原版风', '实用'],
    gameVersions: ['26.2', '1.21.4', '1.21.1'],
    author: 'Vanilla Tweaks',
    updatedAt: NOW - DAY * 8,
  },
  {
    id: 'res-rp-mizuno',
    kind: 'resourcepack',
    name: "Mizuno's 16 Craft",
    slug: 'mizunos-16-craft',
    description: '清新柔和的日系材质，建筑与截图都非常耐看。',
    source: 'curseforge',
    downloads: 8_610_000,
    categories: ['清新', '16x'],
    gameVersions: ['26.2', '1.21.4', '1.20.1'],
    author: 'Mizuno',
    updatedAt: NOW - DAY * 15,
  },
  {
    id: 'res-rp-barebones',
    kind: 'resourcepack',
    name: 'Bare Bones',
    slug: 'bare-bones',
    description: '极简扁平风材质，适合做宣传图、地图封面与低配设备。',
    source: 'curseforge',
    downloads: 15_300_000,
    categories: ['极简', '16x'],
    gameVersions: ['1.21.4', '1.21.1', '1.20.1'],
    author: 'Bare Bones Team',
    updatedAt: NOW - DAY * 26,
  },
  {
    id: 'res-rp-chests',
    kind: 'resourcepack',
    name: 'Chests & Barrels',
    slug: 'chests-and-barrels',
    description: '更清晰的箱子与木桶贴图，仓库一眼就能分清装了哪些矿物。',
    source: 'modrinth',
    downloads: 2_380_000,
    categories: ['装饰', '16x'],
    gameVersions: ['26.2', '1.21.4'],
    author: 'NinjaGuy',
    updatedAt: NOW - DAY * 5,
  },
];

const EXTRA_SHADERS: ResourceItem[] = [
  {
    id: 'res-sh-solas',
    kind: 'shader',
    name: 'Solas Shader',
    slug: 'solas-shader',
    description: '写实风格与性能之间的平衡，支持距离雾、水面反射与软阴影。',
    source: 'modrinth',
    downloads: 3_240_000,
    categories: ['光影', '均衡'],
    gameVersions: ['26.2', '1.21.4'],
    author: 'septonious',
    updatedAt: NOW - DAY * 4,
  },
  {
    id: 'res-sh-voxels',
    kind: 'shader',
    name: 'Rethinking Voxels',
    slug: 'rethinking-voxels',
    description: '基于 Complementary 的体素风格光影，色彩浓郁、光柱明显。',
    source: 'modrinth',
    downloads: 5_420_000,
    categories: ['光影', '体素'],
    gameVersions: ['26.2'],
    author: 'gri573',
    updatedAt: NOW - DAY * 9,
  },
  {
    id: 'res-sh-kappa',
    kind: 'shader',
    name: 'Kappa Shader',
    slug: 'kappa-shader',
    description: '电影感色调与体积云，适合截图、录像与建筑展示。',
    source: 'curseforge',
    downloads: 2_860_000,
    categories: ['光影', '电影感'],
    gameVersions: ['26.2', '1.21.4', '1.20.1'],
    author: 'RRe36',
    updatedAt: NOW - DAY * 18,
  },
  {
    id: 'res-sh-makeup',
    kind: 'shader',
    name: 'MakeUp - Ultra Fast',
    slug: 'makeup-ultra-fast',
    description: '为低配设备准备的轻量光影，优先保证帧率，仍保留柔和光照。',
    source: 'curseforge',
    downloads: 7_930_000,
    categories: ['光影', '低配'],
    gameVersions: ['26.2', '1.21.4', '1.21.1', '1.20.1'],
    author: 'XavierFST',
    updatedAt: NOW - DAY * 30,
  },
];

const EXTRA_WORLDS: ResourceItem[] = [
  {
    id: 'res-wld-greenfield',
    kind: 'world',
    name: 'Greenfield 现代都市',
    slug: 'greenfield',
    description: '完全手工搭建的现代城市地图，1:1 还原街景与建筑细节。',
    source: 'modrinth',
    downloads: 4_260_000,
    categories: ['建筑', '城市'],
    gameVersions: ['1.21.4', '1.20.1'],
    author: 'Greenfield Team',
    updatedAt: NOW - DAY * 7,
  },
  {
    id: 'res-wld-parkour',
    kind: 'world',
    name: 'Parkour Paradise 3',
    slug: 'parkour-paradise-3',
    description: '200 关跑酷地图，含检查点与多人排行，适合和朋友比手速。',
    source: 'curseforge',
    downloads: 1_820_000,
    categories: ['跑酷', '挑战'],
    gameVersions: ['1.21.1'],
    author: 'Hielke',
    updatedAt: NOW - DAY * 12,
  },
  {
    id: 'res-wld-terra',
    kind: 'world',
    name: 'Terra Swoop Force',
    slug: 'terra-swoop-force',
    description: '经典鞘翅飞行冒险地图，四条路线与计时挑战，手感依旧顺滑。',
    source: 'modrinth',
    downloads: 2_610_000,
    categories: ['冒险', '鞘翅'],
    gameVersions: ['1.21.4'],
    author: 'Swoop Force Team',
    updatedAt: NOW - DAY * 21,
  },
  {
    id: 'res-wld-skyblock4',
    kind: 'world',
    name: 'Skyblock 4: Rough Start',
    slug: 'skyblock-4',
    description: '空岛生存系列第四部，包含任务、商店与多种难度开局。',
    source: 'curseforge',
    downloads: 980_000,
    categories: ['空岛', '生存'],
    gameVersions: ['1.20.1', '1.21.1'],
    author: 'Crow',
    updatedAt: NOW - DAY * 34,
  },
];

const EXTRA_RESOURCES: Record<ResourceTab, ResourceItem[]> = {
  mod: EXTRA_MODS,
  resourcepack: EXTRA_RESOURCE_PACKS,
  shader: EXTRA_SHADERS,
  world: EXTRA_WORLDS,
};

const EXTRA_MODPACKS: PackEntry[] = [
  {
    id: 'pack-rlcraft',
    name: 'RLCraft',
    source: 'curseforge',
    icon: '/covers/rlcraft.svg',
    description: '硬核生存整合包：饥饿、体温、口渴与巨龙的威胁，1.12.2 的经典难度。',
    downloads: 30_200_000,
    gameVersions: ['1.12.2'],
    loaders: ['forge'],
    version: '2.9.4',
    updatedAt: NOW - DAY * 4,
  },
  {
    id: 'pack-vault',
    name: 'Vault Hunters 3rd Edition',
    source: 'curseforge',
    description: '刷宝箱、点技能、做任务，把刷本做成主线的整合包。',
    downloads: 6_810_000,
    gameVersions: ['1.18.2'],
    loaders: ['forge'],
    version: '3.15.4',
    updatedAt: NOW - DAY * 11,
  },
  {
    id: 'pack-cab',
    name: 'Create: Above and Beyond',
    source: 'curseforge',
    description: '围绕机械动力展开的科技整合包，1000+ 任务与自建自动化流水线。',
    downloads: 4_520_000,
    gameVersions: ['1.18.2'],
    loaders: ['forge'],
    version: '1.4.1',
    updatedAt: NOW - DAY * 23,
  },
];

/* ---------- 工具函数 ---------- */

const TAB_IDS: string[] = TABS.map((t) => t.id);

function isResourceTabId(value?: string): value is ResourceKind {
  return value !== undefined && TAB_IDS.includes(value);
}

function normalizeTab(value?: string): ResourceKind {
  return isResourceTabId(value) ? value : 'mod';
}

/** hash 里第二段会被解析成 instanceId，这里把它当作 fallback 的 tab（刷新 / 深链时有效） */
function resolveRouteTab(route: Route): ResourceKind | undefined {
  if (route.page !== 'resources') return undefined;
  const tabSegment = route.tab;
  const instanceSegment = route.instanceId;
  if (isResourceTabId(tabSegment)) return tabSegment;
  if (isResourceTabId(instanceSegment)) return instanceSegment;
  return undefined;
}

function mergeWithExtras(items: ResourceItem[], extra: ResourceItem[]): ResourceItem[] {
  const seen = new Set(items.map((item) => item.id));
  const merged = [...items, ...extra.filter((item) => !seen.has(item.id))];
  return merged.map((item, index) => ({
    ...item,
    updatedAt: item.updatedAt ?? NOW - DAY * (index + 1) * 1.5,
  }));
}

function decoratePacks(list: ModpackResult[]): PackEntry[] {
  return list.map((pack, index) => ({ ...pack, updatedAt: NOW - DAY * (index + 1) * 2 }));
}

function sortResources(items: ResourceItem[], mode: SortMode): ResourceItem[] {
  const list = [...items];
  if (mode === 'downloads') {
    list.sort((a, b) => (b.downloads ?? 0) - (a.downloads ?? 0));
  } else {
    list.sort((a, b) => (b.updatedAt ?? 0) - (a.updatedAt ?? 0));
  }
  return list;
}

function sortPacks(items: PackEntry[], mode: SortMode): PackEntry[] {
  const list = [...items];
  if (mode === 'downloads') {
    list.sort((a, b) => (b.downloads ?? 0) - (a.downloads ?? 0));
  } else {
    list.sort((a, b) => b.updatedAt - a.updatedAt);
  }
  return list;
}

function sourceUrl(item: ResourceItem): string {
  if (item.source === 'curseforge') {
    return `https://www.curseforge.com/minecraft/${CURSEFORGE_PATH[item.kind]}/${item.slug}`;
  }
  if (item.source === 'local') return '';
  return `https://modrinth.com/${item.kind === 'world' ? 'datapack' : item.kind}/${item.slug}`;
}

function shortName(name: string, max = 12): string {
  return name.length > max ? `${name.slice(0, max)}…` : name;
}

function taskLabel(status: TaskProgress['status']): string {
  if (status === 'done') return '任务完成';
  if (status === 'failed') return '任务失败';
  if (status === 'paused') return '任务已暂停';
  return '正在下载';
}

/* ============================================================
   页面
   ============================================================ */

export function ResourcesPage({ tab }: { tab?: string }) {
  const { instances, activeInstance, setInstances } = useApp();
  const { navigate, route } = useRouter();
  const { showDeps } = useDialogs();
  const toast = useToast();

  /* ---------- 标签页：prop / hash 同步 ---------- */
  // 路由把 tab 写在 hash 的第二段，刷新后会被解析成 instanceId，这里一并兼容。
  const routeTab = resolveRouteTab(route);
  const syncedTab = isResourceTabId(tab) ? tab : routeTab;

  const [activeTab, setActiveTab] = useState<ResourceKind>(() => normalizeTab(tab ?? routeTab));

  useEffect(() => {
    if (syncedTab) setActiveTab(syncedTab);
  }, [syncedTab]);

  const changeTab = (id: string) => {
    const next = normalizeTab(id);
    setActiveTab(next);
    navigate('resources', { tab: next });
  };

  /* ---------- 资源数据 ---------- */
  const [loaded, setLoaded] = useState<Partial<Record<ResourceKind, ResourceItem[]>>>({});
  const [packList, setPackList] = useState<PackEntry[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [reloadKey, setReloadKey] = useState(0);

  useEffect(() => {
    let alive = true;
    setLoading(true);

    const resourceTabs: ResourceTab[] = ['mod', 'resourcepack', 'shader', 'world'];
    const resourcesPromise = Promise.all(
      resourceTabs.map((kind) =>
        api.resources.search({ kind, q: '' }).catch(() => ({ items: [] as ResourceItem[], total: 0 }))
      )
    ).then((responses) => {
      if (!alive) return;
      const next: Partial<Record<ResourceKind, ResourceItem[]>> = {};
      resourceTabs.forEach((kind, index) => {
        next[kind] = mergeWithExtras(responses[index].items, EXTRA_RESOURCES[kind]);
      });
      setLoaded(next);
    });

    const packsPromise = api.modpacks
      .search('')
      .then((list) => {
        if (!alive) return;
        setPackList([...decoratePacks(list), ...EXTRA_MODPACKS]);
      })
      .catch(() => {
        if (!alive) return;
        setPackList([...EXTRA_MODPACKS]);
      });

    void Promise.all([resourcesPromise, packsPromise]).finally(() => {
      if (alive) setLoading(false);
    });

    return () => {
      alive = false;
    };
  }, [reloadKey]);

  /* ---------- 工具条筛选状态 ---------- */
  const [query, setQuery] = useState('');
  const [appliedQuery, setAppliedQuery] = useState('');
  const [gameVersion, setGameVersion] = useState('all');
  const [loaders, setLoaders] = useState<string[]>([]);
  const [source, setSource] = useState<SourceFilter>('all');
  const [sort, setSort] = useState<SortMode>('downloads');

  /* ---------- 安装目标与已安装记录 ---------- */
  const [targetId, setTargetId] = useState(() => activeInstance?.id ?? instances[0]?.id ?? '');
  const [library, setLibrary] = useState<Record<string, string[]>>(() =>
    activeInstance ? { [activeInstance.id]: [...DEMO_INSTALLED] } : {}
  );
  const [busyIds, setBusyIds] = useState<string[]>([]);

  const targetInstance = useMemo(
    () => instances.find((inst) => inst.id === targetId) ?? activeInstance,
    [instances, targetId, activeInstance]
  );
  const instanceName = targetInstance?.name ?? '未选择实例';
  const installedIds = useMemo(() => new Set(library[targetId] ?? []), [library, targetId]);

  /* ---------- 详情弹窗 ---------- */
  const [detail, setDetail] = useState<ResourceItem | null>(null);
  const [detailPack, setDetailPack] = useState<PackEntry | null>(null);

  /* ---------- 任务进度（页面顶部任务条 + 整合包卡片进度） ---------- */
  const [task, setTask] = useState<TaskProgress | null>(null);
  const [packBusy, setPackBusy] = useState<{ id: string; mode: PackMode } | null>(null);
  const [packProgress, setPackProgress] = useState<Record<string, number>>({});
  const activePackRef = useRef<{ id: string; name: string } | null>(null);
  const timersRef = useRef<number[]>([]);

  useEffect(() => {
    let alive = true;
    void api.tasks
      .list()
      .then((list) => {
        if (!alive) return;
        const running = list.find((item) => item.status === 'running' || item.status === 'queued');
        if (running) setTask(running);
      })
      .catch(() => {
        /* 预览环境没有历史任务时忽略 */
      });

    const off = api.tasks.onUpdate((next) => {
      const activePack = activePackRef.current;
      if (activePack && next.title.includes(activePack.name)) {
        const packId = activePack.id;
        setPackProgress((prev) => ({ ...prev, [packId]: Math.max(prev[packId] ?? 0, next.percent) }));
      }
      setTask(next);
    });

    return () => {
      alive = false;
      off();
    };
  }, []);

  // 任务结束后短暂停留再隐藏
  useEffect(() => {
    if (!task || task.status === 'running' || task.status === 'queued' || task.status === 'paused') return;
    const timer = window.setTimeout(() => setTask(null), 2600);
    return () => window.clearTimeout(timer);
  }, [task]);

  useEffect(
    () => () => {
      timersRef.current.forEach((timer) => window.clearTimeout(timer));
    },
    []
  );

  /* ---------- 计数与过滤 ---------- */
  const counts = useMemo<Record<ResourceKind, number>>(
    () => ({
      mod: loaded.mod?.length ?? 0,
      resourcepack: loaded.resourcepack?.length ?? 0,
      shader: loaded.shader?.length ?? 0,
      world: loaded.world?.length ?? 0,
      modpack: packList?.length ?? 0,
    }),
    [loaded, packList]
  );

  const results = useMemo<ResourceItem[]>(() => {
    if (activeTab === 'modpack') return [];
    const base = loaded[activeTab] ?? [];
    const term = appliedQuery.trim().toLowerCase();
    const loaderFilter = activeTab === 'mod' ? loaders : [];
    const filtered = base.filter((item) => {
      if (source !== 'all' && item.source !== source) return false;
      if (gameVersion !== 'all' && !(item.gameVersions ?? []).includes(gameVersion)) return false;
      if (loaderFilter.length > 0 && !(item.loaders ?? []).some((loader) => loaderFilter.includes(loader))) return false;
      if (!term) return true;
      const haystack = [item.name, item.description, item.author ?? '', ...(item.categories ?? [])]
        .join(' ')
        .toLowerCase();
      return haystack.includes(term);
    });
    return sortResources(filtered, sort);
  }, [activeTab, loaded, appliedQuery, source, gameVersion, loaders, sort]);

  const packs = useMemo<PackEntry[]>(() => {
    const base = packList ?? [];
    const term = appliedQuery.trim().toLowerCase();
    const filtered = base.filter((pack) => {
      if (source !== 'all' && pack.source !== source) return false;
      if (gameVersion !== 'all' && !pack.gameVersions.includes(gameVersion)) return false;
      if (loaders.length > 0 && !pack.loaders.some((loader) => loaders.includes(loader))) return false;
      if (!term) return true;
      return `${pack.name} ${pack.description}`.toLowerCase().includes(term);
    });
    return sortPacks(filtered, sort);
  }, [packList, appliedQuery, source, gameVersion, loaders, sort]);

  const hasFilters = appliedQuery !== '' || gameVersion !== 'all' || loaders.length > 0 || source !== 'all';

  const clearFilters = () => {
    setQuery('');
    setAppliedQuery('');
    setGameVersion('all');
    setLoaders([]);
    setSource('all');
  };

  const toggleLoader = (id: string) => {
    setLoaders((prev) => (prev.includes(id) ? prev.filter((loader) => loader !== id) : [...prev, id]));
  };

  /* ---------- 安装（资源） ---------- */
  const markBusy = useCallback((id: string, busy: boolean) => {
    setBusyIds((prev) => {
      if (busy) return prev.includes(id) ? prev : [...prev, id];
      return prev.filter((itemId) => itemId !== id);
    });
  }, []);

  const installTo = useCallback(
    async (item: ResourceItem, instanceId: string, extraInstalled: string[] = []) => {
      markBusy(item.id, true);
      try {
        const result = await api.resources.install({ id: item.id, kind: item.kind, instanceId, source: item.source });
        if (!result.ok) throw new Error('install failed');
        setLibrary((prev) => {
          const current = prev[instanceId] ?? [];
          const nextIds = Array.from(new Set([...current, item.id, ...extraInstalled]));
          return nextIds.length === current.length ? prev : { ...prev, [instanceId]: nextIds };
        });
        if (extraInstalled.length > 0) {
          toast.push(`已安装「${item.name}」并补齐 ${extraInstalled.length} 个前置`, 'ok');
        } else {
          toast.push(`已安装「${item.name}」到 ${instanceName}`, 'ok');
        }
      } catch {
        toast.push(`「${item.name}」安装失败，请检查网络后重试`, 'error');
      } finally {
        markBusy(item.id, false);
      }
    },
    [instanceName, toast, markBusy]
  );

  const requestInstall = useCallback(
    async (item: ResourceItem) => {
      const instance = targetInstance;
      if (!instance) {
        toast.push('还没有可用的实例，请先创建一个游戏实例', 'error');
        return;
      }
      const instanceId = instance.id;
      // 页面内补充的演示资源没有远端依赖信息，直接安装，避免向接口请求不存在的 id。
      if (item.id.startsWith('res-')) {
        await installTo(item, instanceId);
        return;
      }
      markBusy(item.id, true);
      try {
        const { missing } = await api.resources.checkDependencies({
          id: item.id,
          kind: item.kind,
          instanceId,
          source: item.source,
        });
        if (missing.length > 0) {
          markBusy(item.id, false);
          showDeps({
            itemName: item.name,
            missing,
            onInstall: () => {
              void installTo(
                item,
                instanceId,
                missing.map((dep) => dep.id)
              );
            },
          });
          return;
        }
      } catch {
        markBusy(item.id, false);
        toast.push(`无法解析「${item.name}」的前置依赖，请稍后重试`, 'error');
        return;
      }
      await installTo(item, instanceId);
    },
    [targetInstance, toast, showDeps, installTo, markBusy]
  );

  /* ---------- 安装（整合包） ---------- */
  const installPack = useCallback(
    async (pack: PackEntry, mode: PackMode) => {
      if (packBusy) return;
      setPackBusy({ id: pack.id, mode });
      setPackProgress((prev) => ({ ...prev, [pack.id]: 2 }));
      activePackRef.current = { id: pack.id, name: pack.name };

      try {
        const result = await api.modpacks.install({ id: pack.id, source: pack.source, name: pack.name, mode });
        if (!result.ok) throw new Error('install failed');
        setPackProgress((prev) => ({ ...prev, [pack.id]: 100 }));

        if (mode === 'instance') {
          toast.push(`已创建实例「${pack.name}」`, 'ok');
          try {
            const bootstrap = await api.bootstrap();
            setInstances(bootstrap.instances);
          } catch {
            /* 刷新实例列表失败不影响安装结果 */
          }
        } else if (mode === 'server') {
          toast.push(`「${pack.name}」服务端已部署，可在设置中启动`, 'info');
        } else {
          toast.push(`已另存整合包文件：${pack.name}`, 'ok');
        }
        setDetailPack(null);
      } catch {
        toast.push(`「${pack.name}」安装失败，请稍后重试`, 'error');
      } finally {
        activePackRef.current = null;
        setPackBusy(null);
        const packId = pack.id;
        timersRef.current.push(
          window.setTimeout(() => {
            setPackProgress((prev) => {
              const next = { ...prev };
              delete next[packId];
              return next;
            });
          }, 1200)
        );
      }
    },
    [packBusy, toast, setInstances]
  );

  /* ---------- 渲染 ---------- */
  const detailSource = detail ? sourceUrl(detail) : '';
  const shortInstanceName = shortName(instanceName, 16);
  const packModalMode: PackMode | null =
    detailPack !== null && packBusy !== null && packBusy.id === detailPack.id ? packBusy.mode : null;
  const packModalPercent = detailPack !== null && packModalMode !== null ? packProgress[detailPack.id] : undefined;

  return (
    <div className="page page-enter res-page">
      <PageHead
        eyebrow="RESOURCES"
        title="资源中心"
        desc="来自 Modrinth 与 CurseForge，安装到指定实例"
        actions={
          <div className="res-tools">
            <label className="res-target">
              <span className="res-target__label">安装到</span>
              <select
                className="res-target__select"
                value={targetInstance?.id ?? ''}
                title={instanceName}
                onChange={(event) => setTargetId(event.target.value)}
              >
                {instances.length === 0 && <option value="">没有可用的实例</option>}
                {instances.map((inst) => (
                  <option key={inst.id} value={inst.id}>
                    {inst.name}
                  </option>
                ))}
              </select>
            </label>
            <Segmented items={SOURCE_ITEMS} value={source} onChange={(id) => setSource(id as SourceFilter)} solid />
          </div>
        }
      />

      {!targetInstance && (
        <Notice tone="warn">还没有可用的游戏实例，请先在「实例」页创建一个，再回来安装资源。</Notice>
      )}

      {task && (
        <div className="res-task">
          <span className="res-task__icon">
            <Icon as={DownloadCloud} size={16} />
          </span>
          <div className="grow">
            <div className="res-task__row">
              <span className="res-task__title truncate">
                {taskLabel(task.status)} · {task.title}
              </span>
              <span className="mono res-task__pct">{Math.round(task.percent)}%</span>
            </div>
            <div className="res-task__bar">
              <Progress value={task.percent} indeterminate={task.status === 'running' && task.percent < 3} />
            </div>
            {(task.subtitle || task.speed) && (
              <div className="res-task__meta">
                <span className="truncate">{task.subtitle ?? ''}</span>
                {task.speed ? <span className="mono">{formatSpeed(task.speed)}</span> : null}
              </div>
            )}
          </div>
          <IconButton icon={<X size={14} />} label="隐藏任务条" onClick={() => setTask(null)} />
        </div>
      )}

      <div className="res-toolbar">
        <SearchInput
          value={query}
          onChange={(value) => {
            setQuery(value);
            if (!value.trim()) setAppliedQuery('');
          }}
          onEnter={() => setAppliedQuery(query.trim())}
          placeholder={`搜索${TAB_LABEL[activeTab]}的名称、作者或描述，回车确认`}
          style={{ flex: '1 1 240px', minWidth: 220 }}
        />

        <div className="res-filter">
          <span className="res-filter__label">版本</span>
          <select className="select res-select" value={gameVersion} onChange={(event) => setGameVersion(event.target.value)}>
            <option value="all">全部版本</option>
            {GAME_VERSIONS.map((version) => (
              <option key={version} value={version}>
                {version}
              </option>
            ))}
          </select>
        </div>

        {(activeTab === 'mod' || activeTab === 'modpack') && (
          <div className="res-chips">
            <span className="res-filter__label">加载器</span>
            {LOADERS.map((loader) => (
              <button
                key={loader.id}
                type="button"
                className="res-chip"
                data-active={loaders.includes(loader.id)}
                onClick={() => toggleLoader(loader.id)}
              >
                {loader.label}
              </button>
            ))}
          </div>
        )}

        <div className="res-sort">
          <span className="res-filter__label">排序</span>
          <Segmented items={SORT_ITEMS} value={sort} onChange={(id) => setSort(id as SortMode)} />
        </div>

        <IconButton
          icon={<RefreshCw size={15} className={loading ? 'res-spin' : undefined} />}
          label="刷新资源索引"
          disabled={loading}
          onClick={() => setReloadKey((key) => key + 1)}
        />
      </div>

      <div className="res-head">
        <div className="res-head__left">
          <span className="res-head__title">{TAB_LABEL[activeTab]}</span>
          <span className="res-head__count">
            共 <b>{activeTab === 'modpack' ? packs.length : results.length}</b> 个结果
            {appliedQuery ? ` · 关键词「${appliedQuery}」` : ''}
          </span>
          {source !== 'all' && <Badge tone="purple">{SOURCE_LABEL[source]}</Badge>}
          {gameVersion !== 'all' && <Badge tone="outline">{gameVersion}</Badge>}
          {loaders.map((loader) => (
            <Badge key={loader} tone="blue">
              {loaderLabel[loader] ?? loader}
            </Badge>
          ))}
        </div>
        <div className="res-head__right">
          {hasFilters && (
            <Button variant="ghost" size="sm" onClick={clearFilters}>
              清除筛选
            </Button>
          )}
          <span className="dim res-head__hint">
            {loading ? '正在同步资源索引…' : activeTab === 'modpack' ? '整合包会创建独立实例' : `安装目标：${instanceName}`}
          </span>
        </div>
      </div>

      {loading ? (
        activeTab === 'modpack' ? (
          <div className="res-packs">
            {[0, 1, 2].map((index) => (
              <Card key={index} className="res-pack res-card--skeleton">
                <span className="skeleton res-pack__cover" />
                <div className="res-pack__body">
                  <span className="skeleton" style={{ height: 14, width: '34%' }} />
                  <span className="skeleton" style={{ height: 10, width: '82%' }} />
                  <span className="skeleton" style={{ height: 10, width: '56%' }} />
                  <span className="skeleton" style={{ height: 18, width: 240, marginTop: 4 }} />
                </div>
                <div className="res-pack__actions">
                  <span className="skeleton" style={{ height: 30, width: '100%' }} />
                  <span className="skeleton" style={{ height: 30, width: '100%' }} />
                  <span className="skeleton" style={{ height: 30, width: '100%' }} />
                </div>
              </Card>
            ))}
          </div>
        ) : (
          <div className="res-grid">
            {[0, 1, 2, 3, 4, 5].map((index) => (
              <Card key={index} className="res-card res-card--skeleton">
                <div className="res-card__head">
                  <span className="skeleton res-card__icon" />
                  <div className="grow" style={{ display: 'flex', flexDirection: 'column', gap: 7 }}>
                    <span className="skeleton" style={{ height: 12, width: '46%' }} />
                    <span className="skeleton" style={{ height: 10, width: '30%' }} />
                  </div>
                </div>
                <span className="skeleton" style={{ height: 10, width: '100%' }} />
                <span className="skeleton" style={{ height: 10, width: '72%' }} />
                <div className="res-card__foot">
                  <span className="skeleton" style={{ height: 18, width: 140 }} />
                  <span className="skeleton" style={{ height: 30, width: 86 }} />
                </div>
              </Card>
            ))}
          </div>
        )
      ) : activeTab === 'modpack' ? (
        packs.length > 0 ? (
          <div className="res-packs">
            {packs.map((pack) => {
              const packPercent = packProgress[pack.id];
              const packMode: PackMode | null = packBusy !== null && packBusy.id === pack.id ? packBusy.mode : null;
              return (
                <Card key={pack.id} hover className="res-pack" onClick={() => setDetailPack(pack)}>
                  <div className="res-pack__cover">
                    {pack.icon ? (
                      <img src={pack.icon} alt="" draggable={false} />
                    ) : (
                      <Icon as={Boxes} size={30} />
                    )}
                  </div>

                  <div className="res-pack__body">
                    <div className="res-pack__title">
                      <span className="res-pack__name truncate">{pack.name}</span>
                      <Badge tone={pack.source === 'modrinth' ? 'green' : 'accent'}>
                        {SOURCE_LABEL[pack.source]}
                      </Badge>
                    </div>
                    <p className="res-pack__desc">{pack.description}</p>
                    <div className="res-pack__meta">
                      <Badge tone="outline">{pack.version ?? pack.gameVersions[0] ?? '26.2'}</Badge>
                      <Badge tone="blue">{pack.gameVersions.join(' / ')}</Badge>
                      <Badge tone="purple">{pack.loaders.map((loader) => loaderLabel[loader] ?? loader).join(' / ')}</Badge>
                      <Badge tone="outline">
                        <Icon as={Download} size={11} />
                        {formatCount(pack.downloads)}
                      </Badge>
                      <span className="dim res-pack__updated">{formatRelative(pack.updatedAt)}更新</span>
                    </div>
                    {(packMode !== null || packPercent !== undefined) && (
                      <div className="res-pack__progress">
                        <div className="res-pack__progress-row">
                          <span>{packMode ? PACK_MODE_LABEL[packMode] : '整合包已就绪'}</span>
                          <span className="mono">{Math.round(packPercent ?? 0)}%</span>
                        </div>
                        <Progress
                          value={packPercent ?? 0}
                          indeterminate={packMode !== null && (packPercent ?? 0) < 5}
                        />
                      </div>
                    )}
                  </div>

                  <div className="res-pack__actions" onClick={(event) => event.stopPropagation()}>
                    <Button
                      variant="primary"
                      size="sm"
                      icon={<Play size={13} />}
                      disabled={packBusy !== null}
                      onClick={() => void installPack(pack, 'instance')}
                    >
                      {packMode === 'instance' ? '安装中…' : '安装为新游戏'}
                    </Button>
                    <Button
                      variant="secondary"
                      size="sm"
                      icon={<Server size={13} />}
                      disabled={packBusy !== null}
                      onClick={() => void installPack(pack, 'server')}
                    >
                      {packMode === 'server' ? '部署中…' : '安装为服务端'}
                    </Button>
                    <Button
                      variant="ghost"
                      size="sm"
                      icon={<Save size={13} />}
                      disabled={packBusy !== null}
                      onClick={() => void installPack(pack, 'save')}
                    >
                      {packMode === 'save' ? '导出中…' : '另存为'}
                    </Button>
                  </div>
                </Card>
              );
            })}
          </div>
        ) : (
          <EmptyState
            icon={<SearchX size={22} />}
            title="没有匹配的整合包"
            desc="换个关键词，或清除版本与加载器筛选后再试。"
            action={
              <Button variant="secondary" size="sm" onClick={clearFilters}>
                清除搜索与筛选
              </Button>
            }
          />
        )
      ) : results.length > 0 ? (
        <div className="res-grid">
          {results.map((item) => {
            const itemInstalled = installedIds.has(item.id);
            const installing = busyIds.includes(item.id);
            return (
              <Card key={item.id} hover className="res-card" onClick={() => setDetail(item)}>
                <div className="res-card__head">
                  {item.icon ? (
                    <div className="res-card__icon">
                      <img src={item.icon} alt="" draggable={false} />
                    </div>
                  ) : (
                    <div className="res-card__icon res-card__icon--fallback" data-kind={item.kind}>
                      <Icon as={KIND_ICON[item.kind]} size={20} />
                    </div>
                  )}
                  <div className="grow" style={{ minWidth: 0 }}>
                    <div className="res-card__title">
                      <span className="res-card__name truncate">{item.name}</span>
                      {itemInstalled && (
                        <Badge tone="green" dot>
                          已安装
                        </Badge>
                      )}
                    </div>
                    <div className="res-card__by truncate">
                      <span>{item.author ?? '未知作者'}</span>
                      <span className="dim">·</span>
                      <span className="dim">{SOURCE_LABEL[item.source]}</span>
                      {item.size ? (
                        <>
                          <span className="dim">·</span>
                          <span className="dim">{formatBytes(item.size)}</span>
                        </>
                      ) : null}
                    </div>
                  </div>
                </div>

                <p className="res-card__desc">{item.description}</p>

                <div className="res-card__foot">
                  <div className="res-badges">
                    <Badge tone="outline">
                      <Icon as={Download} size={11} />
                      {formatCount(item.downloads)}
                    </Badge>
                    {(item.categories ?? []).slice(0, 1).map((category) => (
                      <Badge key={category}>{category}</Badge>
                    ))}
                    {item.loaders && item.loaders.length > 0 ? (
                      <Badge tone="blue">
                        {item.loaders
                          .slice(0, 2)
                          .map((loader) => loaderLabel[loader] ?? loader)
                          .join(' / ')}
                      </Badge>
                    ) : item.gameVersions && item.gameVersions.length > 0 ? (
                      <Badge tone="blue">{item.gameVersions.slice(0, 2).join(' / ')}</Badge>
                    ) : null}
                  </div>
                  <Button
                    variant={itemInstalled ? 'secondary' : 'soft'}
                    size="sm"
                    className="res-card__install"
                    disabled={installing}
                    icon={installing ? <RefreshCw size={12} className="res-spin" /> : <Download size={12} />}
                    onClick={(event) => {
                      event.stopPropagation();
                      void requestInstall(item);
                    }}
                  >
                    {installing ? '安装中…' : itemInstalled ? '重新安装' : '安装'}
                  </Button>
                </div>
              </Card>
            );
          })}
        </div>
      ) : (
        <EmptyState
          icon={<SearchX size={22} />}
          title="没有找到匹配的资源"
          desc={
            appliedQuery
              ? `没有与「${appliedQuery}」匹配的${TAB_LABEL[activeTab]}，试试更短的关键词或切换分类。`
              : '当前筛选条件下没有资源，清除筛选后再看看。'
          }
          action={
            <Button variant="secondary" size="sm" onClick={clearFilters}>
              清除搜索与筛选
            </Button>
          }
        />
      )}

      {/* 资源详情 */}
      <Modal
        open={detail !== null}
        onClose={() => setDetail(null)}
        width={640}
        title={detail ? `${TAB_LABEL[detail.kind]}详情` : '资源详情'}
        footer={
          detail ? (
            <>
              <Button variant="ghost" onClick={() => setDetail(null)}>
                关闭
              </Button>
              <Button
                variant="secondary"
                icon={<ExternalLink size={14} />}
                disabled={detailSource === ''}
                onClick={() => {
                  if (detailSource) void api.shell.openExternal(detailSource);
                }}
              >
                查看来源页
              </Button>
              <Button
                variant="primary"
                icon={busyIds.includes(detail.id) ? <RefreshCw size={14} className="res-spin" /> : <Download size={14} />}
                disabled={busyIds.includes(detail.id)}
                onClick={() => void requestInstall(detail)}
              >
                {busyIds.includes(detail.id) ? '安装中…' : `安装到 ${shortInstanceName}`}
              </Button>
            </>
          ) : undefined
        }
      >
        {detail && (
          <div className="res-detail">
            <div className="res-modal__top">
              {detail.icon ? (
                <div className="res-modal__icon">
                  <img src={detail.icon} alt="" draggable={false} />
                </div>
              ) : (
                <div className="res-modal__icon res-modal__icon--fallback" data-kind={detail.kind}>
                  <Icon as={KIND_ICON[detail.kind]} size={28} />
                </div>
              )}
              <div className="grow" style={{ minWidth: 0 }}>
                <div className="res-modal__name">{detail.name}</div>
                <div className="res-modal__sub">
                  <span>{detail.author ?? '未知作者'}</span>
                  <span className="dim">·</span>
                  <span>{SOURCE_LABEL[detail.source]}</span>
                  {installedIds.has(detail.id) && (
                    <Badge tone="green" dot>
                      已安装
                    </Badge>
                  )}
                </div>
                <div className="res-modal__badges">
                  <Badge tone="accent">
                    <Icon as={Download} size={11} />
                    {formatCount(detail.downloads)} 次下载
                  </Badge>
                  {detail.updatedAt ? (
                    <Badge tone="outline">
                      <Icon as={Clock} size={11} />
                      {formatRelative(detail.updatedAt)}更新
                    </Badge>
                  ) : null}
                </div>
              </div>
            </div>

            <p className="res-modal__desc">{detail.description}</p>

            <div className="res-modal__section">
              <div className="res-modal__label">支持版本</div>
              <div className="res-tags">
                {(detail.gameVersions ?? []).map((version) => (
                  <span key={version} className="res-tag">
                    {version}
                  </span>
                ))}
                {(detail.gameVersions ?? []).length === 0 && <span className="res-tag">26.2</span>}
              </div>
            </div>

            <div className="res-modal__section">
              <div className="res-modal__label">分类</div>
              <div className="res-tags">
                {(detail.categories ?? []).length > 0 ? (
                  (detail.categories ?? []).map((category) => (
                    <span key={category} className="res-tag">
                      {category}
                    </span>
                  ))
                ) : (
                  <span className="res-tag">综合</span>
                )}
              </div>
            </div>

            {detail.dependencies && detail.dependencies.length > 0 && (
              <div className="res-modal__section">
                <div className="res-modal__label">前置依赖</div>
                <div className="res-deps">
                  {detail.dependencies.map((dep) => {
                    const depInstalled = dep.installed === true || installedIds.has(dep.id);
                    return (
                      <div key={dep.id} className="res-dep">
                        <Icon as={Puzzle} size={14} />
                        <span className="grow">
                          需要 {dep.name}
                          {dep.version ? <span className="res-dep__ver">{dep.version}</span> : null}
                        </span>
                        <Badge tone={depInstalled ? 'green' : 'red'} dot>
                          {depInstalled ? '已安装' : '缺失'}
                        </Badge>
                      </div>
                    );
                  })}
                </div>
              </div>
            )}

            {detail.loaders && detail.loaders.length > 0 && (
              <div className="res-modal__section">
                <div className="res-modal__label">加载器</div>
                <div className="res-tags">
                  {detail.loaders.map((loader) => (
                    <span key={loader} className="res-tag">
                      {loaderLabel[loader] ?? loader}
                    </span>
                  ))}
                </div>
              </div>
            )}
          </div>
        )}
      </Modal>

      {/* 整合包详情 */}
      <Modal
        open={detailPack !== null}
        onClose={() => setDetailPack(null)}
        width={660}
        title="整合包详情"
        footer={
          detailPack ? (
            <>
              <Button variant="ghost" onClick={() => setDetailPack(null)}>
                关闭
              </Button>
              <Button
                variant="secondary"
                icon={<Save size={14} />}
                disabled={packBusy !== null}
                onClick={() => void installPack(detailPack, 'save')}
              >
                另存为
              </Button>
              <Button
                variant="secondary"
                icon={<Server size={14} />}
                disabled={packBusy !== null}
                onClick={() => void installPack(detailPack, 'server')}
              >
                安装为服务端
              </Button>
              <Button
                variant="primary"
                icon={<Play size={14} />}
                disabled={packBusy !== null}
                onClick={() => void installPack(detailPack, 'instance')}
              >
                安装为新游戏
              </Button>
            </>
          ) : undefined
        }
      >
        {detailPack && (
          <div className="res-detail">
            <div className="res-modal__top">
              <div className="res-modal__icon res-modal__icon--pack">
                {detailPack.icon ? (
                  <img src={detailPack.icon} alt="" draggable={false} />
                ) : (
                  <Icon as={Boxes} size={28} />
                )}
              </div>
              <div className="grow" style={{ minWidth: 0 }}>
                <div className="res-modal__name">{detailPack.name}</div>
                <div className="res-modal__badges">
                  <Badge tone={detailPack.source === 'modrinth' ? 'green' : 'accent'}>
                    {SOURCE_LABEL[detailPack.source]}
                  </Badge>
                  <Badge tone="outline">{detailPack.version ?? detailPack.gameVersions[0] ?? '26.2'}</Badge>
                  <Badge tone="outline">
                    <Icon as={Download} size={11} />
                    {formatCount(detailPack.downloads)} 次下载
                  </Badge>
                  <Badge tone="outline">
                    <Icon as={Clock} size={11} />
                    {formatRelative(detailPack.updatedAt)}更新
                  </Badge>
                </div>
              </div>
            </div>

            <p className="res-modal__desc">{detailPack.description}</p>

            {packModalMode !== null && (
              <div className="res-pack__progress res-pack__progress--modal">
                <div className="res-pack__progress-row">
                  <span>{PACK_MODE_LABEL[packModalMode]}</span>
                  <span className="mono">{Math.round(packModalPercent ?? 0)}%</span>
                </div>
                <Progress
                  value={packModalPercent ?? 0}
                  indeterminate={packModalMode !== null && (packModalPercent ?? 0) < 5}
                />
              </div>
            )}

            <div className="res-modal__section">
              <div className="res-modal__label">支持版本</div>
              <div className="res-tags">
                {detailPack.gameVersions.map((version) => (
                  <span key={version} className="res-tag">
                    {version}
                  </span>
                ))}
              </div>
            </div>

            <div className="res-modal__section">
              <div className="res-modal__label">加载器</div>
              <div className="res-tags">
                {detailPack.loaders.map((loader) => (
                  <span key={loader} className="res-tag">
                    {loaderLabel[loader] ?? loader}
                  </span>
                ))}
              </div>
            </div>

            <Notice tone="info">
              「安装为新游戏」会在实例列表里创建独立实例；「安装为服务端」会部署服务端并可在设置中启动；「另存为」只导出整合包文件，不改动现有实例。
            </Notice>
          </div>
        )}
      </Modal>
    </div>
  );
}
