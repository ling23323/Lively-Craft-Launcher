import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  ArrowRight,
  Boxes,
  ChevronDown,
  ChevronUp,
  Newspaper,
  Play,
  Puzzle,
  Server,
  Settings,
  Settings2,
  Sparkles,
  UserRound,
  X,
} from 'lucide-react';
import { useApp } from '../state/app';
import { useRouter } from '../state/router';
import { useDialogs } from '../components/dialogs';
import { Badge, Button, IconButton, LogoMark, SkinAvatar } from '../components/ui';
import { formatPlayTime, formatRelative, loaderLabel } from '../shared/format';
import './home.css';

export function HomePage() {
  const { instances, news, stats, accounts, servers, activeInstance, activeAccount, activeInstanceId, activeAccountId, setActiveAccount, setActiveInstance } = useApp();
  const { navigate } = useRouter();
  const { launch } = useDialogs();

  const [newsOpen, setNewsOpen] = useState(false);
  const [instOpen, setInstOpen] = useState(false);
  const [acctOpen, setAcctOpen] = useState(false);
  const [booting, setBooting] = useState(false);
  /** 防止启动弹窗打开时按 Enter 重复触发启动 */
  const bootingRef = useRef(false);

  const start = useCallback(() => {
    if (bootingRef.current) return;
    bootingRef.current = true;
    setBooting(true);
    void launch()
      .catch(() => {
        /* 启动失败已由启动弹窗提示，这里只负责结束启动态 */
      })
      .finally(() =>
        window.setTimeout(() => {
          bootingRef.current = false;
          setBooting(false);
        }, 1200)
      );
  }, [launch]);

  useEffect(() => {
    /** 焦点在输入控件里时不拦截按键，保留输入框自身的回车行为 */
    const isTyping = (el: EventTarget | null): boolean => {
      if (!(el instanceof HTMLElement)) return false;
      const tag = el.tagName;
      return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || el.isContentEditable;
    };

    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setNewsOpen(false);
        setInstOpen(false);
        setAcctOpen(false);
        return;
      }
      if (e.key !== 'Enter' || e.repeat) return;
      // 带修饰键的 Enter 交给系统 / 其它快捷键
      if (e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
      // 抽屉 / 账户与实例浮层打开时，Enter 不启动游戏
      if (newsOpen || instOpen || acctOpen) return;
      // 启动、确认等模态弹窗打开时同样不启动
      if (document.querySelector('.modal-backdrop')) return;
      if (isTyping(e.target) || isTyping(document.activeElement)) return;
      e.preventDefault();
      start();
    };

    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [newsOpen, instOpen, acctOpen, start]);

  const recent = useMemo(
    () => [...instances].sort((a, b) => (b.lastPlayed ?? 0) - (a.lastPlayed ?? 0)).slice(0, 5),
    [instances]
  );
  const onlineCount = servers.filter((s) => s.status === 'online').length;
  const weekHours = Math.floor(stats.weekMinutes / 60);
  const weekMins = stats.weekMinutes % 60;

  return (
    <div className="page page--flush hm page-enter">
      {/* 左上：新闻入口 */}
      <button className="hm__newschip" onClick={() => setNewsOpen(true)}>
        <span className="hm__newschip__icon">
          <Newspaper size={13} />
        </span>
        新闻主页
        <span className="hm__newschip__dot" />
      </button>

      {/* 首次使用引导 */}
      {instances.length === 0 && (
        <div className="hm__welcome">
          <span className="hm__welcomebadge">Getting started</span>
          <h2 className="hm__welcometitle">创建你的第一个实例</h2>
          <p className="hm__welcomedesc">
            选一个版本或整合包开始，启动器会自动下载客户端、依赖库与资源文件，并在启动前完成校验。
          </p>
          <div className="hm__welcomeactions">
            <Button variant="primary" size="lg" icon={<Play size={16} fill="currentColor" />} onClick={() => navigate('instances', { tab: 'create' })}>
              新建实例
            </Button>
            <Button variant="secondary" size="lg" icon={<Boxes size={16} />} onClick={() => navigate('resources', { tab: 'modpack' })}>
              安装整合包
            </Button>
            <Button variant="ghost" size="lg" icon={<UserRound size={16} />} onClick={() => navigate('accounts')}>
              添加账户
            </Button>
          </div>
          <div className="hm__welcomefoot">已检测到 Java，可直接开始；首次下载约 300–500 MB。</div>
        </div>
      )}

      {/* 左下：最近实例 + 状态 */}
      <div className="hm__bottomleft">
        <div className="hm__recent">
          <span className="hm__recentlabel">最近实例</span>
          {recent.map((i) => (
            <button
              key={i.id}
              className="hm__recentitem"
              data-active={i.id === activeInstanceId}
              title={`${i.name} · 启动`}
              onClick={() => setInstOpen((v) => !v)}
            >
              {i.icon ? <img src={i.icon} alt="" /> : <Boxes size={14} />}
            </button>
          ))}
          <button className="hm__recentmore" onClick={() => navigate('instances')} title="全部实例">
            <ArrowRight size={13} />
          </button>
        </div>
        <div className="hm__status">
          <span className="hm__statusdot" />
          <span>本周 {weekHours}h {weekMins}m</span>
          <span className="hm__statussep" />
          <span>Java 21</span>
          <span className="hm__statussep" />
          <span>{onlineCount} 台服务器在线</span>
        </div>
      </div>

      {/* 右下：账户 + 启动卡 */}
      <div className="hm__bottomright">
        <button className="hm__acct" onClick={() => setAcctOpen((v) => !v)}>
          <SkinAvatar src={activeAccount?.avatarUrl} size={26} />
          <span className="hm__acctname">{activeAccount?.name ?? '未登录'}</span>
          <span className="hm__accttype">
            {activeAccount?.type === 'microsoft' ? '微软账户' : activeAccount?.type === 'thirdparty' ? activeAccount?.thirdParty?.serverName ?? '第三方' : '离线'}
          </span>
          <ChevronUp size={13} style={{ opacity: 0.65 }} />
        </button>

        <div className="hm__launch">
          <button className="hm__launchmain" onClick={start} disabled={booting}>
            <span className="hm__launchtitle">启动游戏</span>
            <span className="hm__launchsub">
              {activeInstance ? `${activeInstance.name}` : '未选择实例'}
              <span className="hm__launchver">
                {activeInstance ? `${activeInstance.version} · ${loaderLabel[activeInstance.loader]}` : ''}
              </span>
            </span>
          </button>
          <span className="hm__launchsep" />
          <button className="hm__launchside" title="切换实例" onClick={() => setInstOpen((v) => !v)}>
            {activeInstance?.icon ? <img src={activeInstance.icon} alt="" /> : <Boxes size={16} />}
          </button>
          <button className="hm__launchside" title="默认配置" onClick={() => navigate('config', { instanceId: activeInstanceId })}>
            <Settings2 size={15} />
          </button>
        </div>
      </div>

      {/* 实例选择浮层 */}
      {instOpen && (
        <>
          <div className="hm__backdrop" onClick={() => setInstOpen(false)} />
          <div className="hm__pop hm__pop--inst">
            <div className="hm__pophead">
              <span>选择实例</span>
              <button onClick={() => navigate('instances')}>管理<ArrowRight size={12} /></button>
            </div>
            <div className="hm__poplist">
              {instances.map((i) => (
                <button
                  key={i.id}
                  className="hm__poprow"
                  data-active={i.id === activeInstanceId}
                  onClick={() => {
                    setActiveInstance(i.id);
                    setInstOpen(false);
                  }}
                >
                  {i.icon ? <img src={i.icon} alt="" /> : <Boxes size={14} />}
                  <span className="grow truncate" style={{ textAlign: 'left' }}>{i.name}</span>
                  <span className="hm__popmeta">{i.version}</span>
                </button>
              ))}
            </div>
          </div>
        </>
      )}

      {/* 账户选择浮层 */}
      {acctOpen && (
        <>
          <div className="hm__backdrop" onClick={() => setAcctOpen(false)} />
          <div className="hm__pop hm__pop--acct">
            <div className="hm__pophead">
              <span>切换账户</span>
              <button onClick={() => navigate('accounts')}>管理<ArrowRight size={12} /></button>
            </div>
            <div className="hm__poplist">
              {accounts.map((a) => (
                <button
                  key={a.id}
                  className="hm__poprow"
                  data-active={a.id === activeAccountId}
                  onClick={() => {
                    setActiveAccount(a.id);
                    setAcctOpen(false);
                  }}
                >
                  <SkinAvatar src={a.avatarUrl} size={22} />
                  <span className="grow truncate" style={{ textAlign: 'left' }}>{a.name}</span>
                  <span className="hm__popmeta">
                    {a.type === 'microsoft' ? '正版' : a.type === 'thirdparty' ? '第三方' : '离线'}
                  </span>
                </button>
              ))}
            </div>
          </div>
        </>
      )}

      {/* 新闻抽屉 */}
      <aside className="hm__drawer" data-open={newsOpen}>
        <div className="hm__drawerhead">
          <div>
            <div className="eyebrow">LATEST</div>
            <h3 style={{ margin: '4px 0 0', fontSize: 18, fontWeight: 800 }}>社区与更新</h3>
          </div>
          <IconButton icon={<X size={16} />} label="关闭" onClick={() => setNewsOpen(false)} />
        </div>
        <div className="hm__news">
          {news.map((n) => (
            <button key={n.id} className="hm__newsitem">
              <span className="hm__newsthumb">{n.image ? <img src={n.image} alt="" /> : <Sparkles size={16} />}</span>
              <span className="hm__newstext">
                <span className="hm__newstitle truncate">{n.title}</span>
                <span className="hm__newsdesc truncate">{n.summary}</span>
                <span className="hm__newsmeta">{n.category} · {n.date}</span>
              </span>
            </button>
          ))}
        </div>
        <div className="hm__drawerfoot">
          <Badge tone="green" dot>{onlineCount} 台服务器在线</Badge>
          <Badge tone="outline">v0.1.0</Badge>
        </div>
      </aside>

      {newsOpen && <div className="hm__backdrop hm__backdrop--drawer" onClick={() => setNewsOpen(false)} />}

      {/* 启动提示 */}
      <div className="hm__hint">
        <span className="hm__hintkey">Enter</span>
        <span>启动当前实例</span>
        <span className="hm__hintsep" />
        <span>上次游玩 {formatRelative(activeInstance?.lastPlayed)}</span>
        <span className="hm__hintsep" />
        <span>累计 {formatPlayTime(stats.totalMinutes)}</span>
      </div>
    </div>
  );
}
