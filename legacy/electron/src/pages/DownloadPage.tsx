import React, { useEffect, useRef, useState } from 'react';
import {
  ArrowRight,
  Check,
  ChevronRight,
  CircleAlert,
  DownloadCloud,
  Info,
  Layers,
  Loader2,
  Package,
  Search,
  Sparkles,
} from 'lucide-react';
import type { DownloadSource, LoaderType, TaskProgress } from '../shared/types';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import {
  api,
  Badge,
  Button,
  Card,
  EmptyState,
  Icon,
  Notice,
  PageHead,
  Progress,
  SearchInput,
  Segmented,
  Slider,
  Tile,
  useToast,
} from '../components/ui';
import { loaderLabel } from '../shared/format';
import './DownloadPage.css';

/* ============================================================
   常量与工具
   ============================================================ */

type VersionRow = { id: string; type: string; releaseTime: string };
type ListType = 'release' | 'snapshot' | 'all';

interface InstallOptions {
  version?: VersionRow;
  method?: LoaderType;
  name?: string;
}

const LATEST_RELEASE: VersionRow = { id: '26.2', type: 'release', releaseTime: '2026-11-18T10:00:00' };
const LATEST_SNAPSHOT: VersionRow = { id: '26.3-pre2', type: 'snapshot', releaseTime: '2026-12-05T10:00:00' };

const SOURCE_LABEL: Record<DownloadSource, string> = {
  official: '官方源',
  bmclapi: 'BMCLAPI',
  mirror: '镜像源',
};

const METHOD_ITEMS: { id: LoaderType; label: string }[] = [
  { id: 'vanilla', label: '原版' },
  { id: 'fabric', label: loaderLabel.fabric },
  { id: 'forge', label: loaderLabel.forge },
  { id: 'neoforge', label: loaderLabel.neoforge },
  { id: 'quilt', label: loaderLabel.quilt },
  { id: 'optifine', label: loaderLabel.optifine },
];

const INSTANCE_ICONS = [
  { src: '/covers/vanilla.svg', name: '原版草方块' },
  { src: '/covers/fabulously.svg', name: 'Fabulously Optimized' },
  { src: '/covers/bettermc.svg', name: 'Better MC' },
  { src: '/covers/atm10.svg', name: 'All the Mods 10' },
  { src: '/covers/diamond.svg', name: '钻石大陆' },
  { src: '/covers/rlcraft.svg', name: 'RLCraft' },
];

const INSTALL_STEPS = ['准备', '下载资源', '安装加载器', '完成'];

const INSTALL_LOG_LINES = [
  '获取版本清单并校验签名',
  '下载 client.jar 与 libraries 索引',
  '校验 assets 资源索引（3124 个对象）',
  '解压 natives-windows 到实例目录',
  '写入启动配置 version.json',
  '安装加载器并注入版本继承信息',
  '生成实例目录、图标与启动脚本',
  '清理临时文件，准备完成',
];

function formatReleaseDate(iso?: string): string {
  if (!iso) return '—';
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso.slice(0, 10);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

function defaultInstanceName(version: string, loader: LoaderType): string {
  return loader === 'vanilla' ? version : `${loaderLabel[loader]} ${version}`;
}

function stamp(): string {
  const date = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}

/* ============================================================
   页面
   ============================================================ */

export function DownloadPage({ tab }: { tab?: string }) {
  const { settings, instances, setInstances, patchInstance } = useApp();
  const { navigate } = useRouter();
  const toast = useToast();

  const initialType: ListType = tab === 'snapshot' || tab === 'all' ? (tab as ListType) : 'release';
  const [listType, setListType] = useState<ListType>(initialType);
  const [versions, setVersions] = useState<VersionRow[]>([]);
  const [loadingList, setLoadingList] = useState(true);
  const [query, setQuery] = useState('');

  const [selectedVersion, setSelectedVersion] = useState<VersionRow | null>(null);
  const [method, setMethod] = useState<LoaderType>('vanilla');
  const [loaderOptions, setLoaderOptions] = useState<{ type: LoaderType; versions: string[] }[]>([]);
  const [loaderVersion, setLoaderVersion] = useState('');
  const [loadingLoaders, setLoadingLoaders] = useState(false);

  const [name, setName] = useState('');
  const [nameTouched, setNameTouched] = useState(false);
  const [icon, setIcon] = useState(INSTANCE_ICONS[0].src);
  const [memoryGb, setMemoryGb] = useState(() =>
    Math.min(16, Math.max(1, Math.round((settings.memoryMb / 1024) * 2) / 2))
  );

  const [creating, setCreating] = useState(false);
  const [installingId, setInstallingId] = useState<string | null>(null);
  const [createdName, setCreatedName] = useState('');
  const [task, setTask] = useState<TaskProgress | null>(null);
  const [logs, setLogs] = useState<string[]>([]);
  const [installDone, setInstallDone] = useState(false);

  const installRef = useRef<{ instanceId?: string }>({});
  const installNameRef = useRef('');
  /** 只处理本次安装产生的任务，避免误收其他页面发起的任务 */
  const trackedRef = useRef(false);

  const installing = creating || (installingId !== null && !installDone);
  const sourceLabel = SOURCE_LABEL[settings.downloadSource];

  /* ---------- 版本列表 ---------- */
  useEffect(() => {
    let alive = true;
    setLoadingList(true);
    void api.versions
      .list(listType)
      .then((rows) => {
        if (!alive) return;
        setVersions(listType === 'all' ? rows : rows.filter((row) => row.type === listType));
        setLoadingList(false);
      })
      .catch(() => {
        if (!alive) return;
        setVersions([]);
        setLoadingList(false);
        toast.push('版本列表加载失败，请检查下载源后重试', 'error');
      });
    return () => {
      alive = false;
    };
  }, [listType, toast]);

  useEffect(() => {
    if (tab === 'release' || tab === 'snapshot' || tab === 'all') setListType(tab);
  }, [tab]);

  /* ---------- 加载器版本 ---------- */
  useEffect(() => {
    if (!selectedVersion) {
      setLoaderOptions([]);
      return;
    }
    let alive = true;
    setLoadingLoaders(true);
    void api.versions
      .loaders(selectedVersion.id)
      .then((list) => {
        if (!alive) return;
        setLoaderOptions(list);
        setLoadingLoaders(false);
      })
      .catch(() => {
        if (!alive) return;
        setLoaderOptions([]);
        setLoadingLoaders(false);
      });
    return () => {
      alive = false;
    };
  }, [selectedVersion]);

  const loaderVersions = loaderOptions.find((item) => item.type === method)?.versions ?? [];

  useEffect(() => {
    setLoaderVersion((prev) => (loaderVersions.includes(prev) ? prev : loaderVersions[0] ?? ''));
  }, [loaderOptions, method]);

  /* ---------- 实例名默认值 ---------- */
  useEffect(() => {
    if (!selectedVersion || nameTouched) return;
    setName(defaultInstanceName(selectedVersion.id, method));
  }, [selectedVersion, method, nameTouched]);

  /* ---------- 安装任务订阅 ---------- */
  useEffect(() => {
    const unsubscribe = api.tasks.onUpdate((next) => {
      if (!trackedRef.current) return;
      const expected = installRef.current.instanceId;
      const nameMatched = installNameRef.current !== '' && next.title.includes(installNameRef.current);
      if (expected && next.id !== expected && !nameMatched) return;
      setTask(next);
    });
    return unsubscribe;
  }, []);

  useEffect(() => {
    if (!task || task.status !== 'done' || installDone) return;
    setInstallDone(true);
    trackedRef.current = false;
    if (installingId) patchInstance(installingId, { status: 'ready' });
    toast.push(`「${createdName || task.title}」安装完成，可以启动了`);
  }, [task, installDone, installingId, createdName, patchInstance, toast]);

  /* ---------- 安装中的小型日志流 ---------- */
  useEffect(() => {
    if (!installingId || installDone) return;
    let index = 0;
    const timer = setInterval(() => {
      const line = INSTALL_LOG_LINES[index % INSTALL_LOG_LINES.length];
      index += 1;
      setLogs((prev) => [...prev, `[${stamp()}] ${line}`].slice(-5));
    }, 520);
    return () => clearInterval(timer);
  }, [installingId, installDone]);

  /* ---------- 操作 ---------- */
  const chooseVersion = (version: VersionRow) => {
    if (installing) return;
    setSelectedVersion(version);
    setInstallingId(null);
    setInstallDone(false);
    setTask(null);
    setLogs([]);
    setCreatedName('');
    installRef.current = {};
    installNameRef.current = '';
    trackedRef.current = false;
  };

  const changeMethod = (id: string) => {
    const next = id as LoaderType;
    setMethod(next);
    const options = loaderOptions.find((item) => item.type === next)?.versions ?? [];
    setLoaderVersion(options[0] ?? '');
  };

  const startInstall = async (opts: InstallOptions = {}) => {
    const version = opts.version ?? selectedVersion;
    if (!version) {
      toast.push('请先在左侧选择一个版本', 'error');
      return;
    }
    if (installing) return;

    const loader = opts.method ?? method;
    const options = opts.method
      ? loaderOptions.find((item) => item.type === loader)?.versions ?? []
      : loaderVersions;
    const chosenLoaderVersion =
      loader === 'vanilla' ? undefined : options.includes(loaderVersion) ? loaderVersion : options[0];
    if (loader !== 'vanilla' && !chosenLoaderVersion) {
      toast.push('加载器版本还在获取中，请稍候再试', 'error');
      return;
    }

    const instanceName = (
      opts.name ?? (nameTouched ? name.trim() : defaultInstanceName(version.id, loader))
    ).trim();
    if (!instanceName) {
      toast.push('请填写实例名称', 'error');
      return;
    }

    if (opts.version) {
      setSelectedVersion(version);
      if (opts.method) setMethod(opts.method);
      setName(instanceName);
      setNameTouched(false);
    }

    setCreating(true);
    setInstallDone(false);
    setTask(null);
    setInstallingId(null);
    setCreatedName(instanceName);
    setLogs([`[${stamp()}] 准备安装 ${instanceName}…`]);
    installRef.current = {};
    installNameRef.current = instanceName;
    trackedRef.current = true;

    try {
      const inst = await api.instances.create({
        name: instanceName,
        version: version.id,
        loader,
        loaderVersion: chosenLoaderVersion,
        icon,
      });
      installRef.current = { instanceId: inst.id };
      setInstallingId(inst.id);
      setInstances([inst, ...instances]);
      toast.push(`已开始安装「${instanceName}」，进度可在实例页查看`, 'info');
      void api.instances
        .update(inst.id, { memoryMb: Math.round(memoryGb * 1024) })
        .then((updated) => patchInstance(updated.id, { memoryMb: updated.memoryMb }))
        .catch(() => undefined);
    } catch {
      installNameRef.current = '';
      trackedRef.current = false;
      setInstallingId(null);
      toast.push('创建实例失败，请检查下载源或网络后重试', 'error');
    } finally {
      setCreating(false);
    }
  };

  /* ---------- 列表过滤 ---------- */
  const keyword = query.trim().toLowerCase();
  const shownVersions = keyword ? versions.filter((v) => v.id.toLowerCase().includes(keyword)) : versions;

  /* ---------- 进度阶段 ---------- */
  const percent = task?.percent ?? 0;
  const stageIndex = installDone || percent >= 100 ? 3 : percent >= 90 ? 2 : percent >= 20 ? 1 : 0;

  const quickInstall = (version: VersionRow) => {
    void startInstall({ version, method: 'vanilla', name: version.id });
  };

  return (
    <div className="page page-enter dl">
      <PageHead
        eyebrow="DOWNLOAD"
        title="下载"
        desc="安装原版、加载器或整合包"
        actions={
          <Badge tone="blue" dot>
            下载源：{sourceLabel}
          </Badge>
        }
      />

      {/* ---------------- 最新版本快捷卡 ---------------- */}
      <div className="dl-quick">
        <Card hover className="dl-quickcard">
          <Tile tone="accent" size={44}>
            <Icon as={DownloadCloud} size={20} />
          </Tile>
          <div className="dl-quickcard__main">
            <div className="dl-quickcard__label">最新正式版</div>
            <div className="dl-quickcard__version">{LATEST_RELEASE.id}</div>
            <div className="dl-quickcard__meta">
              发布于 {formatReleaseDate(LATEST_RELEASE.releaseTime)} · 正式版 · 资源与模组生态完整
            </div>
          </div>
          <Button
            variant="primary"
            size="sm"
            icon={<DownloadCloud size={13} />}
            disabled={installing}
            onClick={() => quickInstall(LATEST_RELEASE)}
          >
            一键安装
          </Button>
        </Card>

        <Card hover className="dl-quickcard">
          <Tile tone="purple" size={44}>
            <Icon as={Sparkles} size={20} />
          </Tile>
          <div className="dl-quickcard__main">
            <div className="dl-quickcard__label">最新快照</div>
            <div className="dl-quickcard__version">{LATEST_SNAPSHOT.id}</div>
            <div className="dl-quickcard__meta">
              发布于 {formatReleaseDate(LATEST_SNAPSHOT.releaseTime)} · 快照 · 尝鲜新版本内容
            </div>
          </div>
          <Button
            variant="secondary"
            size="sm"
            icon={<DownloadCloud size={13} />}
            disabled={installing}
            onClick={() => quickInstall(LATEST_SNAPSHOT)}
          >
            一键安装
          </Button>
        </Card>
      </div>

      {/* ---------------- 版本列表 + 安装面板 ---------------- */}
      <div className="dl-layout">
        <Card className="dl-listcard">
          <div className="dl-listhead">
            <SearchInput value={query} onChange={setQuery} placeholder="搜索版本号，例如 1.21.4" />
            <span className="dim" style={{ fontSize: 11.5, whiteSpace: 'nowrap' }}>
              {listType === 'release' ? '正式版' : listType === 'snapshot' ? '快照' : '全部'} · {versions.length} 个
            </span>
          </div>

          <div className="dl-list">
            {loadingList &&
              Array.from({ length: 7 }).map((_, index) => (
                <div key={index} className="dl-skeletonrow">
                  <div className="skeleton" style={{ height: 18, width: 108, borderRadius: 6 }} />
                  <div className="skeleton" style={{ height: 18, width: 52, borderRadius: 6 }} />
                  <div className="skeleton" style={{ height: 18, width: 78, borderRadius: 6, marginLeft: 'auto' }} />
                </div>
              ))}

            {!loadingList &&
              shownVersions.map((version) => {
                const installed = instances.some((inst) => inst.version === version.id);
                return (
                  <button
                    key={version.id}
                    className="dl-row"
                    data-active={selectedVersion?.id === version.id}
                    onClick={() => chooseVersion(version)}
                  >
                    <div className="dl-row__main">
                      <span className="dl-row__id">{version.id}</span>
                      {installed && <Badge tone="green">已安装</Badge>}
                    </div>
                    <Badge tone={version.type === 'release' ? 'blue' : 'purple'}>
                      {version.type === 'release' ? '正式版' : '快照'}
                    </Badge>
                    <span className="dl-row__date mono">{formatReleaseDate(version.releaseTime)}</span>
                    <ChevronRight size={14} className="dl-row__chev" />
                  </button>
                );
              })}

            {!loadingList && !shownVersions.length && (
              <EmptyState
                icon={<Search size={20} />}
                title="没有找到匹配的版本"
                desc="试试完整的版本号，或切换「正式版 / 快照 / 全部」筛选。"
                action={
                  <Button
                    variant="secondary"
                    size="sm"
                    onClick={() => {
                      setQuery('');
                      setListType('all');
                    }}
                  >
                    清除筛选
                  </Button>
                }
              />
            )}
          </div>

          <div className="dl-listfoot">
            <span>共 {shownVersions.length} 个版本</span>
            <span>下载源：{sourceLabel}</span>
          </div>
        </Card>

        <aside className="dl-side">
          {selectedVersion ? (
            <Card className="dl-panel">
              <div className="dl-panel__head">
                <div className="dl-version mono">{selectedVersion.id}</div>
                <div className="dl-versionmeta">
                  <Badge tone={selectedVersion.type === 'release' ? 'blue' : 'purple'}>
                    {selectedVersion.type === 'release' ? '正式版' : '快照'}
                  </Badge>
                  <span>发布于 {formatReleaseDate(selectedVersion.releaseTime)}</span>
                </div>
              </div>

              <div className="dl-field dl-methods">
                <div className="dl-field__label">
                  <span>安装方式</span>
                  <span className="dl-field__hint">{method === 'vanilla' ? '原版游戏' : `${loaderLabel[method]} 加载器`}</span>
                </div>
                <Segmented items={METHOD_ITEMS} value={method} onChange={changeMethod} />
              </div>

              {method !== 'vanilla' && (
                <div className="dl-field">
                  <div className="dl-field__label">
                    <span>加载器版本</span>
                    <span className="dl-field__hint">
                      {loadingLoaders ? '正在获取…' : `${loaderVersions.length} 个可用版本`}
                    </span>
                  </div>
                  <select
                    className="select"
                    value={loaderVersion}
                    disabled={loadingLoaders || !loaderVersions.length}
                    onChange={(e) => setLoaderVersion(e.target.value)}
                  >
                    {!loaderVersions.length && (
                      <option value="">
                        {loadingLoaders ? '正在获取加载器版本…' : `该版本暂无 ${loaderLabel[method]} 版本`}
                      </option>
                    )}
                    {loaderVersions.map((version) => (
                      <option key={version} value={version}>
                        {version}
                      </option>
                    ))}
                  </select>
                </div>
              )}

              <div className="dl-field">
                <div className="dl-field__label">
                  <span>实例名称</span>
                  <span className="dl-field__hint">安装后可在实例页重命名</span>
                </div>
                <input
                  className="input"
                  value={name}
                  placeholder={defaultInstanceName(selectedVersion.id, method)}
                  onChange={(e) => {
                    setName(e.target.value);
                    setNameTouched(true);
                  }}
                />
              </div>

              <div className="dl-field">
                <div className="dl-field__label">
                  <span>实例图标</span>
                  <span className="dl-field__hint">{INSTANCE_ICONS.find((item) => item.src === icon)?.name}</span>
                </div>
                <div className="dl-icons">
                  {INSTANCE_ICONS.map((item) => (
                    <button
                      key={item.src}
                      type="button"
                      className="dl-iconbtn"
                      data-active={icon === item.src}
                      title={item.name}
                      aria-label={item.name}
                      onClick={() => setIcon(item.src)}
                    >
                      <img src={item.src} alt="" draggable={false} />
                    </button>
                  ))}
                </div>
              </div>

              <div className="dl-field">
                <div className="dl-field__label">
                  <span>内存分配</span>
                  <span className="dl-field__hint">{Math.round(memoryGb * 1024)} MB</span>
                </div>
                <Slider value={memoryGb} min={1} max={16} step={0.5} onChange={setMemoryGb} suffix=" GB" />
                <div className="dl-mem__hint">
                  <span>1 GB</span>
                  <span>16 GB</span>
                </div>
              </div>

              <details className="dl-jvm">
                <summary>JVM 参数（高级）</summary>
                <div className="dl-jvm__body">
                  <code>{settings.jvmArgs || '-XX:+UseG1GC -XX:G1NewSizePercent=20'}</code>
                  <p>安装完成后可在「实例 → 高级启动」中单独调整；默认使用 G1 回收器，堆内存按上面的分配值写入实例配置。</p>
                </div>
              </details>

              {(creating || (installingId !== null && !installDone)) && (
                <>
                  <div className="dl-progress">
                    <div className="dl-progress__top">
                      <span className="truncate">{task?.subtitle ?? task?.title ?? '正在创建实例…'}</span>
                      <span className="mono">{Math.round(percent)}%</span>
                    </div>
                    <Progress value={percent} indeterminate={!task} />
                    <div className="dl-steps">
                      {INSTALL_STEPS.map((label, index) => (
                        <div
                          key={label}
                          className="dl-step"
                          data-state={
                            percent >= 100 || index < stageIndex
                              ? 'done'
                              : index === stageIndex
                                ? 'active'
                                : 'pending'
                          }
                        >
                          {label}
                        </div>
                      ))}
                    </div>
                  </div>
                  {logs.length > 0 && <pre className="dl-logs">{logs.join('\n')}</pre>}
                </>
              )}

              {installDone && (
                <Notice tone="info" icon={<Check size={15} />}>
                  「{createdName || selectedVersion.id}」安装完成，已创建独立实例，可以直接启动。
                </Notice>
              )}

              <div className="dl-panel__actions">
                {installDone && installingId ? (
                  <Button
                    variant="primary"
                    block
                    icon={<ArrowRight size={15} />}
                    onClick={() => navigate('instances', { instanceId: installingId })}
                  >
                    前往实例
                  </Button>
                ) : (
                  <Button
                    variant="primary"
                    block
                    disabled={!selectedVersion || installing}
                    icon={installing ? <Loader2 size={15} className="dl-spin" /> : <DownloadCloud size={15} />}
                    onClick={() => void startInstall()}
                  >
                    {creating ? '正在创建实例…' : installingId && !installDone ? '安装中…' : '开始安装'}
                  </Button>
                )}
                <div className="dl-panel__hint">
                  <Info size={12} />
                  安装会创建独立实例，不影响现有存档与整合包
                </div>
              </div>
            </Card>
          ) : (
            <Card className="dl-panel dl-panel--empty">
              <EmptyState
                icon={<Package size={22} />}
                title="选择一个版本开始安装"
                desc="从左侧选择正式版或快照，再挑选加载器、图标与内存，随后一键安装。"
              />
              <div className="dl-panel__hint dl-panel__hint--center">
                <Layers size={12} />
                支持原版、Fabric、Forge、NeoForge、Quilt、OptiFine
              </div>
            </Card>
          )}
        </aside>
      </div>

      <div className="dl-footnote">
        <CircleAlert size={13} />
        <span>
          下载会经过「{sourceLabel}」，如安装卡在资源下载，可在设置中切换下载源；支持断点续传与文件校验。
        </span>
      </div>
    </div>
  );
}
