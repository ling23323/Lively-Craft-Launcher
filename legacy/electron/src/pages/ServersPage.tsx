import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  ArrowRight,
  Boxes,
  Check,
  Copy,
  Crown,
  DoorOpen,
  ExternalLink,
  Globe2,
  Info,
  KeyRound,
  Link2,
  Loader2,
  Network,
  Pencil,
  Play,
  Plus,
  Radio,
  RefreshCw,
  Share2,
  ShieldCheck,
  Signal,
  Star,
  Trash2,
  Users,
  Zap,
} from 'lucide-react';
import type { ServerEntry } from '../shared/types';
import type { Tone } from '../components/ui';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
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
  SearchInput,
  Segmented,
  SkinAvatar,
  Tabs,
  Tile,
  useToast,
} from '../components/ui';
import './ServersPage.css';

/* ============================================================
   工具函数
   ============================================================ */

/** 去掉 MOTD 里的 § 颜色 / 格式代码 */
function stripMotd(motd?: string): string {
  return (motd ?? '').replace(/§[0-9a-fk-or]/gi, '').trim();
}

/** 从 ServerEntry 拆出 host 与 port（address 里可能已经带了端口） */
function splitAddress(server: ServerEntry): { host: string; port?: number } {
  const [host, inlinePort] = server.address.split(':');
  const rawPort = server.port ?? (inlinePort ? Number(inlinePort) : undefined);
  const port = typeof rawPort === 'number' && Number.isFinite(rawPort) ? rawPort : undefined;
  return { host: host || server.address, port };
}

/** 一键进入要用的 host:port 形式 */
function serverAddress(server: ServerEntry): string {
  const { host, port } = splitAddress(server);
  return port ? `${host}:${port}` : host;
}

/** 版本徽标只显示主版本号，避免行内被压缩 */
function shortVersion(version?: string): string {
  if (!version) return '';
  const [main] = version.split(' ');
  return main || version;
}

function initialOf(name: string): string {
  return (name.trim().slice(0, 1) || '?').toUpperCase();
}

const STATUS_META: Record<ServerEntry['status'], { label: string; tone: Tone }> = {
  online: { label: '在线', tone: 'green' },
  offline: { label: '离线', tone: 'red' },
  unknown: { label: '未知', tone: 'outline' },
  checking: { label: '检测中', tone: 'default' },
};

const TILE_TONES = ['accent', 'blue', 'green', 'purple'] as const;

/* ============================================================
   联机（join）标签的本地数据
   ============================================================ */

type JoinModeId = 'frp' | 'voxlink' | 'terracotta';

interface JoinModeDef {
  id: JoinModeId;
  icon: React.ElementType;
  tone: 'accent' | 'blue' | 'purple';
  title: string;
  desc: string;
  badges: string[];
  action: string;
  foot: string;
}

const JOIN_MODES: JoinModeDef[] = [
  {
    id: 'frp',
    icon: Network,
    tone: 'accent',
    title: 'FRP 内网穿透',
    desc: '把本地世界通过隧道映射到公网，好友填域名即可进入',
    badges: ['公网隧道', '需要 frpc'],
    action: '创建隧道',
    foot: '适合单条隧道、长期开服的玩家',
  },
  {
    id: 'voxlink',
    icon: Radio,
    tone: 'blue',
    title: 'VoxLink 联机',
    desc: '创建房间后把 6 位房间码发给好友，直连 20 秒后可自动切换 TURN 中继',
    badges: ['6 位房间码', '免公网 IP'],
    action: '创建房间',
    foot: '适合所有想快速联机的玩家',
  },
  {
    id: 'terracotta',
    icon: Boxes,
    tone: 'purple',
    title: '陶瓦联机',
    desc: '独立开源、开箱即用',
    badges: ['独立开源', '开箱即用'],
    action: '前往配置',
    foot: '适合使用官方工具和 API 的玩家',
  },
];

interface RoomPlayer {
  id: string;
  name: string;
  ping: number;
  host?: boolean;
  avatar: string;
}

interface RoomState {
  code: string;
  status: 'online' | 'waiting';
  players: RoomPlayer[];
}

const ROOM_CODE_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
const DEMO_ROOM_CODE = 'K7Q2P4';
const FRIEND_ROOM_CODE = 'M3F9A2';

const DEMO_PLAYERS: RoomPlayer[] = [
  { id: 'p-miu', name: 'Miu_Xi', ping: 32, host: true, avatar: '/skins/miu_xi_head.png' },
  { id: 'p-zhoo', name: 'zhoo4777', ping: 58, avatar: '/skins/zhoo_head.png' },
  { id: 'p-pi4yer', name: 'a_PI4yer', ping: 126, avatar: '/skins/pi4yer_head.png' },
];

function randomRoomCode(): string {
  let out = '';
  for (let i = 0; i < 6; i += 1) {
    out += ROOM_CODE_ALPHABET[Math.floor(Math.random() * ROOM_CODE_ALPHABET.length)];
  }
  return out;
}

/** 房间码统一显示为 K7Q2-P4（4 + 2 分组） */
function formatRoomCode(raw: string): string {
  const clean = raw.replace(/[^a-zA-Z0-9]/g, '').toUpperCase().slice(0, 6);
  return clean.length > 4 ? `${clean.slice(0, 4)}-${clean.slice(4)}` : clean;
}

function pingTone(ping: number): 'ok' | 'warn' | 'bad' {
  if (ping > 300) return 'bad';
  if (ping > 150) return 'warn';
  return 'ok';
}

/* ============================================================
   局部小组件
   ============================================================ */

function PingCell({ server, pinging, onPing }: { server: ServerEntry; pinging: boolean; onPing: () => void }) {
  if (pinging || server.status === 'checking') {
    return (
      <span className="srv-ping" data-tone="checking">
        <RefreshCw size={11} className="srv-spin" />
        检测中
      </span>
    );
  }
  const label = server.ping == null ? '— ms' : `${server.ping}ms`;
  return (
    <button
      type="button"
      className="srv-ping srv-ping--btn"
      data-tone={server.ping == null ? 'muted' : pingTone(server.ping)}
      title="重新检测延迟"
      onClick={(e) => {
        e.stopPropagation();
        onPing();
      }}
    >
      <Signal size={11} />
      {label}
    </button>
  );
}

function AvatarSlot({ server, index }: { server: ServerEntry; index: number }) {
  if (server.icon) {
    return <img className="srv-avatar" src={server.icon} alt="" draggable={false} />;
  }
  return (
    <Tile tone={TILE_TONES[index % TILE_TONES.length]} size={32}>
      <span className="srv-initial">{initialOf(server.name)}</span>
    </Tile>
  );
}

/* ============================================================
   页面
   ============================================================ */

type EditorState = { mode: 'add' } | { mode: 'edit'; server: ServerEntry };

export function ServersPage({ tab }: { tab?: string }) {
  const activeTab = tab === 'join' ? 'join' : 'servers';
  const { navigate } = useRouter();
  const { launch, confirm } = useDialogs();
  const { servers, setServers, instances, activeInstance, activeInstanceId } = useApp();
  const toast = useToast();

  const [selectedId, setSelectedId] = useState<string | undefined>(servers[0]?.id);
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState('all');
  const [pinging, setPinging] = useState<Record<string, boolean>>({});
  const [refreshingAll, setRefreshingAll] = useState(false);
  const [instancePick, setInstancePick] = useState<Record<string, string>>({});

  const [editor, setEditor] = useState<EditorState | null>(null);
  const [form, setForm] = useState({ name: '', address: '', instanceId: '' });
  const [saving, setSaving] = useState(false);

  /* ---------- 联机标签的本地状态 ---------- */
  const [modeModal, setModeModal] = useState<JoinModeId | null>(null);
  const [frp, setFrp] = useState({ name: '我的生存世界', port: '25565', node: 'frp-sea.con:7000', token: '' });
  const [voxState, setVoxState] = useState<'creating' | 'ready'>('creating');
  const [voxCode, setVoxCode] = useState('');
  const [room, setRoom] = useState<RoomState | null>({
    code: DEMO_ROOM_CODE,
    status: 'online',
    players: DEMO_PLAYERS,
  });
  const [joinCode, setJoinCode] = useState('');
  const [joinInstanceId, setJoinInstanceId] = useState(activeInstanceId ?? instances[0]?.id ?? '');

  /* ---------- 选中项 / 过滤 ---------- */
  const selected = useMemo(() => servers.find((s) => s.id === selectedId), [servers, selectedId]);

  useEffect(() => {
    if (!servers.length) {
      if (selectedId) setSelectedId(undefined);
      return;
    }
    if (!selectedId || !servers.some((s) => s.id === selectedId)) {
      setSelectedId(servers[0].id);
    }
  }, [servers, selectedId]);

  const onlineCount = servers.filter((s) => s.status === 'online').length;
  const favoriteCount = servers.filter((s) => s.favorite).length;

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return servers.filter((s) => {
      if (filter === 'favorite' && !s.favorite) return false;
      if (filter === 'online' && s.status !== 'online') return false;
      if (!q) return true;
      return s.name.toLowerCase().includes(q) || serverAddress(s).toLowerCase().includes(q);
    });
  }, [servers, filter, query]);

  const instanceFor = useCallback(
    (server: ServerEntry): string =>
      instancePick[server.id] ?? server.instanceId ?? activeInstanceId ?? instances[0]?.id ?? '',
    [instancePick, activeInstanceId, instances]
  );

  /* ---------- 通用反馈 ---------- */
  const copyText = useCallback(
    async (text: string, okText: string) => {
      try {
        if (navigator.clipboard?.writeText) {
          await navigator.clipboard.writeText(text);
        } else {
          /* 部分环境（如未启用安全上下文的窗口）没有 Clipboard API，退回 execCommand */
          const el = document.createElement('textarea');
          el.value = text;
          el.style.position = 'fixed';
          el.style.opacity = '0';
          document.body.appendChild(el);
          el.select();
          const ok = document.execCommand('copy');
          document.body.removeChild(el);
          if (!ok) throw new Error('copy failed');
        }
        toast.push(okText);
      } catch {
        toast.push('复制失败，请手动选中文本复制', 'error');
      }
    },
    [toast]
  );

  /* ---------- 服务器操作 ---------- */
  const pingOne = useCallback(
    async (id: string) => {
      setPinging((prev) => ({ ...prev, [id]: true }));
      setServers((prev) => prev.map((s) => (s.id === id ? { ...s, status: 'checking' } : s)));
      try {
        const next = await api.servers.ping(id);
        setServers((prev) => prev.map((s) => (s.id === id ? next : s)));
      } catch {
        toast.push('服务器无响应，请稍后重试', 'error');
        setServers((prev) => prev.map((s) => (s.id === id ? { ...s, status: 'offline' } : s)));
      } finally {
        setPinging((prev) => ({ ...prev, [id]: false }));
      }
    },
    [setServers, toast]
  );

  const refreshAll = useCallback(async () => {
    setRefreshingAll(true);
    setServers((prev) => prev.map((s) => (s.status === 'offline' ? s : { ...s, status: 'checking' })));
    try {
      const list = await api.servers.pingAll();
      setServers(list);
      const online = list.filter((s) => s.status === 'online').length;
      toast.push(`已刷新 ${list.length} 个服务器，${online} 个在线`);
    } catch {
      toast.push('刷新失败，请检查网络后重试', 'error');
      setServers((prev) => prev.map((s) => (s.status === 'checking' ? { ...s, status: 'unknown' } : s)));
    } finally {
      setRefreshingAll(false);
    }
  }, [setServers, toast]);

  const toggleFavorite = useCallback(
    async (server: ServerEntry) => {
      try {
        const next = await api.servers.update(server.id, { favorite: !server.favorite });
        setServers((prev) => prev.map((s) => (s.id === server.id ? next : s)));
        toast.push(next.favorite ? `已收藏「${next.name}」` : `已取消收藏「${next.name}」`, 'info');
      } catch {
        toast.push('操作失败，请稍后重试', 'error');
      }
    },
    [setServers, toast]
  );

  const enterServer = useCallback(
    (server: ServerEntry) => {
      const instanceId = instanceFor(server);
      if (!instanceId) {
        toast.push('请先创建一个游戏实例', 'error');
        return;
      }
      void launch(instanceId, serverAddress(server));
    },
    [instanceFor, launch, toast]
  );

  const removeServer = useCallback(
    async (server: ServerEntry) => {
      const ok = await confirm({
        title: '删除服务器',
        desc: `确定从列表中移除「${server.name}」吗？不会影响游戏实例与存档。`,
        okText: '删除',
        danger: true,
      });
      if (!ok) return;
      try {
        await api.servers.remove(server.id);
        setServers((prev) => prev.filter((s) => s.id !== server.id));
        toast.push(`已删除「${server.name}」`, 'info');
      } catch {
        toast.push('删除失败，请稍后重试', 'error');
      }
    },
    [confirm, setServers, toast]
  );

  /* ---------- 添加 / 编辑 ---------- */
  const openAdd = () => {
    setForm({ name: '', address: '', instanceId: activeInstanceId ?? instances[0]?.id ?? '' });
    setEditor({ mode: 'add' });
  };

  const openEdit = (server: ServerEntry) => {
    setForm({
      name: server.name,
      address: serverAddress(server),
      instanceId: server.instanceId ?? activeInstanceId ?? instances[0]?.id ?? '',
    });
    setEditor({ mode: 'edit', server });
  };

  const saveEditor = async () => {
    if (!editor) return;
    const name = form.name.trim();
    const address = form.address.trim();
    if (!name) {
      toast.push('请填写服务器名称', 'error');
      return;
    }
    if (!address) {
      toast.push('请填写服务器地址', 'error');
      return;
    }
    setSaving(true);
    try {
      if (editor.mode === 'edit') {
        const updated = await api.servers.update(editor.server.id, {
          name,
          address,
          instanceId: form.instanceId || undefined,
        });
        setServers((prev) => prev.map((s) => (s.id === updated.id ? updated : s)));
        toast.push(`已保存「${name}」，正在重新识别…`);
        setEditor(null);
        void pingOne(updated.id);
      } else {
        const added = await api.servers.add({ name, address, instanceId: form.instanceId || undefined });
        setServers((prev) => [added, ...prev]);
        setSelectedId(added.id);
        setEditor(null);
        toast.push(`已添加「${name}」，正在识别服务器…`);
        void pingOne(added.id);
      }
    } catch {
      toast.push('保存失败，请检查地址格式（host 或 host:port）', 'error');
    } finally {
      setSaving(false);
    }
  };

  /* ---------- 联机：房间 ---------- */
  const openMode = (id: JoinModeId) => {
    setModeModal(id);
  };

  useEffect(() => {
    if (modeModal !== 'voxlink') return;
    setVoxState('creating');
    setVoxCode('');
    const timer = setTimeout(() => {
      setVoxCode(randomRoomCode());
      setVoxState('ready');
    }, 1500);
    return () => clearTimeout(timer);
  }, [modeModal]);

  const useVoxRoom = () => {
    const code = voxCode || randomRoomCode();
    /* 房主先进房，状态为「等待中」；好友加入后即变为在线 */
    setRoom({ code, status: 'waiting', players: [DEMO_PLAYERS[0]] });
    setJoinCode(formatRoomCode(code));
    setModeModal(null);
    toast.push(`房间已创建，正在等待好友加入（房间码 ${formatRoomCode(code)}）`);
  };

  const inviteFriend = () => {
    if (!room) return;
    void copyText(
      `来 Lively Craft 一起联机！房间码 ${formatRoomCode(room.code)}，在启动器「服务器 → 联机」输入即可加入。`,
      '邀请文案已复制，发给好友即可'
    );
  };

  const closeRoom = async () => {
    const ok = await confirm({
      title: '关闭房间',
      desc: '关闭后房间码立即失效，好友将无法再加入。已连接的玩家会被断开。',
      okText: '关闭房间',
      danger: true,
    });
    if (!ok) return;
    setRoom(null);
    toast.push('房间已关闭', 'info');
  };

  const joinRoom = () => {
    const code = joinCode.replace(/[^a-zA-Z0-9]/g, '').toUpperCase();
    if (code.length < 6) {
      toast.push('请输入完整的 6 位房间码', 'error');
      return;
    }
    if (code !== (room?.code ?? '') && code !== FRIEND_ROOM_CODE) {
      toast.push('房间不存在或已关闭', 'error');
      return;
    }
    if (!joinInstanceId) {
      toast.push('请先选择一个启动实例', 'error');
      return;
    }
    toast.push('正在通过房间码进入世界…', 'info');
    void launch(joinInstanceId);
  };

  const createTunnel = () => {
    if (!frp.name.trim()) {
      toast.push('请填写隧道名称', 'error');
      return;
    }
    const port = Number(frp.port);
    if (!Number.isFinite(port) || port < 1 || port > 65535) {
      toast.push('本地端口需为 1–65535 之间的数字', 'error');
      return;
    }
    setModeModal(null);
    toast.push(`隧道「${frp.name}」已创建，节点 ${frp.node}`);
  };

  const openTerracottaDocs = () => {
    void api.shell.openExternal('https://github.com/burningtnt/Terracotta');
    toast.push('已在浏览器打开陶瓦联机文档', 'info');
  };

  /* ---------- 详情实例下拉 ---------- */
  const detailInstanceId = selected ? instanceFor(selected) : '';
  const pickInstance = (instanceId: string) => {
    if (!selected) return;
    setInstancePick((prev) => ({ ...prev, [selected.id]: instanceId }));
    setServers((prev) => prev.map((s) => (s.id === selected.id ? { ...s, instanceId } : s)));
    void api.servers.update(selected.id, { instanceId });
  };

  /* 详情卡 banner：只使用服务器自身的图标（无图标时显示渐变底） */
  const banner = selected?.icon ?? null;

  /* ============================================================
     渲染
     ============================================================ */

  const headActions =
    activeTab === 'servers' ? (
      <>
        <Button
          variant="secondary"
          icon={<RefreshCw size={15} className={refreshingAll ? 'srv-spin' : undefined} />}
          onClick={() => void refreshAll()}
          disabled={refreshingAll}
        >
          {refreshingAll ? '刷新中…' : '刷新全部'}
        </Button>
        <Button variant="primary" icon={<Plus size={15} />} onClick={openAdd}>
          添加服务器
        </Button>
      </>
    ) : (
      <Badge tone="green" dot>
        联机服务正常
      </Badge>
    );

  return (
    <div className="page page-enter srv">
      <PageHead eyebrow="SERVERS" title="服务器" desc="识别服务器，一键进入" actions={headActions} />

      {activeTab === 'servers' ? (
        <div className="srv-layout">
          {/* ---------------- 左侧：服务器列表 ---------------- */}
          <Card className="srv-listpanel">
            <div className="srv-toolbar">
              <SearchInput value={query} onChange={setQuery} placeholder="搜索名称或地址" />
              <Segmented
                items={[
                  { id: 'all', label: <>全部<span className="srv-count">{servers.length}</span></> },
                  { id: 'favorite', label: <>收藏<span className="srv-count">{favoriteCount}</span></> },
                  { id: 'online', label: <>在线<span className="srv-count">{onlineCount}</span></> },
                ]}
                value={filter}
                onChange={setFilter}
              />
            </div>
            <div className="srv-list">
              {filtered.map((server, index) => {
                const isChecking = !!pinging[server.id] || server.status === 'checking';
                return (
                  <div
                    key={server.id}
                    className="srv-row"
                    data-active={server.id === selectedId}
                    role="button"
                    tabIndex={0}
                    onClick={() => setSelectedId(server.id)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        setSelectedId(server.id);
                      }
                    }}
                  >
                    <span className="srv-dot" data-status={isChecking ? 'checking' : server.status} />
                    <AvatarSlot server={server} index={index} />
                    <div className="srv-row__main">
                      <div className="srv-row__title">
                        <span className="srv-row__name truncate">{server.name}</span>
                        {server.version && <Badge className="srv-row__ver">{shortVersion(server.version)}</Badge>}
                      </div>
                      <div className="srv-row__meta">
                        <span className="mono truncate">{serverAddress(server)}</span>
                        <span className="srv-row__sep" />
                        <span className="srv-row__motd truncate">{stripMotd(server.motd) || '暂无 MOTD 信息'}</span>
                      </div>
                    </div>
                    <div className="srv-row__right">
                      <span className="srv-players">
                        <Users size={12} />
                        {server.playersOnline ?? 0} / {server.playersMax ?? '?'}
                      </span>
                      <PingCell server={server} pinging={isChecking} onPing={() => void pingOne(server.id)} />
                      <IconButton
                        className="srv-star"
                        icon={<Star size={14} fill={server.favorite ? 'currentColor' : 'none'} />}
                        label={server.favorite ? '取消收藏' : '收藏服务器'}
                        active={!!server.favorite}
                        onClick={(e) => {
                          e.stopPropagation();
                          void toggleFavorite(server);
                        }}
                      />
                      <Button
                        variant="soft"
                        size="sm"
                        icon={<Play size={12} fill="currentColor" />}
                        onClick={(e) => {
                          e.stopPropagation();
                          enterServer(server);
                        }}
                      >
                        进入
                      </Button>
                    </div>
                  </div>
                );
              })}
              {!filtered.length && (
                <EmptyState
                  icon={<Globe2 size={20} />}
                  title={servers.length ? '没有匹配的服务器' : '还没有添加服务器'}
                  desc={
                    servers.length
                      ? '换个名称或地址试试，也可以切换筛选条件。'
                      : '添加常用服务器后，启动器会自动识别版本、人数与延迟。'
                  }
                  action={
                    servers.length ? (
                      <Button
                        variant="secondary"
                        size="sm"
                        onClick={() => {
                          setQuery('');
                          setFilter('all');
                        }}
                      >
                        清除筛选
                      </Button>
                    ) : (
                      <Button variant="primary" size="sm" icon={<Plus size={14} />} onClick={openAdd}>
                        添加服务器
                      </Button>
                    )
                  }
                />
              )}
            </div>
          </Card>

          {/* ---------------- 右侧：选中详情 ---------------- */}
          <aside className="srv-detailwrap">
            {selected ? (
              <Card className="srv-detail">
                <div className="srv-banner" data-empty={!banner}>
                  {banner && <img src={banner} alt="" draggable={false} />}
                  <div className="srv-banner__veil" />
                  <div className="srv-banner__status">
                    <Badge tone={STATUS_META[selected.status].tone} dot>
                      {STATUS_META[selected.status].label}
                    </Badge>
                  </div>
                  <div className="srv-banner__tile">
                    <Tile tone="accent" size={40}>
                      <span className="srv-initial">{initialOf(selected.name)}</span>
                    </Tile>
                  </div>
                </div>

                <div className="srv-detail__body">
                  <div className="srv-detail__titlerow">
                    <div className="grow" style={{ minWidth: 0 }}>
                      <div className="srv-detail__name truncate">{selected.name}</div>
                      <button
                        className="srv-addr"
                        title="复制服务器地址"
                        onClick={() => void copyText(serverAddress(selected), '服务器地址已复制')}
                      >
                        <span className="mono truncate">{serverAddress(selected)}</span>
                        <Copy size={12} />
                      </button>
                    </div>
                    <IconButton
                      className="srv-star"
                      icon={<Star size={15} fill={selected.favorite ? 'currentColor' : 'none'} />}
                      label={selected.favorite ? '取消收藏' : '收藏服务器'}
                      active={!!selected.favorite}
                      onClick={() => void toggleFavorite(selected)}
                    />
                  </div>

                  <p className="srv-motd">{stripMotd(selected.motd) || '该服务器没有提供 MOTD。'}</p>

                  <div className="srv-stats">
                    <div className="srv-stat">
                      <div className="srv-stat__label">状态</div>
                      <div className="srv-stat__value" data-status={selected.status}>
                        {selected.status === 'checking' ? '检测中…' : STATUS_META[selected.status].label}
                      </div>
                    </div>
                    <div className="srv-stat">
                      <div className="srv-stat__label">版本</div>
                      <div className="srv-stat__value mono truncate">{selected.version ?? '未知'}</div>
                    </div>
                    <div className="srv-stat">
                      <div className="srv-stat__label">在线人数</div>
                      <div className="srv-stat__value mono">
                        {selected.playersOnline ?? 0}
                        <span className="dim"> / {selected.playersMax ?? '?'}</span>
                      </div>
                    </div>
                    <div className="srv-stat">
                      <div className="srv-stat__label">延迟</div>
                      <div className="srv-stat__value mono">
                        {selected.ping != null ? `${selected.ping} ms` : '—'}
                      </div>
                    </div>
                  </div>

                  {selected.authlibUrl && (
                    <Notice tone="info" icon={<ShieldCheck size={15} />}>
                      该服务器需要外置登录，启动时会自动注入 authlib-injector
                      <div className="srv-authlib mono">{selected.authlibUrl}</div>
                    </Notice>
                  )}

                  <label className="srv-field">
                    <span>启动实例</span>
                    <select className="select" value={detailInstanceId} onChange={(e) => pickInstance(e.target.value)}>
                      {!instances.length && <option value="">暂无实例，请先创建一个实例</option>}
                      {instances.map((inst) => (
                        <option key={inst.id} value={inst.id}>
                          {inst.name} · {inst.version}
                        </option>
                      ))}
                    </select>
                  </label>

                  <div className="srv-detail__actions">
                    <Button
                      variant="primary"
                      block
                      icon={<Play size={15} fill="currentColor" />}
                      onClick={() => enterServer(selected)}
                    >
                      一键进入
                    </Button>
                    <div className="srv-detail__subactions">
                      <Button variant="secondary" icon={<Pencil size={14} />} onClick={() => openEdit(selected)}>
                        编辑
                      </Button>
                      <Button variant="danger" icon={<Trash2 size={14} />} onClick={() => void removeServer(selected)}>
                        删除
                      </Button>
                    </div>
                  </div>
                </div>
              </Card>
            ) : (
              <Card className="srv-detail srv-detail--empty">
                <EmptyState
                  icon={<Globe2 size={22} />}
                  title="选择左侧服务器"
                  desc="选中服务器后可以查看完整 MOTD、在线人数与延迟，并一键进入。"
                />
              </Card>
            )}

            {activeInstance && selected && (
              <div className="srv-detail__tip">
                <Info size={13} />
                <span>
                  使用「{instances.find((i) => i.id === detailInstanceId)?.name ?? activeInstance.name}」进入，地址会作为
                  <span className="mono"> --server </span>
                  参数传入。
                </span>
              </div>
            )}
          </aside>
        </div>
      ) : (
        /* ---------------- 联机标签 ---------------- */
        <div className="srv-join">
          <div className="srv-modes">
            {JOIN_MODES.map((mode) => (
              <Card
                key={mode.id}
                pad
                hover
                className="srv-mode"
                role="button"
                tabIndex={0}
                onClick={() => openMode(mode.id)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    openMode(mode.id);
                  }
                }}
              >
                <div className="srv-mode__head">
                  <Tile tone={mode.tone} size={38}>
                    <Icon as={mode.icon} size={18} />
                  </Tile>
                  <ArrowRight size={15} className="srv-mode__arrow" />
                </div>
                <div className="srv-mode__title">{mode.title}</div>
                <p className="srv-mode__desc">{mode.desc}</p>
                <div className="srv-mode__badges">
                  {mode.badges.map((badge) => (
                    <Badge key={badge} tone="outline">
                      {badge}
                    </Badge>
                  ))}
                </div>
                <Button
                  variant={mode.id === 'voxlink' ? 'primary' : 'secondary'}
                  size="sm"
                  block
                  icon={
                    mode.id === 'frp' ? <Network size={14} /> : mode.id === 'voxlink' ? <Radio size={14} /> : <Boxes size={14} />
                  }
                >
                  {mode.action}
                </Button>
                <div className="srv-mode__foot">{mode.foot}</div>
              </Card>
            ))}
          </div>

          <div className="srv-room">
            {/* 我的房间 */}
            <Card pad className="srv-roomcard">
              <div className="srv-cardhead">
                <div className="row" style={{ gap: 8 }}>
                  <Tile tone="blue" size={30}>
                    <Icon as={Radio} size={15} />
                  </Tile>
                  <span className="srv-cardtitle">我的房间</span>
                </div>
                {room ? (
                  <Badge tone={room.status === 'online' ? 'green' : 'default'} dot>
                    {room.status === 'online' ? '在线' : '等待中'}
                  </Badge>
                ) : (
                  <Badge tone="outline">未创建</Badge>
                )}
              </div>

              {room ? (
                <>
                  <div className="srv-roomcode">
                    <div className="srv-roomcode__value mono">{formatRoomCode(room.code)}</div>
                    <div className="srv-roomcode__hint">把房间码发给好友，在右侧输入即可加入</div>
                  </div>

                  <div className="srv-roomplayers">
                    <div className="srv-subhead">
                      <span>在线玩家</span>
                      <span className="dim">{room.players.length} 人</span>
                    </div>
                    {room.players.map((player) => (
                      <div key={player.id} className="srv-player">
                        <SkinAvatar src={player.avatar} size={28} />
                        <span className="srv-player__name grow truncate">
                          {player.name}
                          {player.host && (
                            <Badge tone="accent">
                              <Crown size={10} />
                              房主
                            </Badge>
                          )}
                        </span>
                        <span className="srv-ping" data-tone={pingTone(player.ping)}>
                          <Signal size={11} />
                          {player.ping}ms
                        </span>
                      </div>
                    ))}
                  </div>

                  <div className="srv-roomactions">
                    <Button
                      variant="secondary"
                      size="sm"
                      icon={<Copy size={13} />}
                      onClick={() => void copyText(formatRoomCode(room.code), '房间码已复制')}
                    >
                      复制房间码
                    </Button>
                    <Button variant="ghost" size="sm" icon={<Share2 size={13} />} onClick={inviteFriend}>
                      邀请好友
                    </Button>
                    <Button variant="danger" size="sm" icon={<DoorOpen size={13} />} onClick={() => void closeRoom()}>
                      关闭房间
                    </Button>
                  </div>
                </>
              ) : (
                <div className="srv-roomempty">
                  <EmptyState
                    icon={<Radio size={20} />}
                    title="还没有创建房间"
                    desc="选择一种联机方式创建房间，或直接在右侧输入好友分享的房间码。"
                  />
                  <Button
                    variant="primary"
                    icon={<Plus size={14} />}
                    onClick={() => openMode('voxlink')}
                    style={{ alignSelf: 'center' }}
                  >
                    创建 VoxLink 房间
                  </Button>
                </div>
              )}
            </Card>

            {/* 加入房间 */}
            <Card pad className="srv-joincard">
              <div className="srv-cardhead">
                <div className="row" style={{ gap: 8 }}>
                  <Tile tone="accent" size={30}>
                    <Icon as={Link2} size={15} />
                  </Tile>
                  <span className="srv-cardtitle">加入房间</span>
                </div>
                <Badge tone="outline">免公网 IP</Badge>
              </div>

              <label className="srv-field">
                <span>6 位房间码</span>
                <input
                  className="input srv-codeinput mono"
                  value={formatRoomCode(joinCode)}
                  placeholder="例如 K7Q2-P4"
                  maxLength={7}
                  onChange={(e) => setJoinCode(e.target.value.replace(/[^a-zA-Z0-9]/g, '').toUpperCase().slice(0, 6))}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') joinRoom();
                  }}
                />
                <span className="srv-form__hint">不区分大小写，输入时会自动分组显示</span>
              </label>

              <label className="srv-field">
                <span>启动实例</span>
                <select className="select" value={joinInstanceId} onChange={(e) => setJoinInstanceId(e.target.value)}>
                  {!instances.length && <option value="">暂无实例，请先创建一个实例</option>}
                  {instances.map((inst) => (
                    <option key={inst.id} value={inst.id}>
                      {inst.name} · {inst.version}
                    </option>
                  ))}
                </select>
              </label>

              <Button variant="primary" block icon={<ArrowRight size={15} />} onClick={joinRoom}>
                加入房间
              </Button>
              <div className="srv-joinnote">
                加入后会以「{instances.find((i) => i.id === joinInstanceId)?.name ?? activeInstance?.name ?? '当前实例'}」启动，
                模组需与房主保持一致。
              </div>
            </Card>
          </div>

          <div className="srv-cross">
            <div className="row" style={{ gap: 6 }}>
              <Badge tone="accent">跨启动器</Badge>
              <Badge tone="outline">HMCL</Badge>
              <Badge tone="outline">PCL CE</Badge>
            </div>
            <span className="srv-cross__text">支持与 HMCL、PCL CE 一起联机，房间信息可一键复制给好友</span>
          </div>
        </div>
      )}

      {/* ---------------- 添加 / 编辑服务器 ---------------- */}
      <Modal
        open={editor !== null}
        onClose={() => setEditor(null)}
        width={520}
        title={editor?.mode === 'edit' ? '编辑服务器' : '添加服务器'}
        desc="支持域名或 IP，可带端口；保存后会自动识别版本、人数与延迟。"
        footer={
          <>
            <Button variant="ghost" onClick={() => setEditor(null)}>
              取消
            </Button>
            <Button variant="primary" onClick={() => void saveEditor()} disabled={saving}>
              {saving ? '保存中…' : editor?.mode === 'edit' ? '保存修改' : '添加服务器'}
            </Button>
          </>
        }
      >
        <div className="srv-form">
          <label className="srv-form__field">
            <span>服务器名称</span>
            <input
              className="input"
              value={form.name}
              placeholder="例如：雪山生存 / 好友的创造服"
              onChange={(e) => setForm((f) => ({ ...f, name: e.target.value }))}
            />
          </label>
          <label className="srv-form__field">
            <span>服务器地址</span>
            <input
              className="input mono"
              value={form.address}
              placeholder="play.example.com 或 play.example.com:25565"
              onChange={(e) => setForm((f) => ({ ...f, address: e.target.value }))}
            />
            <span className="srv-form__hint">支持 host 或 host:port，省略端口时按 25565 处理</span>
          </label>
          <label className="srv-form__field">
            <span>启动实例</span>
            <select
              className="select"
              value={form.instanceId}
              onChange={(e) => setForm((f) => ({ ...f, instanceId: e.target.value }))}
            >
              <option value="">使用当前实例（{activeInstance?.name ?? '未选择'}）</option>
              {instances.map((inst) => (
                <option key={inst.id} value={inst.id}>
                  {inst.name} · {inst.version}
                </option>
              ))}
            </select>
          </label>
        </div>
      </Modal>

      {/* ---------------- FRP 隧道 ---------------- */}
      <Modal
        open={modeModal === 'frp'}
        onClose={() => setModeModal(null)}
        width={540}
        title="创建 FRP 隧道"
        desc="把本地开放的端口映射到公网节点，好友填入节点地址即可进入。"
        footer={
          <>
            <Button variant="ghost" onClick={() => setModeModal(null)}>
              取消
            </Button>
            <Button
              variant="secondary"
              icon={<ExternalLink size={14} />}
              onClick={() => void api.shell.openExternal('https://github.com/fatedier/frp/releases')}
            >
              下载 frpc
            </Button>
            <Button variant="primary" icon={<Zap size={14} />} onClick={createTunnel}>
              创建隧道
            </Button>
          </>
        }
      >
        <div className="srv-form">
          <div className="srv-form__grid">
            <label className="srv-form__field">
              <span>隧道名称</span>
              <input
                className="input"
                value={frp.name}
                placeholder="例如：我的生存世界"
                onChange={(e) => setFrp((f) => ({ ...f, name: e.target.value }))}
              />
            </label>
            <label className="srv-form__field">
              <span>本地端口</span>
              <input
                className="input mono"
                value={frp.port}
                inputMode="numeric"
                placeholder="25565"
                onChange={(e) => setFrp((f) => ({ ...f, port: e.target.value }))}
              />
            </label>
          </div>
          <label className="srv-form__field">
            <span>节点地址</span>
            <input
              className="input mono"
              value={frp.node}
              placeholder="frp-sea.con:7000"
              onChange={(e) => setFrp((f) => ({ ...f, node: e.target.value }))}
            />
            <span className="srv-form__hint">好友进入服务器时填写节点的公网地址与映射端口</span>
          </label>
          <label className="srv-form__field">
            <span>Token</span>
            <input
              className="input mono"
              type="password"
              value={frp.token}
              placeholder="节点鉴权 Token（可留空）"
              onChange={(e) => setFrp((f) => ({ ...f, token: e.target.value }))}
            />
          </label>
          <Notice tone="warn" icon={<Info size={15} />}>
            创建隧道前需要在本机运行 frpc。下载后把 frpc.exe 放到启动器目录，或加入 PATH；隧道启动失败时请先在终端里手动运行一次以确认配置。
          </Notice>
        </div>
      </Modal>

      {/* ---------------- VoxLink 房间 ---------------- */}
      <Modal
        open={modeModal === 'voxlink'}
        onClose={() => setModeModal(null)}
        width={500}
        title="创建 VoxLink 房间"
        desc="生成 6 位房间码，好友输入后直连；20 秒未连通会自动切换到 TURN 中继。"
        footer={
          voxState === 'ready' ? (
            <>
              <Button variant="ghost" onClick={() => setModeModal(null)}>
                取消
              </Button>
              <Button variant="primary" icon={<Check size={14} />} onClick={useVoxRoom}>
                使用此房间
              </Button>
            </>
          ) : (
            <Button variant="ghost" onClick={() => setModeModal(null)}>
              取消
            </Button>
          )
        }
      >
        {voxState === 'creating' ? (
          <div className="srv-voxwait">
            <Loader2 size={22} className="srv-spin" />
            <div>正在连接 VoxLink 节点…</div>
            <div className="muted">正在申请房间码并探测直连线路</div>
          </div>
        ) : (
          <div className="srv-voxready">
            <div className="srv-roomcode__value mono">{formatRoomCode(voxCode)}</div>
            <div className="muted">房间码有效期 30 分钟，关闭房间后立即失效</div>
            <div className="row" style={{ gap: 8 }}>
              <Badge tone="green" dot>
                直连可用
              </Badge>
              <Badge tone="outline">TURN 已就绪</Badge>
            </div>
            <Button
              variant="secondary"
              size="sm"
              icon={<Copy size={13} />}
              onClick={() => void copyText(formatRoomCode(voxCode), '房间码已复制')}
            >
              复制房间码
            </Button>
          </div>
        )}
      </Modal>

      {/* ---------------- 陶瓦联机 ---------------- */}
      <Modal
        open={modeModal === 'terracotta'}
        onClose={() => setModeModal(null)}
        width={540}
        title="陶瓦联机"
        desc="独立开源、开箱即用的联机方案，适合使用官方工具和 API 的玩家。"
        footer={
          <>
            <Button variant="ghost" onClick={() => setModeModal(null)}>
              关闭
            </Button>
            <Button variant="primary" icon={<ExternalLink size={14} />} onClick={openTerracottaDocs}>
              打开文档
            </Button>
          </>
        }
      >
        <div className="srv-steps">
          <div className="srv-step">
            <span className="srv-step__no">01</span>
            <div>
              <b>安装陶瓦插件</b>
              <p>在服务端或房主的世界安装陶瓦插件，同意 EULA 后启动一次，插件会生成联机配置。</p>
            </div>
          </div>
          <div className="srv-step">
            <span className="srv-step__no">02</span>
            <div>
              <b>开启联机会话</b>
              <p>在游戏内输入 /terracotta open 创建会话，把生成的房间信息复制给好友。</p>
            </div>
          </div>
          <div className="srv-step">
            <span className="srv-step__no">03</span>
            <div>
              <b>好友加入</b>
              <p>好友在启动器里粘贴房间信息即可自动配置隧道，HMCL 与 PCL CE 玩家同样适用。</p>
            </div>
          </div>
        </div>
        <button className="srv-doclink" onClick={openTerracottaDocs}>
          <KeyRound size={13} />
          查看陶瓦联机官方文档
          <ExternalLink size={12} />
        </button>
        <Notice tone="info" icon={<Info size={15} />}>
          陶瓦联机由社区独立维护，不依赖启动器账号体系；需要 Java 17 及以上运行环境。
        </Notice>
      </Modal>
    </div>
  );
}
