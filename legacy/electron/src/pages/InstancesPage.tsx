import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  Archive,
  Camera,
  ChevronDown,
  Copy,
  FolderOpen,
  Image as ImageIcon,
  Layers,
  MoreHorizontal,
  Package,
  Play,
  Plus,
  RefreshCw,
  Search,
  Settings2,
  Sparkles,
  Trash2,
  Upload,
  Wrench,
} from 'lucide-react';
import {
  Badge,
  Button,
  Card,
  EmptyState,
  Field,
  Icon,
  IconButton,
  Modal,
  PageHead,
  Progress,
  SearchInput,
  Segmented,
  Slider,
  Tabs,
  Tile,
  Toggle,
  api,
  useToast,
} from '../components/ui';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import { useDialogs } from '../components/dialogs';
import { formatBytes, formatPlayTime, formatRelative, loaderLabel } from '../shared/format';
import type { BackupItem, Instance, LoaderType, ResourceItem, SaveWorld } from '../shared/types';
import './instances.css';

const LOADERS: LoaderType[] = ['vanilla', 'fabric', 'forge', 'neoforge', 'quilt', 'optifine'];
const COVERS = ['/covers/bettermc.svg', '/covers/atm10.svg', '/covers/fabulously.svg', '/covers/vanilla.svg', '/covers/diamond.svg', '/covers/rlcraft.svg'];

/** 截图条目：主进程 browse 会额外返回本地绝对路径 */
type ScreenshotEntry = { id: string; name: string; path?: string };

/** 本地绝对路径 → lcl-file:/// URL（该协议由主进程注册） */
function fileUrl(filePath: string): string {
  const normalized = filePath.replace(/\\/g, '/');
  const encoded = normalized
    .split('/')
    .map((seg) => (/^[A-Za-z]:$/.test(seg) ? seg : encodeURIComponent(seg)))
    .join('/');
  return `lcl-file:///${encoded}`;
}

type DetailTab = 'overview' | 'mods' | 'resourcepacks' | 'shaders' | 'saves' | 'backups' | 'screenshots';

const DETAIL_TABS: { id: DetailTab; label: string }[] = [
  { id: 'overview', label: '概述' },
  { id: 'mods', label: '模组' },
  { id: 'resourcepacks', label: '资源包' },
  { id: 'shaders', label: '光影' },
  { id: 'saves', label: '存档' },
  { id: 'backups', label: '备份' },
  { id: 'screenshots', label: '截图' },
];

export function InstancesPage({ instanceId, tab }: { instanceId?: string; tab?: string }) {
  const { instances, activeInstanceId, setActiveInstance, setInstances, patchInstance } = useApp();
  const { navigate } = useRouter();
  const { launch, showCrash, confirm } = useDialogs();
  const toast = useToast();

  const [selectedId, setSelectedId] = useState(instanceId ?? activeInstanceId ?? instances[0]?.id);
  const initialTab = (DETAIL_TABS.find((t) => t.id === tab)?.id ?? 'overview') as DetailTab;
  const [detailTab, setDetailTab] = useState<DetailTab>(initialTab);
  const [query, setQuery] = useState('');
  const initialFilter = tab === 'favorite' || tab === 'broken' ? tab : 'all';
  const [filter, setFilter] = useState<'all' | 'favorite' | 'broken'>(initialFilter);
  const [createOpen, setCreateOpen] = useState(tab === 'create');
  const [menuOpen, setMenuOpen] = useState(false);

  const selected = instances.find((i) => i.id === selectedId) ?? instances[0];

  useEffect(() => {
    if (instanceId) setSelectedId(instanceId);
  }, [instanceId]);

  useEffect(() => {
    if (tab === 'create') setCreateOpen(true);
    if (tab === 'favorite' || tab === 'broken' || tab === 'all') setFilter(tab);
  }, [tab]);

  useEffect(() => {
    if (!selectedId && instances[0]) setSelectedId(instances[0].id);
  }, [instances, selectedId]);

  const list = useMemo(() => {
    const q = query.trim().toLowerCase();
    return instances.filter((i) => {
      if (filter === 'favorite' && !i.favorite) return false;
      if (filter === 'broken' && i.status === 'ready') return false;
      if (!q) return true;
      return i.name.toLowerCase().includes(q) || i.version.includes(q) || i.loader.includes(q);
    });
  }, [instances, query, filter]);

  const totalMinutes = instances.reduce((s, i) => s + i.playTime, 0);

  const removeInstance = async () => {
    if (!selected) return;
    const ok = await confirm({
      title: '删除实例？',
      desc: `将删除「${selected.name}」及其目录中的模组、存档与配置，操作不可撤销。`,
      okText: '删除实例',
      danger: true,
    });
    if (!ok) return;
    await api.instances.remove(selected.id);
    setInstances(instances.filter((i) => i.id !== selected.id));
    toast.push('实例已删除');
  };

  return (
    <div className="page page-enter inst-page">
      <PageHead
        eyebrow="LIBRARY"
        title="游戏实例"
        desc={`${instances.length} 个实例 · 累计 ${formatPlayTime(totalMinutes)}`}
        actions={
          <>
            <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => navigate('instances')}>
              打开游戏目录
            </Button>
            <Button variant="primary" icon={<Plus size={15} />} onClick={() => setCreateOpen(true)}>
              新建实例
            </Button>
          </>
        }
      />

      <div className="inst-layout">
        <aside className="inst-side">
          <Card pad className="inst-side__head">
            <SearchInput value={query} onChange={setQuery} placeholder="搜索实例、版本或加载器" />
          </Card>

          <div className="inst-list">
            {list.map((inst) => (
              <button
                key={inst.id}
                className="inst-row"
                data-active={inst.id === selected?.id}
                onClick={() => {
                  setSelectedId(inst.id);
                  setDetailTab('overview');
                }}
              >
                <div className="inst-row__cover">
                  {inst.icon ? <img src={inst.icon} alt="" /> : <Package size={18} />}
                </div>
                <div className="grow" style={{ minWidth: 0, textAlign: 'left' }}>
                  <div className="row" style={{ gap: 6 }}>
                    <span className="inst-row__name truncate">{inst.name}</span>
                    {inst.id === activeInstanceId && <span className="inst-row__dot" title="当前实例" />}
                  </div>
                  <div className="inst-row__meta truncate">
                    {inst.version} · {loaderLabel[inst.loader]} · {inst.modCount} 模组
                  </div>
                  <div className="inst-row__foot">
                    <span className={inst.status === 'broken' ? 'inst-row__bad' : 'dim'}>
                      {inst.status === 'broken' ? '需要修复' : `上次游玩 ${formatRelative(inst.lastPlayed)}`}
                    </span>
                    <span className="dim">{formatPlayTime(inst.playTime)}</span>
                  </div>
                </div>
              </button>
            ))}
            {list.length === 0 && (
              <EmptyState icon={<Search size={20} />} title="没有匹配的实例" desc="换个关键词，或新建一个实例。" />
            )}
          </div>
        </aside>

        {selected ? (
          <section className="inst-detail">
            <Card className="inst-hero">
              <div className="inst-hero__cover">
                {selected.icon ? <img src={selected.icon} alt="" /> : <Package size={26} />}
              </div>
              <div className="grow" style={{ minWidth: 0 }}>
                <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
                  <h2 className="inst-hero__title">{selected.name}</h2>
                  {selected.status === 'broken' && <Badge tone="red">需要修复</Badge>}
                  {selected.status === 'installing' && <Badge tone="accent">安装中</Badge>}
                  {selected.id === activeInstanceId && <Badge tone="green" dot>当前实例</Badge>}
                </div>
                <div className="row wrap" style={{ gap: 6, marginTop: 8 }}>
                  <Badge tone="outline">Minecraft {selected.version}</Badge>
                  <Badge tone="blue">{loaderLabel[selected.loader]}{selected.loaderVersion ? ` ${selected.loaderVersion}` : ''}</Badge>
                  <Badge>{selected.modCount} 个模组</Badge>
                  <Badge>{formatPlayTime(selected.playTime)}</Badge>
                </div>
                <div className="inst-hero__path mono truncate" title={selected.path}>{selected.path}</div>
              </div>
              <div className="inst-hero__actions">
                <Button
                  variant="primary"
                  icon={<Play size={15} fill="currentColor" />}
                  onClick={() => {
                    setActiveInstance(selected.id);
                    void launch(selected.id);
                  }}
                >
                  启动游戏
                </Button>
                <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => void api.instances.openFolder(selected.id)}>
                  打开目录
                </Button>
                <div style={{ position: 'relative' }}>
                  <IconButton icon={<MoreHorizontal size={17} />} label="更多" onClick={() => setMenuOpen((v) => !v)} />
                  {menuOpen && (
                    <>
                      <div className="inst-menu-backdrop" onClick={() => setMenuOpen(false)} />
                      <div className="inst-menu">
                        <button onClick={() => { void api.instances.duplicate(selected.id).then((c) => { setInstances([c, ...instances]); toast.push('已创建副本'); }); setMenuOpen(false); }}>
                          <Copy size={14} /> 创建副本
                        </button>
                        <button onClick={() => { navigate('config', { instanceId: selected.id }); setMenuOpen(false); }}>
                          <Settings2 size={14} /> 默认配置
                        </button>
                        <button onClick={() => { void api.instances.openFolder(selected.id, 'logs'); setMenuOpen(false); }}>
                          <FolderOpen size={14} /> 打开日志
                        </button>
                        <button onClick={() => { toast.push('已开始校验实例文件'); setMenuOpen(false); }}>
                          <Wrench size={14} /> 修复文件
                        </button>
                        <button className="inst-menu__danger" onClick={() => { setMenuOpen(false); void removeInstance(); }}>
                          <Trash2 size={14} /> 删除实例
                        </button>
                      </div>
                    </>
                  )}
                </div>
              </div>
            </Card>

            <Tabs
              items={DETAIL_TABS.map((t) => ({
                id: t.id,
                label: t.label,
                count:
                  t.id === 'mods'
                    ? selected.modCount
                    : t.id === 'saves'
                      ? 3
                      : t.id === 'backups'
                        ? 3
                        : undefined,
              }))}
              value={detailTab}
              onChange={(id) => setDetailTab(id as DetailTab)}
            />

            <div className="inst-tabbody">
              {detailTab === 'overview' && (
                <OverviewTab instance={selected} onOpenConfig={() => navigate('config', { instanceId: selected.id })} onShowCrash={showCrash} toast={toast} />
              )}
              {detailTab === 'mods' && <ModsTab instance={selected} />}
              {(detailTab === 'resourcepacks' || detailTab === 'shaders' || detailTab === 'screenshots') && (
                <AssetsTab kind={detailTab} instance={selected} />
              )}
              {detailTab === 'saves' && <SavesTab instance={selected} />}
              {detailTab === 'backups' && <BackupsTab instance={selected} />}
            </div>
          </section>
        ) : (
          <EmptyState
            icon={<Package size={22} />}
            title="还没有实例"
            desc="新建一个实例，或从整合包开始。"
            action={<Button variant="primary" icon={<Plus size={15} />} onClick={() => setCreateOpen(true)}>新建实例</Button>}
          />
        )}
      </div>

      <CreateInstanceModal
        open={createOpen}
        onClose={() => {
          setCreateOpen(false);
          if (tab === 'create') navigate('instances');
        }}
        onCreate={(inst) => {
          setInstances([inst, ...instances]);
          setSelectedId(inst.id);
          setDetailTab('overview');
          patchInstance(inst.id, { status: 'installing' });
          setTimeout(() => patchInstance(inst.id, { status: 'ready' }), 3800);
          toast.push('实例创建成功，正在安装文件');
        }}
      />
    </div>
  );
}

/* ---------------- 概述 ---------------- */
function OverviewTab({
  instance,
  onOpenConfig,
  onShowCrash,
  toast,
}: {
  instance: Instance;
  onOpenConfig: () => void;
  onShowCrash: (r: import('../shared/types').CrashReport) => void;
  toast: { push: (t: string, tone?: 'ok' | 'error' | 'info') => void };
}) {
  const [crashOpen, setCrashOpen] = useState(false);
  return (
    <div className="inst-overview">
      <div className="inst-cards">
        <Card pad>
          <div className="inst-cardtitle">运行环境</div>
          {[
            ['Java 运行时', 'Java 21.0.5 · Eclipse Adoptium'],
            ['分配内存', `${Math.round((instance.memoryMb ?? 6144) / 1024)} GB`],
            ['JVM 参数', '-XX:+UseG1GC -XX:G1NewSizePercent=20'],
            ['游戏目录', instance.path],
          ].map(([k, v]) => (
            <div className="inst-kv" key={k}>
              <span className="dim">{k}</span>
              <span className={k === '游戏目录' ? 'mono truncate' : 'truncate'} title={v}>{v}</span>
            </div>
          ))}
          <div className="row" style={{ marginTop: 12, gap: 8 }}>
            <Button variant="secondary" size="sm" icon={<Settings2 size={13} />} onClick={onOpenConfig}>默认配置</Button>
            <Button variant="ghost" size="sm" icon={<Wrench size={13} />} onClick={() => toast.push('正在校验实例文件…')}>修复</Button>
          </div>
        </Card>

        <Card pad>
          <div className="inst-cardtitle">版本与内容</div>
          {[
            ['Minecraft', instance.version],
            ['加载器', `${loaderLabel[instance.loader]}${instance.loaderVersion ? ` ${instance.loaderVersion}` : ''}`],
            ['已安装模组', `${instance.modCount} 个`],
            ['资源包 / 光影', '12 / 4'],
            ['存档', '3 个世界'],
            ['创建时间', formatRelative(instance.createdAt)],
          ].map(([k, v]) => (
            <div className="inst-kv" key={k}>
              <span className="dim">{k}</span>
              <span className="truncate">{v}</span>
            </div>
          ))}
        </Card>

        <Card pad>
          <div className="inst-cardtitle">快捷操作</div>
          <div className="inst-quick">
            {[
              { icon: Archive, label: '立即备份', desc: '保存当前实例文件', act: () => { void api.instances.backup(instance.id, '手动备份'); toast.push('备份已创建'); } },
              { icon: FolderOpen, label: '打开实例目录', desc: '.minecraft/versions', act: () => void api.instances.openFolder(instance.id) },
              { icon: Layers, label: '资源中心', desc: '安装模组与整合包', act: () => { location.hash = '#/resources'; } },
              { icon: Camera, label: '截图管理', desc: '查看最近截图', act: () => toast.push('已打开截图文件夹') },
            ].map((q) => (
              <button key={q.label} className="inst-quick__row" onClick={q.act}>
                <Tile size={32} tone="accent"><Icon as={q.icon} size={15} /></Tile>
                <div className="grow" style={{ textAlign: 'left' }}>
                  <div style={{ fontSize: 12.5, fontWeight: 600 }}>{q.label}</div>
                  <div className="dim" style={{ fontSize: 11 }}>{q.desc}</div>
                </div>
              </button>
            ))}
          </div>
        </Card>
      </div>

      {instance.lastCrash && (
        <Card pad className="inst-crashcard">
          <div className="row row--between">
            <div className="row" style={{ gap: 10 }}>
              <Tile tone="purple" size={34}><Icon as={Sparkles} size={16} /></Tile>
              <div>
                <div style={{ fontSize: 13, fontWeight: 700 }}>上次启动异常退出</div>
                <div className="dim" style={{ fontSize: 11.5 }}>
                  {instance.lastCrash.reason} · {formatRelative(instance.lastCrash.at)}
                </div>
              </div>
            </div>
            <Button
              variant="secondary"
              size="sm"
              onClick={() => {
                setCrashOpen(true);
                void api.crash.list(instance.id).then((r) => r[0] && onShowCrash(r[0]));
              }}
            >
              查看分析
            </Button>
          </div>
        </Card>
      )}
      {crashOpen && <span />}
    </div>
  );
}

/* ---------------- 模组 ---------------- */
function ModsTab({ instance }: { instance: Instance }) {
  const toast = useToast();
  const { showDeps } = useDialogs();
  const [mods, setMods] = useState<ResourceItem[]>([]);
  const [loading, setLoading] = useState(true);
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState<'all' | 'on' | 'off'>('all');

  useEffect(() => {
    setLoading(true);
    api.instances.scanMods(instance.id).then((m) => {
      setMods(m);
      setLoading(false);
    });
  }, [instance.id]);

  const visible = mods.filter((m) => {
    if (filter === 'on' && !m.enabled) return false;
    if (filter === 'off' && m.enabled) return false;
    const q = query.trim().toLowerCase();
    return !q || m.name.toLowerCase().includes(q) || (m.fileName ?? '').toLowerCase().includes(q);
  });

  const toggle = async (m: ResourceItem, on: boolean) => {
    setMods((prev) => prev.map((x) => (x.id === m.id ? { ...x, enabled: on } : x)));
    await api.instances.toggleMod(instance.id, m.fileName ?? '', on);
  };

  return (
    <div className="mods">
      <div className="mods__bar">
        <SearchInput value={query} onChange={setQuery} placeholder="搜索模组名称或文件名" style={{ maxWidth: 320 }} />
        <Segmented
          items={[
            { id: 'all', label: `全部 ${mods.length}` },
            { id: 'on', label: `已启用 ${mods.filter((m) => m.enabled).length}` },
            { id: 'off', label: `已禁用 ${mods.filter((m) => !m.enabled).length}` },
          ]}
          value={filter}
          onChange={(v) => setFilter(v as typeof filter)}
        />
        <div className="grow" />
        <Button variant="ghost" size="sm" icon={<FolderOpen size={14} />} onClick={() => void api.instances.openFolder(instance.id, 'mods')}>打开模组文件夹</Button>
        <Button variant="secondary" size="sm" icon={<Upload size={14} />} onClick={async () => { const n = await api.instances.importMods(instance.id); toast.push(`已导入 ${n} 个模组`); void api.instances.scanMods(instance.id).then(setMods); }}>本地导入</Button>
        <Button variant="primary" size="sm" icon={<Plus size={14} />} onClick={() => { location.hash = '#/resources/mod'; }}>在线安装</Button>
      </div>

      <Card className="mods__list">
        <div className="mods__head">
          <span style={{ width: 30 }} />
          <span className="grow">模组</span>
          <span style={{ width: 190 }}>标签</span>
          <span style={{ width: 86 }}>状态</span>
          <span style={{ width: 34 }} />
        </div>
        {loading && (
          <div style={{ padding: 18 }}>
            <Progress indeterminate />
            <div className="dim" style={{ fontSize: 11.5, marginTop: 8 }}>正在扫描 mods 目录…</div>
          </div>
        )}
        {!loading && visible.map((m) => (
          <div key={m.id} className="mods__row">
            <div className="mods__icon">
              {m.icon ? <img src={m.icon} alt="" /> : <Package size={15} />}
            </div>
            <div className="grow" style={{ minWidth: 0 }}>
              <div className="row" style={{ gap: 6 }}>
                <span className="mods__name truncate">{m.name}</span>
                {m.dependencies?.length ? <Badge tone="accent">需要前置</Badge> : null}
              </div>
              <div className="dim mono truncate" style={{ fontSize: 10.5 }}>{m.fileName}</div>
            </div>
            <div className="mods__tags">
              {(m.categories ?? []).slice(0, 3).map((c) => (
                <span key={c} className="mods__tag">{c}</span>
              ))}
            </div>
            <div style={{ width: 86 }}>
              <Badge tone={m.enabled ? 'green' : 'default'} dot>{m.enabled ? '已启用' : '已禁用'}</Badge>
            </div>
            <div style={{ width: 34, display: 'flex', justifyContent: 'center' }}>
              <Toggle checked={!!m.enabled} onChange={(v) => void toggle(m, v)} />
            </div>
          </div>
        ))}
        {!loading && visible.length === 0 && (
          <EmptyState icon={<Package size={20} />} title="没有匹配的模组" desc="换个关键词，或从资源中心安装新的模组。" />
        )}
      </Card>

      <div className="mods__foot">
        <span className="dim">共 {mods.length} 个模组 · 已启用 {mods.filter((m) => m.enabled).length} 个</span>
        <button
          className="mods__link"
          onClick={() => void api.resources.checkDependencies({ id: 'rf-2', kind: 'mod', instanceId: instance.id }).then((r) => {
            showDeps({ itemName: r.item.name, missing: r.missing, onInstall: () => { void api.resources.install({ id: 'rf-2', kind: 'mod', instanceId: instance.id }); toast.push('已开始安装前置与模组'); } });
          })}
        >
          检查模组依赖
        </button>
      </div>
    </div>
  );
}

/* ---------------- 截图缩略图 ---------------- */
function ShotTile({ name, src, index }: { name: string; src?: string; index: number }) {
  const [broken, setBroken] = useState(false);
  const hasImage = !!src && !broken;
  const isFallback = !!src && broken;
  return (
    <figure
      className="shot"
      data-state={hasImage ? 'image' : isFallback ? 'fallback' : 'empty'}
      style={
        src
          ? undefined
          : {
              backgroundImage: 'url(/hero.svg)',
              backgroundPosition: `${20 + (index % 3) * 30}% 40%`,
            }
      }
    >
      {hasImage && (
        <img
          className="shot__img"
          src={src}
          alt={name}
          loading="lazy"
          draggable={false}
          onError={() => setBroken(true)}
        />
      )}
      {isFallback && (
        <span className="shot__fallback" aria-hidden>
          <ImageIcon size={20} />
        </span>
      )}
      <figcaption className="shot__meta">
        <span className="truncate">{name}</span>
        <span className="dim">{hasImage ? '本地截图' : isFallback ? '无法预览' : '示意'}</span>
      </figcaption>
    </figure>
  );
}

/* ---------------- 资源包 / 光影 / 截图 ---------------- */
function AssetsTab({ kind, instance }: { kind: 'resourcepacks' | 'shaders' | 'screenshots'; instance: Instance }) {
  const toast = useToast();
  const [items, setItems] = useState<ResourceItem[]>([]);
  const [shots, setShots] = useState<ScreenshotEntry[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    api.instances
      .browse(instance.id, kind === 'screenshots' ? 'screenshots' : kind === 'resourcepacks' ? 'resourcepack' : 'shader')
      .then((r) => {
        if (kind === 'screenshots') setShots((r as unknown as ScreenshotEntry[]) ?? []);
        else setItems((r as ResourceItem[]) ?? []);
        setLoading(false);
      })
      .catch(() => setLoading(false));
  }, [kind, instance.id]);

  if (kind === 'screenshots') {
    return (
      <div className="assets">
        <div className="assets__bar">
          <span className="dim">最近 30 天的游戏截图</span>
          <div className="grow" />
          <Button variant="secondary" size="sm" icon={<FolderOpen size={14} />} onClick={() => void api.instances.openFolder(instance.id, 'screenshots')}>
            打开截图文件夹
          </Button>
        </div>
        {loading ? (
          <Card pad>
            <Progress indeterminate />
          </Card>
        ) : shots.length === 0 ? (
          <Card>
            <EmptyState
              icon={<Camera size={22} />}
              title="还没有截图"
              desc="在游戏里按 F2 截图后，这里会自动显示缩略图；也可以直接打开截图文件夹查看。"
              action={
                <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => void api.instances.openFolder(instance.id, 'screenshots')}>
                  打开文件夹
                </Button>
              }
            />
          </Card>
        ) : (
          <>
            <div className="shots-grid">
              {shots.map((shot, i) => (
                <ShotTile key={shot.id} name={shot.name} src={shot.path ? fileUrl(shot.path) : undefined} index={i} />
              ))}
            </div>
            <div className="dim" style={{ fontSize: 11.5, marginTop: 12 }}>截图按时间排序，点击可在系统相册中查看。</div>
          </>
        )}
      </div>
    );
  }

  return (
    <div className="assets">
      <div className="assets__bar">
        <span className="dim">{kind === 'resourcepacks' ? '资源包按列表顺序覆盖，越靠上优先级越高' : '光影需要安装 Iris 或 OptiFine'}</span>
        <div className="grow" />
        <Button variant="ghost" size="sm" icon={<FolderOpen size={14} />} onClick={() => void api.instances.openFolder(instance.id, kind)}>打开文件夹</Button>
        <Button variant="secondary" size="sm" icon={<Upload size={14} />} onClick={() => toast.push('选择要导入的压缩包…')}>本地导入</Button>
        <Button variant="primary" size="sm" icon={<Plus size={14} />} onClick={() => { location.hash = '#/resources'; }}>在线安装</Button>
      </div>
      {loading ? (
        <Card pad><Progress indeterminate /></Card>
      ) : items.length === 0 ? (
        <Card>
          <EmptyState
            icon={kind === 'resourcepacks' ? <Layers size={22} /> : <ImageIcon size={22} />}
            title={kind === 'resourcepacks' ? '还没有资源包' : '还没有光影'}
            desc={
              kind === 'resourcepacks'
                ? '把资源包压缩包放进 resourcepacks 文件夹，或从资源中心在线安装。'
                : '把光影放进 shaderpacks 文件夹；使用前需要安装 Iris 或 OptiFine。'
            }
            action={
              <div className="row" style={{ gap: 8 }}>
                <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => void api.instances.openFolder(instance.id, kind)}>
                  打开文件夹
                </Button>
                <Button variant="primary" icon={<Plus size={15} />} onClick={() => { location.hash = '#/resources'; }}>
                  在线安装
                </Button>
              </div>
            }
          />
        </Card>
      ) : (
        <div className="assets-grid">
          {items.map((it, idx) => (
            <Card key={it.id} hover className="asset-card">
              <div className="asset-card__img">
                {it.icon ? <img src={it.icon} alt="" /> : <ImageIcon size={18} />}
                <span className="asset-card__idx">#{idx + 1}</span>
              </div>
              <div className="grow" style={{ minWidth: 0 }}>
                <div className="truncate" style={{ fontSize: 12.5, fontWeight: 700 }}>{it.name}</div>
                <div className="dim truncate" style={{ fontSize: 11 }}>{(it.categories ?? []).join(' · ') || it.author}</div>
              </div>
              <Toggle checked={idx < 3} onChange={() => toast.push('已更新资源包顺序')} />
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}

/* ---------------- 存档 ---------------- */
function SavesTab({ instance }: { instance: Instance }) {
  const toast = useToast();
  const [saves, setSaves] = useState<SaveWorld[]>([]);
  useEffect(() => {
    void api.instances.browse(instance.id, 'saves').then((r) => setSaves((r as SaveWorld[]) ?? []));
  }, [instance.id]);

  return (
    <div className="assets">
      <div className="assets__bar">
        <span className="dim">共 {saves.length} 个世界</span>
        <div className="grow" />
        <Button variant="secondary" size="sm" icon={<FolderOpen size={14} />} onClick={() => void api.instances.openFolder(instance.id, 'saves')}>打开存档文件夹</Button>
        <Button variant="primary" size="sm" icon={<Plus size={14} />} onClick={() => toast.push('已创建新的世界存档')}>新建世界</Button>
      </div>
      <Card>
        {saves.map((s) => (
          <div key={s.id} className="save-row">
            <div className="save-row__icon">{s.icon ? <img src={s.icon} alt="" /> : <Layers size={16} />}</div>
            <div className="grow" style={{ minWidth: 0 }}>
              <div className="row" style={{ gap: 6 }}>
                <span className="truncate" style={{ fontSize: 12.5, fontWeight: 700 }}>{s.name}</span>
                {s.hardcore && <Badge tone="red">极限</Badge>}
              </div>
              <div className="dim" style={{ fontSize: 11 }}>
                {s.gameMode} · {s.version} · {formatBytes(s.size)} · 上次游玩 {formatRelative(s.lastPlayed)}
              </div>
            </div>
            <Button variant="ghost" size="sm" onClick={() => toast.push('已备份该世界')}>备份</Button>
            <Button variant="soft" size="sm" icon={<Play size={12} />} onClick={() => toast.push('正在启动世界…')}>进入</Button>
          </div>
        ))}
        {saves.length === 0 && (
          <EmptyState
            icon={<Layers size={20} />}
            title="还没有存档"
            desc="进入游戏创建世界后，这里会自动同步；也可以直接打开存档文件夹。"
            action={
              <div className="row" style={{ gap: 8 }}>
                <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => void api.instances.openFolder(instance.id, 'saves')}>
                  打开文件夹
                </Button>
                <Button variant="primary" icon={<Plus size={15} />} onClick={() => toast.push('已创建新的世界存档')}>
                  新建世界
                </Button>
              </div>
            }
          />
        )}
      </Card>
    </div>
  );
}

/* ---------------- 备份 ---------------- */
function BackupsTab({ instance }: { instance: Instance }) {
  const toast = useToast();
  const [list, setList] = useState<BackupItem[]>([]);
  const [creating, setCreating] = useState(false);

  useEffect(() => {
    void api.instances.backups(instance.id).then(setList);
  }, [instance.id]);

  const create = async () => {
    setCreating(true);
    const b = await api.instances.backup(instance.id, '手动备份');
    setList([b, ...list]);
    setCreating(false);
    toast.push('备份已创建');
  };

  return (
    <div className="assets">
      <div className="assets__bar">
        <span className="dim">启动前会自动创建备份，最多保留 10 份</span>
        <div className="grow" />
        <Button variant="ghost" size="sm" icon={<FolderOpen size={14} />} onClick={() => void api.instances.openFolder(instance.id, 'backups')}>打开备份目录</Button>
        <Button variant="primary" size="sm" icon={<Archive size={14} />} disabled={creating} onClick={() => void create()}>
          {creating ? '备份中…' : '立即备份'}
        </Button>
      </div>
      <Card>
        {list.map((b) => (
          <div key={b.id} className="save-row">
            <div className="save-row__icon"><Archive size={16} /></div>
            <div className="grow" style={{ minWidth: 0 }}>
              <div className="truncate" style={{ fontSize: 12.5, fontWeight: 700 }}>{b.name}</div>
              <div className="dim" style={{ fontSize: 11 }}>{formatBytes(b.size)} · {formatRelative(b.createdAt)}{b.note ? ` · ${b.note}` : ''}</div>
            </div>
            <Button variant="ghost" size="sm" icon={<RefreshCw size={13} />} onClick={async () => { await api.instances.restoreBackup(instance.id, b.id); toast.push('已恢复到该备份'); }}>恢复</Button>
            <Button variant="ghost" size="sm" icon={<Trash2 size={13} />} onClick={() => setList(list.filter((x) => x.id !== b.id))}>删除</Button>
          </div>
        ))}
        {list.length === 0 && (
          <EmptyState
            icon={<Archive size={20} />}
            title="还没有备份"
            desc="点击「立即备份」保存当前实例状态；启动前也会自动创建备份。"
            action={
              <div className="row" style={{ gap: 8 }}>
                <Button variant="secondary" icon={<FolderOpen size={15} />} onClick={() => void api.instances.openFolder(instance.id, 'backups')}>
                  打开文件夹
                </Button>
                <Button variant="primary" icon={<Archive size={15} />} disabled={creating} onClick={() => void create()}>
                  立即备份
                </Button>
              </div>
            }
          />
        )}
      </Card>
    </div>
  );
}

/* ---------------- 新建实例 ---------------- */
function CreateInstanceModal({
  open,
  onClose,
  onCreate,
}: {
  open: boolean;
  onClose: () => void;
  onCreate: (inst: Instance) => void;
}) {
  const toast = useToast();
  const [name, setName] = useState('');
  const [version, setVersion] = useState('26.2');
  const [loader, setLoader] = useState<LoaderType>('fabric');
  const [loaderVersion, setLoaderVersion] = useState('0.19.3');
  const [icon, setIcon] = useState(COVERS[2]);
  const [memory, setMemory] = useState(6144);
  const [versions, setVersions] = useState<{ id: string; type: string }[]>([]);
  const [busy, setBusy] = useState(false);
  const touched = useRef(false);

  useEffect(() => {
    if (!open) return;
    void api.versions.list('release').then((v) => setVersions(v));
  }, [open]);

  useEffect(() => {
    if (!open || touched.current) return;
    setName(`${loader === 'vanilla' ? '' : loaderLabel[loader] + ' '}${version}`);
  }, [version, loader, open]);

  const submit = async () => {
    setBusy(true);
    try {
      const inst = await api.instances.create({
        name: name.trim() || `${version}`,
        version,
        loader,
        loaderVersion: loader === 'vanilla' ? undefined : loaderVersion,
        icon,
      });
      onCreate(inst);
      onClose();
    } catch {
      toast.push('创建失败，请稍后重试', 'error');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      width={620}
      title="新建实例"
      desc="选择版本与加载器，启动器会自动下载并校验所需文件"
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>取消</Button>
          <Button variant="primary" disabled={busy} onClick={() => void submit()}>
            {busy ? '创建中…' : '创建实例'}
          </Button>
        </>
      }
    >
      <div className="create">
        <Field label="实例名称" desc="用于在列表中区分不同玩法">
          <input
            className="input"
            style={{ width: 260 }}
            value={name}
            onChange={(e) => { touched.current = true; setName(e.target.value); }}
            placeholder="例如：Better MC 生存"
          />
        </Field>
        <Field label="Minecraft 版本">
          <select className="select" style={{ width: 220 }} value={version} onChange={(e) => setVersion(e.target.value)}>
            {(versions.length ? versions : [{ id: '26.2', type: 'release' }, { id: '1.21.4', type: 'release' }, { id: '1.20.1', type: 'release' }]).map((v) => (
              <option key={v.id} value={v.id}>{v.id}</option>
            ))}
          </select>
        </Field>
        <Field label="加载器" desc="原版无模组支持；Fabric / NeoForge 适合大多数现代模组">
          <Segmented
            items={LOADERS.map((l) => ({ id: l, label: loaderLabel[l] }))}
            value={loader}
            onChange={(id) => setLoader(id as LoaderType)}
          />
        </Field>
        {loader !== 'vanilla' && (
          <Field label="加载器版本">
            <select className="select" style={{ width: 200 }} value={loaderVersion} onChange={(e) => setLoaderVersion(e.target.value)}>
              <option value="0.19.3">0.19.3</option>
              <option value="0.19.5">0.19.5</option>
              <option value="47.4.20">47.4.20 (Forge)</option>
              <option value="21.1.72">21.1.72 (NeoForge)</option>
            </select>
          </Field>
        )}
        <Field label="实例图标">
          <div className="create__icons">
            {COVERS.map((c) => (
              <button key={c} className="create__icon" data-active={icon === c} onClick={() => setIcon(c)}>
                <img src={c} alt="" />
              </button>
            ))}
          </div>
        </Field>
        <Field label="分配内存" desc={`${Math.round(memory / 1024)} GB`}>
          <Slider value={memory} min={1024} max={16384} step={512} onChange={setMemory} suffix=" MB" />
        </Field>
      </div>
    </Modal>
  );
}
