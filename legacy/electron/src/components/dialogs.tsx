import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { CircleAlert, Coffee, FileText, FolderOutput, Play, Square, TriangleAlert, Wrench } from 'lucide-react';
import type { CrashReport, LaunchStage, ResourceItem } from '../shared/types';
import { api, Badge, Button, Modal, Progress, SkinAvatar, Tile, useToast } from './ui';
import { useApp } from '../state/app';
import './dialogs.css';

interface DepsPayload {
  itemName: string;
  missing: (ResourceItem & { version?: string; installed?: boolean })[];
  onInstall: () => void;
}

interface JavaPayload {
  required: number;
  found: number;
  onOpenSettings: () => void;
  onForce: () => void;
}

interface DialogApi {
  launch: (instanceId?: string, serverAddress?: string) => Promise<void>;
  showCrash: (report: CrashReport, onFix?: () => void) => void;
  showDeps: (p: DepsPayload) => void;
  showJava: (p: JavaPayload) => void;
  confirm: (opts: { title: string; desc?: React.ReactNode; okText?: string; cancelText?: string; danger?: boolean }) => Promise<boolean>;
}

const Ctx = createContext<DialogApi | null>(null);
export function useDialogs(): DialogApi {
  const v = useContext(Ctx);
  if (!v) throw new Error('useDialogs outside provider');
  return v;
}

type LaunchState = {
  open: boolean;
  stage: LaunchStage;
  logs: string[];
  instanceId?: string;
  error?: string;
};

export function DialogProvider({ children }: { children: React.ReactNode }) {
  const { instances, activeInstanceId, activeAccountId, activeAccount, setActiveInstance } = useApp();
  const toast = useToast();
  const [launch, setLaunch] = useState<LaunchState>({ open: false, stage: { stage: 'idle', detail: '' }, logs: [] });
  const [crash, setCrash] = useState<{ report: CrashReport; onFix?: () => void } | null>(null);
  const [deps, setDeps] = useState<DepsPayload | null>(null);
  const [java, setJava] = useState<JavaPayload | null>(null);
  const [confirmState, setConfirmState] = useState<{
    opts: { title: string; desc?: React.ReactNode; okText?: string; cancelText?: string; danger?: boolean };
    resolve: (v: boolean) => void;
  } | null>(null);
  const unsubs = useRef<(() => void)[]>([]);

  const instance = instances.find((i) => i.id === launch.instanceId) ?? instances.find((i) => i.id === activeInstanceId);

  const closeLaunch = useCallback(() => {
    unsubs.current.forEach((u) => u());
    unsubs.current = [];
    setLaunch((s) => ({ ...s, open: false }));
  }, []);

  const launchGame = useCallback(
    async (instanceId?: string, serverAddress?: string) => {
      const id = instanceId ?? activeInstanceId;
      if (!id) {
        toast.push('请先创建一个游戏实例', 'error');
        return;
      }
      if (!activeAccountId) {
        toast.push('请先添加一个账户', 'error');
        return;
      }
      setActiveInstance(id);
      setLaunch({ open: true, instanceId: id, logs: [], stage: { stage: 'checking', detail: '正在准备启动…', percent: 1 } });

      unsubs.current.forEach((u) => u());
      unsubs.current = [
        api.launcher.onStage((s) => setLaunch((prev) => ({ ...prev, stage: s }))),
        api.launcher.onLog((line, stream) =>
          setLaunch((prev) => ({ ...prev, logs: [...prev.logs.slice(-400), `${stream === 'stderr' ? '!' : '·'} ${line}`] }))
        ),
        api.launcher.onExit((code) => {
          setLaunch((prev) => {
            if (code && code !== 0) {
              void api.crash.report({ instanceId: id, exitCode: code }).then((report) => {
                if (report) setCrash({ report });
              });
            }
            return { ...prev, stage: { stage: 'exited', detail: code === 0 ? '游戏已退出' : `游戏异常退出（${code}）`, percent: 100 } };
          });
        }),
      ];

      const res = await api.launcher.launch({ instanceId: id, accountId: activeAccountId, serverAddress });
      if (!res.ok) {
        setLaunch((prev) => ({ ...prev, stage: { stage: 'failed', detail: res.error ?? '启动失败', percent: 100 }, error: res.error }));
        if (res.needsJava) {
          const req = res.needsJava;
          setJava({
            required: req.required,
            found: req.found,
            onOpenSettings: () => {
              setJava(null);
              location.hash = '#/settings';
            },
            onForce: () => {
              setJava(null);
              void launchGame(id);
            },
          });
        }
      }
    },
    [activeInstanceId, activeAccountId, setActiveInstance, toast]
  );

  const confirm = useCallback(
    (opts: { title: string; desc?: React.ReactNode; okText?: string; cancelText?: string; danger?: boolean }) =>
      new Promise<boolean>((resolve) => setConfirmState({ opts, resolve })),
    []
  );

  const value = useMemo<DialogApi>(
    () => ({ launch: launchGame, showCrash: (report, onFix) => setCrash({ report, onFix }), showDeps: setDeps, showJava: setJava, confirm }),
    [launchGame, confirm]
  );

  const running = launch.stage.stage === 'running';

  return (
    <Ctx.Provider value={value}>
      {children}

      {/* 启动进度 */}
      <Modal
        open={launch.open}
        onClose={() => (running ? undefined : closeLaunch())}
        width={620}
        title={
          <span className="row" style={{ gap: 10 }}>
            {running ? <Play size={17} style={{ color: 'var(--green)' }} /> : <CircleAlert size={17} style={{ color: 'var(--accent)' }} />}
            {running ? '游戏正在运行' : launch.stage.stage === 'failed' ? '启动失败' : '正在启动游戏'}
          </span>
        }
        desc={
          <span className="row" style={{ gap: 8 }}>
            {instance?.icon && <img src={instance.icon} alt="" style={{ width: 16, height: 16, borderRadius: 4 }} />}
            {instance?.name} · {activeAccount?.name}
          </span>
        }
        footer={
          running ? (
            <>
              <Button variant="ghost" onClick={closeLaunch}>后台运行</Button>
              <Button variant="danger" icon={<Square size={14} />} onClick={() => void api.launcher.kill()}>结束游戏</Button>
            </>
          ) : launch.stage.stage === 'exited' ? (
            <Button variant="primary" onClick={closeLaunch}>完成</Button>
          ) : launch.stage.stage === 'failed' ? (
            <>
              <Button variant="ghost" onClick={closeLaunch}>关闭</Button>
              <Button variant="primary" onClick={() => void launchGame(launch.instanceId)}>重试</Button>
            </>
          ) : (
            <Button variant="ghost" onClick={closeLaunch}>取消</Button>
          )
        }
      >
        <div className="launchbox">
          <div className="launchbox__top">
            <div className="grow">
              <div className="row row--between" style={{ marginBottom: 8 }}>
                <span style={{ fontSize: 13, fontWeight: 600 }}>{launch.stage.detail || '准备中…'}</span>
                <span className="mono" style={{ fontSize: 12, color: 'var(--text-3)' }}>
                  {launch.stage.percent != null ? `${Math.round(launch.stage.percent)}%` : ''}
                  {launch.stage.speed ? ` · ${(launch.stage.speed / 1024 / 1024).toFixed(1)} MB/s` : ''}
                </span>
              </div>
              <Progress value={launch.stage.percent} indeterminate={launch.stage.stage !== 'running' && launch.stage.stage !== 'exited' && launch.stage.stage !== 'failed'} />
            </div>
          </div>
          {launch.error && (
            <div className="notice notice--danger" style={{ marginTop: 12 }}>
              {launch.error}
            </div>
          )}
          <div className="stagelist">
            {[
              ['checking', '检查文件'],
              ['downloading', '下载依赖'],
              ['verifying', '校验资源'],
              ['extracting', '解压 Natives'],
              ['launching', '启动进程'],
              ['running', '游戏运行'],
            ].map(([key, label]) => {
              const order = ['checking', 'downloading', 'verifying', 'extracting', 'launching', 'running', 'exited', 'failed'];
              const cur = order.indexOf(launch.stage.stage);
              const idx = order.indexOf(key);
              const state = launch.stage.stage === 'failed' && cur <= idx ? 'pending' : cur > idx ? 'done' : cur === idx ? 'active' : 'pending';
              return (
                <div key={key} className="stage" data-state={state}>
                  <span className="stage__dot" />
                  {label}
                </div>
              );
            })}
          </div>
          {launch.logs.length > 0 && (
            <details className="logpeek">
              <summary>启动日志（{launch.logs.length} 行）</summary>
              <pre>{launch.logs.slice(-40).join('\n')}</pre>
            </details>
          )}
        </div>
      </Modal>

      {/* 崩溃分析 */}
      <Modal
        open={!!crash}
        onClose={() => setCrash(null)}
        width={640}
        title={
          <span className="row" style={{ gap: 10 }}>
            <TriangleAlert size={17} style={{ color: 'var(--red)' }} />
            {crash?.report.title ?? '游戏异常退出'}
          </span>
        }
        desc={crash?.report.summary}
        footer={
          <>
            <Button variant="secondary" icon={<FileText size={14} />} onClick={() => void api.crash.export(crash!.report.id)}>
              导出报告
            </Button>
            {crash?.onFix && (
              <Button variant="soft" icon={<Wrench size={14} />} onClick={() => { crash.onFix?.(); setCrash(null); }}>
                一键修复
              </Button>
            )}
            <Button variant="primary" onClick={() => setCrash(null)}>确定</Button>
          </>
        }
      >
        <div className="crash">
          {crash?.report.sections.map((s) => (
            <section key={s.label} className="crash__section" data-tone={s.tone ?? 'default'}>
              <div className="crash__label">{s.label}</div>
              <div className="crash__text">{s.text}</div>
            </section>
          ))}
          {!!crash?.report.suggestions.length && (
            <div className="crash__tips">
              <div className="crash__label">建议</div>
              <ul>
                {crash.report.suggestions.map((t) => (
                  <li key={t}>{t}</li>
                ))}
              </ul>
            </div>
          )}
        </div>
      </Modal>

      {/* 缺少前置模组 */}
      <Modal
        open={!!deps}
        onClose={() => setDeps(null)}
        width={520}
        title="缺少前置模组"
        desc="当前的模组需要前置模组"
        footer={
          <>
            <Button variant="ghost" onClick={() => setDeps(null)}>取消</Button>
            <Button variant="secondary" onClick={() => setDeps(null)}>不安装前置模组</Button>
            <Button
              variant="primary"
              onClick={() => {
                deps?.onInstall();
                setDeps(null);
              }}
            >
              自动安装前置模组
            </Button>
          </>
        }
      >
        <div className="deps">
          {deps?.missing.map((m) => (
            <div key={m.id} className="deps__row">
              {m.icon ? <img src={m.icon} alt="" className="deps__icon" /> : <Tile size={32}><Wrench size={15} /></Tile>}
              <div className="grow">
                <div style={{ fontWeight: 600, fontSize: 13 }}>{m.name}</div>
                <div className="muted" style={{ fontSize: 11.5 }}>
                  最低要求：{m.version ?? '任意版本'} · 将安装：{m.version ?? '最新版本'}
                </div>
              </div>
              <Badge tone={m.installed ? 'green' : 'red'}>{m.installed ? '已安装' : '缺失'}</Badge>
            </div>
          ))}
        </div>
      </Modal>

      {/* Java 版本不满足 */}
      <Modal
        open={!!java}
        onClose={() => setJava(null)}
        width={460}
        title={
          <span className="row" style={{ gap: 10 }}>
            <Coffee size={17} style={{ color: 'var(--yellow)' }} />
            Java 版本不满足要求
          </span>
        }
        footer={
          <>
            <Button variant="secondary" onClick={() => java?.onOpenSettings()}>转到设置</Button>
            <Button variant="secondary" onClick={() => java?.onForce()}>强制启动</Button>
            <Button variant="primary" onClick={() => setJava(null)}>取消启动</Button>
          </>
        }
      >
        <p style={{ fontSize: 12.5, lineHeight: 1.7, color: 'var(--text-2)', margin: 0 }}>
          “{instance?.name ?? '当前实例'}” 至少需要 Java {java?.required}，但当前手动选择的是 Java {java?.found}。
          建议转到设置选择合适的 Java；也可以强制启动，但游戏可能仍会异常退出。
        </p>
      </Modal>

      {/* 通用确认 */}
      <Modal
        open={!!confirmState}
        onClose={() => {
          confirmState?.resolve(false);
          setConfirmState(null);
        }}
        width={440}
        title={confirmState?.opts.title ?? ''}
        footer={
          <>
            <Button
              variant="ghost"
              onClick={() => {
                confirmState?.resolve(false);
                setConfirmState(null);
              }}
            >
              {confirmState?.opts.cancelText ?? '取消'}
            </Button>
            <Button
              variant={confirmState?.opts.danger ? 'danger' : 'primary'}
              onClick={() => {
                confirmState?.resolve(true);
                setConfirmState(null);
              }}
            >
              {confirmState?.opts.okText ?? '确定'}
            </Button>
          </>
        }
      >
        <div style={{ fontSize: 12.5, color: 'var(--text-2)', lineHeight: 1.7 }}>{confirmState?.opts.desc}</div>
      </Modal>
    </Ctx.Provider>
  );
}
