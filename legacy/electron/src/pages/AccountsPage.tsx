import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  ArrowLeft,
  Check,
  CheckCircle2,
  ChevronRight,
  Copy,
  ExternalLink,
  Gamepad2,
  ImagePlus,
  Info,
  KeyRound,
  Loader2,
  MoreHorizontal,
  Palette,
  Plus,
  RefreshCw,
  ShieldCheck,
  Trash2,
  Upload,
  UserRound,
} from 'lucide-react';
import { useApp } from '../state/app';
import { useDialogs } from '../components/dialogs';
import {
  api,
  Badge,
  Button,
  Card,
  EmptyState,
  Icon,
  Modal,
  Notice,
  PageHead,
  Progress,
  SectionHead,
  Segmented,
  SkinAvatar,
  Tile,
  useToast,
} from '../components/ui';
import type { Tone } from '../components/ui';
import type { Account, AccountType, SkinRecord, SkinSource } from '../shared/types';
import { formatRelative } from '../shared/format';
import { SkinFigure } from '../components/skin';
import './AccountsPage.css';

/* ======================= 常量与工具 ======================= */

type Method = 'offline' | 'microsoft' | 'thirdparty';
type Step = 'choose' | 'form' | 'done';
type SkinFilter = 'all' | 'local' | 'official' | 'market';
type MsState =
  | { phase: 'idle' }
  | { phase: 'starting' }
  | { phase: 'waiting'; userCode: string; verificationUri: string; deviceCode: string; expiresAt: number }
  | { phase: 'error'; message: string };

const USERNAME_RE = /^[A-Za-z0-9_]{2,16}$/;
const TP_DEFAULT = { apiBase: 'https://littleskin.cn/api/yggdrasil', username: '', password: '' };
const STEPS = ['选择方式', '填写信息', '完成'];

const TYPE_META: Record<AccountType, { label: string; tone: Tone }> = {
  microsoft: { label: '正版', tone: 'green' },
  offline: { label: '离线', tone: 'default' },
  thirdparty: { label: '第三方', tone: 'blue' },
};

const SOURCE_META: Record<SkinSource, { label: string; tone: Tone }> = {
  local: { label: '本地', tone: 'default' },
  imported: { label: '导入', tone: 'accent' },
  official: { label: '官方', tone: 'blue' },
  market: { label: '市场', tone: 'purple' },
};

const SKIN_FILTERS: { id: SkinFilter; label: string }[] = [
  { id: 'all', label: '全部' },
  { id: 'local', label: '本地' },
  { id: 'official', label: '官方' },
  { id: 'market', label: '市场' },
];

const METHODS: {
  id: Method;
  title: string;
  desc: string;
  tone: 'accent' | 'green' | 'blue' | 'purple';
  icon: React.ElementType;
}[] = [
  {
    id: 'offline',
    title: '离线账户',
    desc: '使用本地用户名直接进入游戏，无需联网验证，适合单人与整合包测试',
    tone: 'accent',
    icon: Gamepad2,
  },
  {
    id: 'microsoft',
    title: '正版账户',
    desc: '通过 Microsoft 账户登录并获取皮肤头像，可进入开启了正版验证的服务器',
    tone: 'green',
    icon: ShieldCheck,
  },
  {
    id: 'thirdparty',
    title: '第三方账户',
    desc: '使用 LittleSkin 等外置认证服务器登录，适配 authlib-injector 服务器',
    tone: 'blue',
    icon: ExternalLink,
  },
];

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => {
    window.setTimeout(resolve, ms);
  });
}

function formatDay(ts?: number): string {
  if (!ts) return '长期';
  const d = new Date(ts);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}/${pad(d.getMonth() + 1)}/${pad(d.getDate())}`;
}

function clock(seconds: number): string {
  const safe = Math.max(0, seconds);
  const m = Math.floor(safe / 60);
  const s = safe % 60;
  return `${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
}

async function copyText(text: string): Promise<boolean> {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    /* 回退到 execCommand */
  }
  try {
    const el = document.createElement('textarea');
    el.value = text;
    el.style.position = 'fixed';
    el.style.opacity = '0';
    el.setAttribute('readonly', 'readonly');
    document.body.appendChild(el);
    el.select();
    const ok = document.execCommand('copy');
    document.body.removeChild(el);
    return ok;
  } catch {
    return false;
  }
}

function serverOf(acc: Account): string {
  if (acc.thirdParty?.serverName) return acc.thirdParty.serverName;
  const base = acc.thirdParty?.apiBase;
  if (base) {
    try {
      return new URL(base).host;
    } catch {
      return base;
    }
  }
  return '外置登录';
}

function typeLine(acc: Account): string {
  if (acc.type === 'microsoft') return '正版账户 · Microsoft';
  if (acc.type === 'offline') return '离线账户 · 本地用户名';
  return `第三方账户 · ${serverOf(acc)}`;
}

function tokenLine(acc: Account): string {
  if (acc.needsLogin) return '登录状态已失效，请重新登录';
  if (acc.type === 'offline') return '离线账户，无需令牌';
  if (acc.expiresAt) return `有效期至 ${formatDay(acc.expiresAt)}`;
  return '令牌长期有效';
}

/* ======================= 页面 ======================= */

export function AccountsPage({ tab }: { tab?: string }) {
  const { accounts, skins, settings, activeAccount, activeAccountId, setAccounts, setSkins, setActiveAccount } = useApp();
  const { confirm } = useDialogs();
  const { push } = useToast();

  const [selectedId, setSelectedId] = useState<string | undefined>(activeAccountId);
  const [menuFor, setMenuFor] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [skinsFilter, setSkinsFilter] = useState<SkinFilter>('all');
  const libRef = useRef<HTMLElement | null>(null);

  useEffect(() => {
    if (tab !== 'skins') return;
    const timer = setTimeout(() => libRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 140);
    return () => clearTimeout(timer);
  }, [tab]);

  const accountsRef = useRef<Account[]>(accounts);
  const skinsRef = useRef<SkinRecord[]>(skins);
  useEffect(() => {
    accountsRef.current = accounts;
  }, [accounts]);
  useEffect(() => {
    skinsRef.current = skins;
  }, [skins]);

  useEffect(() => {
    if (!accounts.some((a) => a.id === selectedId)) setSelectedId(accounts[0]?.id);
  }, [accounts, selectedId]);

  /* ---------- 添加账户 Modal 状态 ---------- */
  const [addOpen, setAddOpen] = useState(false);
  const [step, setStep] = useState<Step>('choose');
  const [method, setMethod] = useState<Method | null>(null);
  const [created, setCreated] = useState<Account | null>(null);
  const [offlineName, setOfflineName] = useState('');
  const [tp, setTp] = useState(TP_DEFAULT);
  const [formError, setFormError] = useState('');
  const [submitBusy, setSubmitBusy] = useState(false);
  const [ms, setMs] = useState<MsState>({ phase: 'idle' });
  const [msRemain, setMsRemain] = useState(0);

  /* ---------- 导入皮肤 Modal 状态 ---------- */
  const [importOpen, setImportOpen] = useState(false);
  const [importName, setImportName] = useState('深海旅人');
  const [importError, setImportError] = useState('');
  const [importBusy, setImportBusy] = useState(false);

  const mounted = useRef(true);
  const msRun = useRef<{ cancelled: boolean } | null>(null);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      if (msRun.current) msRun.current.cancelled = true;
    };
  }, []);

  /* ---------- 派生数据 ---------- */
  const selected = useMemo<Account | undefined>(
    () => accounts.find((a) => a.id === selectedId) ?? activeAccount ?? accounts[0],
    [accounts, selectedId, activeAccount]
  );

  const currentSkin = useMemo<SkinRecord | undefined>(() => {
    if (!selected) return undefined;
    return (
      skins.find((s) => s.accountId === selected.id) ??
      skins.find((s) => !!selected.skinUrl && s.texture === selected.skinUrl)
    );
  }, [skins, selected]);

  const shownSkins = useMemo(() => {
    if (skinsFilter === 'all') return skins;
    if (skinsFilter === 'local') return skins.filter((s) => s.source === 'local' || s.source === 'imported');
    return skins.filter((s) => s.source === skinsFilter);
  }, [skins, skinsFilter]);

  const msCount = accounts.filter((a) => a.type === 'microsoft').length;
  const stepIndex = step === 'choose' ? 0 : step === 'form' ? 1 : 2;

  /* ---------- 菜单外部点击关闭 ---------- */
  useEffect(() => {
    if (!menuFor) return;
    const onDown = () => setMenuFor(null);
    window.addEventListener('mousedown', onDown);
    return () => window.removeEventListener('mousedown', onDown);
  }, [menuFor]);

  /* ---------- 设备码倒计时 ---------- */
  useEffect(() => {
    if (ms.phase !== 'waiting') return;
    const id = window.setInterval(() => {
      setMsRemain((prev) => (prev > 0 ? prev - 1 : 0));
    }, 1000);
    return () => window.clearInterval(id);
  }, [ms.phase]);

  useEffect(() => {
    if (ms.phase === 'waiting' && msRemain === 0) {
      if (msRun.current) msRun.current.cancelled = true;
      msRun.current = null;
      setMs({ phase: 'error', message: '设备码已过期，请重新获取设备码。' });
    }
  }, [ms.phase, msRemain]);

  /* ======================= 账户操作 ======================= */

  const activate = (acc: Account) => {
    setMenuFor(null);
    setSelectedId(acc.id);
    setActiveAccount(acc.id);
    push(`已将「${acc.name}」设为当前账户`, 'ok');
  };

  const copyUuid = async (acc: Account) => {
    const ok = await copyText(acc.uuid);
    push(ok ? '已复制 UUID' : '复制失败，请手动选择', ok ? 'ok' : 'error');
  };

  const refreshAccount = async (acc: Account) => {
    setMenuFor(null);
    if (acc.type === 'offline') {
      push('离线账户无需刷新令牌', 'info');
      return;
    }
    setBusy(`refresh-${acc.id}`);
    try {
      const next = await api.accounts.refresh(acc.id);
      setAccounts(accountsRef.current.map((a) => (a.id === next.id ? next : a)));
      push(`「${next.name}」的令牌已刷新`, 'ok');
    } catch {
      push('刷新令牌失败，请重新登录该账户', 'error');
    } finally {
      setBusy(null);
    }
  };

  const removeAccount = async (acc: Account) => {
    setMenuFor(null);
    const ok = await confirm({
      title: `移除账户「${acc.name}」`,
      desc: '本地保存的令牌与皮肤缓存会一并删除，游戏实例与存档不受影响。',
      okText: '移除账户',
      danger: true,
    });
    if (!ok) return;
    try {
      await api.accounts.remove(acc.id);
      const next = accountsRef.current.filter((a) => a.id !== acc.id);
      setAccounts(next);
      if (activeAccountId === acc.id && next[0]) setActiveAccount(next[0].id);
      if (selectedId === acc.id) setSelectedId(next[0]?.id);
      push(`已移除账户「${acc.name}」`, 'ok');
    } catch {
      push('移除账户失败，请稍后再试', 'error');
    }
  };

  const uploadSkin = async (acc: Account) => {
    setBusy('upload');
    try {
      const files = await api.shell.pickFiles([{ name: 'Minecraft 皮肤贴图', extensions: ['png'] }]);
      if (!files || files.length === 0) {
        push('未选择皮肤文件', 'info');
        return;
      }
      const updated = await api.accounts.uploadSkin(acc.id, files[0], acc.skinModel ?? 'classic');
      setAccounts(accountsRef.current.map((a) => (a.id === updated.id ? updated : a)));
      push(`已为「${updated.name}」上传皮肤，重新进入游戏即可看到`, 'ok');
    } catch {
      push('上传皮肤失败，请确认文件是 64×64 的 PNG', 'error');
    } finally {
      setBusy(null);
    }
  };

  /* ======================= 皮肤库操作 ======================= */

  const applySkin = async (skin: SkinRecord) => {
    if (!activeAccount) {
      push('请先选择一个当前账户', 'error');
      return;
    }
    setBusy(`apply-${skin.id}`);
    try {
      const acc = await api.accounts.applySkin(activeAccount.id, skin.id);
      setAccounts(accountsRef.current.map((a) => (a.id === acc.id ? acc : a)));
      push(`已将「${skin.name}」应用到 ${acc.name}`, 'ok');
    } catch {
      push('应用皮肤失败，请稍后再试', 'error');
    } finally {
      setBusy(null);
    }
  };

  const removeSkin = async (skin: SkinRecord) => {
    const ok = await confirm({
      title: `删除皮肤「${skin.name}」`,
      desc: '只会从皮肤库中移除，已经应用到账户上的皮肤不会因此改变。',
      okText: '删除',
      danger: true,
    });
    if (!ok) return;
    setBusy(`remove-${skin.id}`);
    try {
      await api.accounts.removeSkin(skin.id);
      setSkins(skinsRef.current.filter((s) => s.id !== skin.id));
      push('皮肤已删除', 'ok');
    } catch {
      push('删除皮肤失败', 'error');
    } finally {
      setBusy(null);
    }
  };

  const finishImport = async (source: string) => {
    setImportBusy(true);
    setImportError('');
    try {
      const skin = await api.accounts.importSkin(source);
      setSkins([skin, ...skinsRef.current]);
      setImportOpen(false);
      push(`已导入皮肤「${skin.name}」`, 'ok');
    } catch {
      setImportError('导入失败，请确认文件是 64×64 或 64×32 的 PNG 皮肤贴图');
    } finally {
      setImportBusy(false);
    }
  };

  const importSkinFromFile = async () => {
    setImportError('');
    try {
      const files = await api.shell.pickFiles([{ name: 'Minecraft 皮肤贴图', extensions: ['png'] }]);
      if (!files || files.length === 0) {
        push('未选择皮肤文件', 'info');
        return;
      }
      await finishImport(files[0]);
    } catch {
      setImportError('无法打开文件选择窗口，请稍后再试');
    }
  };

  const importSkinByName = async () => {
    const name = importName.trim();
    if (!name) {
      setImportError('请输入皮肤名称');
      return;
    }
    await finishImport(name);
  };

  /* ======================= 添加账户流程 ======================= */

  const cancelMicrosoft = () => {
    if (msRun.current) msRun.current.cancelled = true;
    msRun.current = null;
    setMs({ phase: 'idle' });
    setMsRemain(0);
  };

  const resetAdd = () => {
    cancelMicrosoft();
    setStep('choose');
    setMethod(null);
    setCreated(null);
    setFormError('');
    setSubmitBusy(false);
    setOfflineName('');
    setTp(TP_DEFAULT);
  };

  const closeAdd = () => {
    resetAdd();
    setAddOpen(false);
  };

  const openAdd = () => {
    resetAdd();
    setAddOpen(true);
  };

  const finishAccount = (acc: Account) => {
    setAccounts([...accountsRef.current, acc]);
    setSelectedId(acc.id);
    setCreated(acc);
    setStep('done');
    push(`已添加${TYPE_META[acc.type].label}账户「${acc.name}」`, 'ok');
  };

  const chooseMethod = (id: Method) => {
    cancelMicrosoft();
    setMethod(id);
    setStep('form');
    setFormError('');
  };

  const startMicrosoft = async () => {
    if (msRun.current) msRun.current.cancelled = true;
    const run = { cancelled: false };
    msRun.current = run;
    setMs({ phase: 'starting' });
    setFormError('');
    try {
      const info = await api.accounts.beginMicrosoft(settings.msClientId || undefined);
      if (!mounted.current || run.cancelled) return;
      const expiresAt = Date.now() + info.expiresIn * 1000;
      setMs({
        phase: 'waiting',
        userCode: info.userCode,
        verificationUri: info.verificationUri,
        deviceCode: info.deviceCode,
        expiresAt,
      });
      setMsRemain(info.expiresIn);

      let failures = 0;
      while (!run.cancelled && Date.now() < expiresAt) {
        try {
          const acc = await api.accounts.completeMicrosoft(info.deviceCode);
          if (!mounted.current || run.cancelled) return;
          msRun.current = null;
          setMs({ phase: 'idle' });
          setMsRemain(0);
          finishAccount(acc);
          return;
        } catch {
          if (run.cancelled || !mounted.current) return;
          failures += 1;
          if (Date.now() >= expiresAt) break;
          if (failures >= 40) {
            setMs({ phase: 'error', message: '登录请求超时，请重新获取设备码再试一次。' });
            return;
          }
          await sleep(1200);
        }
      }
      if (!run.cancelled && mounted.current && Date.now() >= expiresAt) {
        setMs({ phase: 'error', message: '设备码已过期，请重新获取设备码。' });
      }
    } catch {
      if (!mounted.current || run.cancelled) return;
      setMs({ phase: 'error', message: '无法连接 Microsoft 登录服务，请检查网络或设置中的客户端 ID。' });
    }
  };

  const submitOffline = async () => {
    const name = offlineName.trim();
    if (!USERNAME_RE.test(name)) {
      setFormError('用户名需为 2–16 位字母、数字或下划线');
      return;
    }
    setSubmitBusy(true);
    setFormError('');
    try {
      const acc = await api.accounts.addOffline(name);
      finishAccount(acc);
    } catch {
      setFormError('创建离线账户失败，请稍后再试');
    } finally {
      setSubmitBusy(false);
    }
  };

  const submitThirdParty = async () => {
    const apiBase = tp.apiBase.trim();
    const username = tp.username.trim();
    if (!/^https?:\/\/\S+$/.test(apiBase)) {
      setFormError('请填写有效的 API 地址，需以 http:// 或 https:// 开头');
      return;
    }
    if (username.length < 2 || username.length > 16) {
      setFormError('用户名需为 2–16 位');
      return;
    }
    if (!tp.password) {
      setFormError('请填写认证服务器的密码');
      return;
    }
    setSubmitBusy(true);
    setFormError('');
    try {
      const acc = await api.accounts.addThirdParty({ apiBase, username, password: tp.password });
      finishAccount(acc);
    } catch {
      setFormError('认证服务器拒绝了登录请求，请检查地址、用户名与密码');
    } finally {
      setSubmitBusy(false);
    }
  };

  /* ---------- Modal 头部与底部 ---------- */
  const addTitle =
    step === 'choose'
      ? '添加账户'
      : step === 'done'
        ? '账户已添加'
        : method === 'offline'
          ? '离线账户'
          : method === 'microsoft'
            ? 'Microsoft 正版登录'
            : '第三方认证登录';

  const addDesc =
    step === 'choose'
      ? '离线、微软正版与第三方外置登录，三种方式随时切换，账户统一保存在本地。'
      : step === 'done'
        ? '新账户已经写入账户列表，随时可以在左侧切换当前账户。'
        : method === 'offline'
          ? '填写一个本地用户名即可进入游戏，不会连接任何认证服务器。'
          : method === 'microsoft'
            ? '打开浏览器输入设备码完成授权，启动器会自动获取账户资料与皮肤。'
            : '通过 Yggdrasil 协议向认证服务器换取令牌，密码不会被保存。';

  const renderAddFooter = () => {
    if (step === 'choose') {
      return (
        <Button variant="ghost" onClick={closeAdd}>
          取消
        </Button>
      );
    }
    if (step === 'done') {
      return (
        <>
          <Button variant="ghost" onClick={resetAdd}>
            再添加一个
          </Button>
          <Button variant="primary" onClick={closeAdd}>
            完成
          </Button>
        </>
      );
    }
    const back = (
      <Button
        variant="ghost"
        icon={<ArrowLeft size={14} />}
        onClick={() => {
          cancelMicrosoft();
          setStep('choose');
          setFormError('');
        }}
      >
        上一步
      </Button>
    );
    if (method === 'microsoft') {
      const waiting = ms.phase === 'waiting' || ms.phase === 'starting';
      return (
        <>
          {back}
          {waiting ? (
            <Button variant="danger" onClick={cancelMicrosoft}>
              取消登录
            </Button>
          ) : (
            <>
              <Button variant="ghost" onClick={closeAdd}>
                取消
              </Button>
              <Button variant="primary" icon={<ShieldCheck size={15} />} onClick={() => void startMicrosoft()}>
                {ms.phase === 'error' ? '重新获取设备码' : '使用 Microsoft 登录'}
              </Button>
            </>
          )}
        </>
      );
    }
    return (
      <>
        {back}
        <Button variant="ghost" onClick={closeAdd}>
          取消
        </Button>
        <Button
          variant="primary"
          disabled={submitBusy}
          onClick={() => void (method === 'offline' ? submitOffline() : submitThirdParty())}
        >
          {submitBusy ? '正在创建…' : method === 'offline' ? '创建离线账户' : '登录'}
        </Button>
      </>
    );
  };

  /* ======================= 渲染 ======================= */

  return (
    <div className="page page-enter">
      <PageHead
        eyebrow="ACCOUNTS"
        title="账户"
        desc="离线 / 微软正版 / 第三方登录，一个启动器管好所有角色"
        actions={
          <Button variant="primary" icon={<Plus size={16} />} onClick={openAdd}>
            添加账户
          </Button>
        }
      />

      <div className="acc-layout">
        {/* ---------------- 左：账户列表 ---------------- */}
        <div className="acc-left">
            <Card className="acc-list">
            <div className="acc-list__head">
              <span className="acc-list__title">
                <Icon as={UserRound} size={13} />
                全部账户
              </span>
              <span className="acc-list__stat">
                {accounts.length} 个账户 · {msCount} 个正版
              </span>
            </div>

            <div className="acc-list__body">
              {accounts.length === 0 && (
                <EmptyState
                  icon={<Icon as={UserRound} size={20} />}
                  title="还没有账户"
                  desc="添加一个离线账户就能开始游戏，也可以使用微软正版账户登录。"
                />
              )}
              {accounts.map((acc) => {
                const meta = TYPE_META[acc.type];
                const isActive = acc.id === activeAccountId;
                const isSelected = selected?.id === acc.id;
                const badgeText = acc.type === 'thirdparty' ? `第三方 · ${serverOf(acc)}` : meta.label;
                return (
                  <div
                    key={acc.id}
                    className="acc-item"
                    role="button"
                    tabIndex={0}
                    data-active={isActive}
                    data-selected={isSelected}
                    onClick={() => setSelectedId(acc.id)}
                    onContextMenu={(e) => {
                      e.preventDefault();
                      setSelectedId(acc.id);
                      setMenuFor((prev) => (prev === acc.id ? null : acc.id));
                    }}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        setSelectedId(acc.id);
                      }
                    }}
                  >
                    <span className="acc-item__bar" />
                    <SkinAvatar src={acc.avatarUrl} size={36} radius={10} />
                    <div className="acc-item__main">
                      <div className="acc-item__row">
                        <span className="acc-item__name truncate">{acc.name}</span>
                        {isActive && <span className="acc-item__current">当前</span>}
                        {acc.needsLogin && <span className="acc-item__warn">需要重新登录</span>}
                      </div>
                      <div className="acc-item__meta">
                        <Badge tone={meta.tone}>{badgeText}</Badge>
                        <span className="acc-item__time">{formatRelative(acc.lastUsed)}</span>
                      </div>
                    </div>
                    <button
                      type="button"
                      className="acc-item__more"
                      aria-label={`${acc.name} 的更多操作`}
                      data-open={menuFor === acc.id}
                      onMouseDown={(e) => e.stopPropagation()}
                      onClick={(e) => {
                        e.stopPropagation();
                        setSelectedId(acc.id);
                        setMenuFor((prev) => (prev === acc.id ? null : acc.id));
                      }}
                    >
                      <MoreHorizontal size={15} />
                    </button>

                    {menuFor === acc.id && (
                      <div
                        className="acc-menu"
                        onMouseDown={(e) => e.stopPropagation()}
                        onClick={(e) => e.stopPropagation()}
                      >
                        <button
                          type="button"
                          className="acc-menu__item"
                          disabled={isActive}
                          onClick={() => activate(acc)}
                        >
                          <Check size={13} /> 设为当前
                        </button>
                        <button type="button" className="acc-menu__item" onClick={() => void refreshAccount(acc)}>
                          <RefreshCw size={13} /> 重新登录
                        </button>
                        <span className="acc-menu__sep" />
                        <button
                          type="button"
                          className="acc-menu__item acc-menu__item--danger"
                          onClick={() => void removeAccount(acc)}
                        >
                          <Trash2 size={13} /> 移除账户
                        </button>
                      </div>
                    )}
                  </div>
                );
              })}
            </div>

            <button type="button" className="acc-add" onClick={openAdd}>
              <Plus size={14} /> 添加账户
            </button>
            </Card>

            <Card pad className="acc-tip">
              <div className="acc-tip__title">
                <Icon as={Info} size={13} />
                账户小提示
              </div>
              <ul className="acc-tip__list">
                <li>右键账户卡片或点击「…」可以快速切换、重新登录与移除账户。</li>
                <li>正版账户会同步官方皮肤；离线账户可以在下方皮肤库应用本地皮肤。</li>
                <li>带橙色竖条的账户为当前账户，启动游戏时默认使用它。</li>
              </ul>
            </Card>
        </div>

        {/* ---------------- 右：账户详情 ---------------- */}
        {selected ? (
          <Card className="acc-detail">
            <div className="acc-detail__top">
              <div className="acc-detail__avatar">
                <SkinAvatar src={selected.avatarUrl} size={96} radius={24} />
              </div>
              <div className="acc-detail__id">
                <div className="acc-detail__nameRow">
                  <span className="acc-detail__name truncate">{selected.name}</span>
                  <Badge tone={TYPE_META[selected.type].tone}>{TYPE_META[selected.type].label}</Badge>
                  {selected.id === activeAccountId && <Badge tone="accent">当前账户</Badge>}
                  {selected.needsLogin && <Badge tone="red">需要重新登录</Badge>}
                </div>
                <div className="acc-detail__type">{typeLine(selected)}</div>
                <div className="acc-detail__facts">
                  <button type="button" className="acc-copy" onClick={() => void copyUuid(selected)}>
                    <Copy size={12} />
                    <span className="mono">{selected.uuid}</span>
                  </button>
                  <span className="acc-token" data-warn={selected.needsLogin}>
                    <Icon as={KeyRound} size={13} />
                    {tokenLine(selected)}
                  </span>
                </div>
              </div>
            </div>

            <div className="acc-detail__actions">
              <Button
                variant="primary"
                icon={<Check size={15} />}
                disabled={selected.id === activeAccountId}
                onClick={() => activate(selected)}
              >
                {selected.id === activeAccountId ? '当前账户' : '设为当前账户'}
              </Button>
              <Button
                variant="secondary"
                icon={busy === 'upload' ? <Loader2 size={14} className="acc-spin" /> : <Upload size={14} />}
                disabled={busy === 'upload'}
                title={`上传 64×64 PNG 皮肤（模型：${selected.skinModel === 'slim' ? 'Slim' : 'Classic'}）`}
                onClick={() => void uploadSkin(selected)}
              >
                上传皮肤
              </Button>
              <Button
                variant="secondary"
                icon={
                  busy === `refresh-${selected.id}` ? (
                    <Loader2 size={14} className="acc-spin" />
                  ) : (
                    <RefreshCw size={14} />
                  )
                }
                disabled={busy === `refresh-${selected.id}` || selected.type === 'offline'}
                title={selected.type === 'offline' ? '离线账户无需令牌' : '重新获取访问令牌'}
                onClick={() => void refreshAccount(selected)}
              >
                刷新令牌
              </Button>
            </div>

            <div className="acc-detail__skin">
              <div className="acc-previews">
                {[
                  { key: 'front', label: '正面', mirror: false },
                  { key: 'back', label: '背面', mirror: true },
                ].map((p) => (
                  <figure key={p.key} className="acc-preview">
                    <div className="acc-preview__frame">
                      {selected.skinUrl ? (
                        <SkinFigure
                          src={selected.skinUrl}
                          size={150}
                          model={selected.skinModel === 'slim' ? 'slim' : 'classic'}
                          facing={p.key as 'front' | 'back'}
                        />
                      ) : (
                        <Icon as={Palette} size={22} />
                      )}
                    </div>
                    <figcaption>{p.label}</figcaption>
                  </figure>
                ))}
              </div>

              <div className="acc-skininfo">
                <span className="acc-kicker">当前皮肤</span>
                <div className="acc-skininfo__name truncate">
                  {currentSkin?.name ?? (selected.skinUrl ? `${selected.name} 的皮肤` : '默认皮肤')}
                </div>
                <div className="row wrap" style={{ gap: 6 }}>
                  {currentSkin && (
                    <Badge tone={SOURCE_META[currentSkin.source].tone}>{SOURCE_META[currentSkin.source].label}</Badge>
                  )}
                  <Badge tone="outline">{selected.skinModel === 'slim' ? 'Slim' : 'Classic'}</Badge>
                  <Badge tone="outline">{`${currentSkin?.width ?? 64} × ${currentSkin?.height ?? 64}`}</Badge>
                </div>
                <div className="acc-skininfo__facts">
                  <div className="acc-fact">
                    <span className="acc-fact__k">皮肤模型</span>
                    <span className="acc-fact__v">{selected.skinModel === 'slim' ? 'Slim（纤细手臂）' : 'Classic（标准手臂）'}</span>
                  </div>
                  <div className="acc-fact">
                    <span className="acc-fact__k">贴图尺寸</span>
                    <span className="acc-fact__v">{`${currentSkin?.width ?? 64} × ${currentSkin?.height ?? 64} PNG`}</span>
                  </div>
                  <div className="acc-fact">
                    <span className="acc-fact__k">上次使用</span>
                    <span className="acc-fact__v">{formatRelative(selected.lastUsed)}</span>
                  </div>
                  <div className="acc-fact">
                    <span className="acc-fact__k">账户类型</span>
                    <span className="acc-fact__v">{typeLine(selected)}</span>
                  </div>
                </div>
                <div className="acc-skininfo__tip">
                  预览按皮肤贴图实时合成，正面与背面会随模型（Classic / Slim）自动调整手臂宽度。
                </div>
              </div>
            </div>
          </Card>
        ) : (
          <Card>
            <EmptyState
              icon={<Icon as={UserRound} size={20} />}
              title="还没有任何账户"
              desc="添加一个离线账户即可开始游戏，也可以使用 Microsoft 账户登录并同步正版皮肤。"
              action={
                <Button variant="primary" icon={<Plus size={15} />} onClick={openAdd}>
                  添加账户
                </Button>
              }
            />
          </Card>
        )}
      </div>

      {/* ---------------- 皮肤库 ---------------- */}
      <section className="acc-lib" ref={libRef} data-focus={tab === 'skins'}>
        <SectionHead
          title="皮肤库"
          desc={`记录所有已导入皮肤 · 共 ${skins.length} 张`}
          action={
            <div className="acc-libactions">
              <Segmented
                items={SKIN_FILTERS}
                value={skinsFilter}
                onChange={(id) => setSkinsFilter(id as SkinFilter)}
              />
              <Button variant="secondary" size="sm" icon={<ImagePlus size={14} />} onClick={() => setImportOpen(true)}>
                导入皮肤
              </Button>
            </div>
          }
        />

        {shownSkins.length === 0 ? (
          <Card>
            <EmptyState
              icon={<Icon as={Palette} size={20} />}
              title={skins.length === 0 ? '皮肤库是空的' : '这个分类下还没有皮肤'}
              desc={
                skins.length === 0
                  ? '导入一张 64×64 的 PNG 皮肤，或从本地 / 官方 / 市场分类中挑选后应用到当前账户。'
                  : '换一个分类看看，或者导入新的皮肤贴图。'
              }
              action={
                <Button variant="secondary" icon={<ImagePlus size={15} />} onClick={() => setImportOpen(true)}>
                  导入皮肤
                </Button>
              }
            />
          </Card>
        ) : (
          <div className="acc-skingrid">
            {shownSkins.map((skin) => {
              const source = SOURCE_META[skin.source];
              const appliedTo =
                skin.accountId === activeAccount?.id ||
                (!!activeAccount?.skinUrl && activeAccount.skinUrl === skin.texture);
              const removing = busy === `remove-${skin.id}`;
              const applying = busy === `apply-${skin.id}`;
              return (
                <div key={skin.id} className="acc-skincard">
                  <div className="acc-skincard__preview">
                    <SkinFigure src={skin.texture} size={104} model={skin.model} facing="front" />
                    {appliedTo && (
                      <span className="acc-skincard__using">
                        <Check size={11} /> 使用中
                      </span>
                    )}
                    {skin.head && (
                      <span className="acc-skincard__head">
                        <SkinAvatar src={skin.head} size={22} radius={6} />
                      </span>
                    )}
                    <div className="acc-skincard__actions">
                      <Button
                        variant="primary"
                        size="sm"
                        icon={applying ? <Loader2 size={12} className="acc-spin" /> : <Check size={12} />}
                        disabled={applying || removing}
                        onClick={() => void applySkin(skin)}
                      >
                        应用
                      </Button>
                      <Button
                        variant="secondary"
                        size="sm"
                        icon={<Trash2 size={12} />}
                        disabled={removing}
                        onClick={() => void removeSkin(skin)}
                      >
                        删除
                      </Button>
                    </div>
                  </div>
                  <div className="acc-skincard__body">
                    <div className="acc-skincard__name truncate">{skin.name}</div>
                    <div className="acc-skincard__meta">
                      <Badge tone={source.tone}>{source.label}</Badge>
                      <Badge tone="outline">{skin.model === 'slim' ? 'Slim' : 'Classic'}</Badge>
                    </div>
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </section>

      {/* ---------------- 添加账户 Modal ---------------- */}
      <Modal open={addOpen} onClose={closeAdd} width={640} title={addTitle} desc={addDesc} footer={renderAddFooter()}>
        <div className="acc-steps">
          {STEPS.map((label, i) => (
            <div
              key={label}
              className="acc-step"
              data-state={stepIndex > i ? 'done' : stepIndex === i ? 'active' : 'todo'}
            >
              <span className="acc-step__num">{stepIndex > i ? <Check size={11} /> : i + 1}</span>
              <span className="acc-step__label">{label}</span>
              {i < STEPS.length - 1 && <span className="acc-step__line" />}
            </div>
          ))}
        </div>

        {step === 'choose' && (
          <div className="acc-methods">
            {METHODS.map((m) => (
              <button key={m.id} type="button" className="acc-method" onClick={() => chooseMethod(m.id)}>
                <Tile tone={m.tone} size={38}>
                  <Icon as={m.icon} size={18} />
                </Tile>
                <span className="acc-method__text">
                  <span className="acc-method__title">{m.title}</span>
                  <span className="acc-method__desc">{m.desc}</span>
                </span>
                <ChevronRight size={16} className="acc-method__arrow" />
              </button>
            ))}
          </div>
        )}

        {step === 'form' && method === 'offline' && (
          <div className="acc-form">
            <div className="acc-field">
              <label className="acc-field__label" htmlFor="acc-offline-name">
                游戏用户名
              </label>
              <input
                id="acc-offline-name"
                className="input"
                value={offlineName}
                maxLength={16}
                autoFocus
                placeholder="例如 Miu_Xi"
                onChange={(e) => {
                  setOfflineName(e.target.value);
                  setFormError('');
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') void submitOffline();
                }}
              />
              <div className="acc-field__hint">
                2–16 位，仅支持字母、数字与下划线。离线用户名只在本机使用，无法进入开启正版验证的服务器。
              </div>
            </div>
            {formError && <div className="acc-field__error">{formError}</div>}
            <div className="acc-previewline">
              <SkinAvatar size={40} />
              <div>
                <div className="acc-previewline__name">{offlineName.trim() || '未命名玩家'}</div>
                <div className="acc-previewline__meta">将以此名称登录游戏 · 离线模式</div>
              </div>
            </div>
            <Notice tone="warn" icon={<Icon as={AlertTriangle} size={15} />}>
              离线账户不需要密码，也不会自动同步正版皮肤；可以稍后在「皮肤库」中导入并应用本地皮肤。
            </Notice>
          </div>
        )}

        {step === 'form' && method === 'microsoft' && (
          <div className="acc-form">
            <div className="acc-ms">
              <div className="acc-ms__head">
                <Tile tone="green" size={38}>
                  <Icon as={ShieldCheck} size={18} />
                </Tile>
                <div>
                  <div className="acc-ms__title">Microsoft 设备码登录</div>
                  <div className="acc-ms__sub">
                    启动器会给出一次性设备码，在浏览器中输入即可完成登录，授权后自动获取皮肤与披风。
                  </div>
                </div>
              </div>

              {(ms.phase === 'idle' || ms.phase === 'error') && (
                <Notice
                  tone={ms.phase === 'error' ? 'danger' : 'info'}
                  icon={<Icon as={ms.phase === 'error' ? AlertTriangle : ShieldCheck} size={15} />}
                >
                  {ms.phase === 'error'
                    ? ms.message
                    : '点击下方「使用 Microsoft 登录」开始，整个过程不会读取你的微软密码。'}
                </Notice>
              )}

              {ms.phase === 'starting' && (
                <div className="acc-ms__starting">
                  <Progress indeterminate />
                  <span>正在向 Microsoft 申请设备码…</span>
                </div>
              )}

              {ms.phase === 'waiting' && (
                <div className="acc-ms__box">
                  <span className="acc-ms__label">设备码</span>
                  <button
                    type="button"
                    className="acc-devicecode"
                    onClick={() => void copyText(ms.userCode).then((ok) => push(ok ? '设备码已复制' : '复制失败', ok ? 'ok' : 'error'))}
                  >
                    {ms.userCode}
                    <Copy size={15} />
                  </button>
                  <button type="button" className="acc-link" onClick={() => void api.shell.openExternal(ms.verificationUri)}>
                    <Icon as={ExternalLink} size={13} />
                    {ms.verificationUri}
                  </button>
                  <div className="acc-ms__row">
                    <span className="acc-ms__timer">
                      剩余 <span className="mono">{clock(msRemain)}</span>
                    </span>
                    <span className="acc-ms__status">
                      <Loader2 size={13} className="acc-spin" />
                      等待你在浏览器中完成登录…
                    </span>
                  </div>
                </div>
              )}
            </div>
          </div>
        )}

        {step === 'form' && method === 'thirdparty' && (
          <div className="acc-form">
            <div className="acc-field">
              <label className="acc-field__label" htmlFor="acc-tp-api">
                认证服务器 API 地址
              </label>
              <input
                id="acc-tp-api"
                className="input mono"
                value={tp.apiBase}
                placeholder="https://littleskin.cn/api/yggdrasil"
                onChange={(e) => {
                  setTp({ ...tp, apiBase: e.target.value });
                  setFormError('');
                }}
              />
              <div className="acc-field__hint">
                支持 authlib-injector 兼容的 Yggdrasil API，例如 LittleSkin、Blessing Skin 或自建皮肤站。
              </div>
            </div>
            <div className="acc-grid2">
              <div className="acc-field">
                <label className="acc-field__label" htmlFor="acc-tp-user">
                  用户名 / 邮箱
                </label>
                <input
                  id="acc-tp-user"
                  className="input"
                  value={tp.username}
                  maxLength={16}
                  autoFocus
                  placeholder="例如 a_PI4yer"
                  onChange={(e) => {
                    setTp({ ...tp, username: e.target.value });
                    setFormError('');
                  }}
                />
              </div>
              <div className="acc-field">
                <label className="acc-field__label" htmlFor="acc-tp-pass">
                  密码
                </label>
                <input
                  id="acc-tp-pass"
                  className="input"
                  type="password"
                  value={tp.password}
                  placeholder="认证服务器登录密码"
                  onChange={(e) => {
                    setTp({ ...tp, password: e.target.value });
                    setFormError('');
                  }}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter') void submitThirdParty();
                  }}
                />
              </div>
            </div>
            {formError && <div className="acc-field__error">{formError}</div>}
            <Notice tone="info" icon={<Icon as={KeyRound} size={15} />}>
              密码只用于向认证服务器换取访问令牌，不会以明文写入本地配置。
            </Notice>
          </div>
        )}

        {step === 'done' && (
          <div className="acc-done">
            <div className="acc-done__mark">
              <CheckCircle2 size={22} />
            </div>
            {created ? <SkinAvatar src={created.avatarUrl} size={64} radius={16} /> : null}
            <div className="acc-done__title">账户已添加</div>
            <div className="acc-done__desc">
              {created ? `「${created.name}」已加入账户列表（${typeLine(created)}），可以直接用它启动游戏。` : ''}
            </div>
            {created && <div className="acc-done__uuid mono">{created.uuid}</div>}
          </div>
        )}
      </Modal>

      {/* ---------------- 导入皮肤 Modal ---------------- */}
      <Modal
        open={importOpen}
        onClose={() => {
          setImportOpen(false);
          setImportError('');
        }}
        width={520}
        title="导入皮肤"
        desc="导入的皮肤会保存在皮肤库中，可以随时应用到当前账户。"
        footer={
          <Button
            variant="ghost"
            onClick={() => {
              setImportOpen(false);
              setImportError('');
            }}
          >
            关闭
          </Button>
        }
      >
        <div className="acc-import">
          <div className="acc-import__drop">
            <Tile tone="accent" size={42}>
              <Icon as={ImagePlus} size={20} />
            </Tile>
            <div className="acc-import__title">选择本地 PNG 皮肤</div>
            <div className="acc-import__desc">
              支持 64×64 现代皮肤与 64×32 旧版皮肤，透明通道会保留，文件会复制到启动器的皮肤目录。
            </div>
            <Button
              variant="secondary"
              icon={importBusy ? <Loader2 size={14} className="acc-spin" /> : <Upload size={14} />}
              disabled={importBusy}
              onClick={() => void importSkinFromFile()}
            >
              选择 PNG 文件…
            </Button>
          </div>

          <div className="acc-import__or">
            <span>或</span>
          </div>

          <div className="acc-field">
            <label className="acc-field__label" htmlFor="acc-import-name">
              按名称生成（演示模式）
            </label>
            <div className="acc-import__row">
              <input
                id="acc-import-name"
                className="input"
                value={importName}
                maxLength={24}
                onChange={(e) => {
                  setImportName(e.target.value);
                  setImportError('');
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') void importSkinByName();
                }}
              />
              <Button
                variant="primary"
                disabled={importBusy}
                onClick={() => void importSkinByName()}
              >
                生成并导入
              </Button>
            </div>
            <div className="acc-field__hint">
              演示模式下会立即生成一张示例皮肤加入皮肤库；接入主进程后该入口会调用真实的皮肤导入接口。
            </div>
          </div>

          {importError && <div className="acc-field__error">{importError}</div>}
        </div>
      </Modal>
    </div>
  );
}
