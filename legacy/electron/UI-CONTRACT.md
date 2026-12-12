# Lively Craft Launcher · 渲染层开发契约

本文件供并行开发的页面作者阅读。**只读**，不要修改本文件以外的共享基础设施。

## 你是谁、要做什么

你在为一个 Electron + React 18 + TypeScript 的 Minecraft 桌面启动器写**页面**。视觉基调：
深色、玻璃拟态、圆角卡片、橙色强调色（#ff7a2f），大标题、精致排版；浅色主题也要可用。
界面语言：简体中文。内容要像真实产品（真实的 Minecraft 版本号、模组名、服务器名），不要 lorem ipsum。

## 现有文件（可读，禁止修改）

| 文件 | 内容 |
| --- | --- |
| `src/components/ui.tsx` | 全部通用组件与 `api` 桥接 |
| `src/components/shell.tsx` `shell.css` | 左侧导航、标题栏、状态栏 |
| `src/styles/tokens.css` | 颜色 / 圆角 / 阴影 / 字体 CSS 变量 |
| `src/styles/ui.css` | 按钮、卡片、徽标、开关、滑块、标签页、弹窗等基础类 |
| `src/styles/global.css` | 页面骨架 `.page`、排版工具类 |
| `src/state/app.tsx` | `useApp()` 数据与设置 |
| `src/state/router.tsx` | `useRouter()` 路由 |
| `src/components/dialogs.tsx` | `useDialogs()`：启动、崩溃分析、前置依赖、Java 版本、确认框 |
| `src/shared/types.ts` | 全部领域类型 |
| `src/shared/fixtures.ts` | 演示数据（预览模式用） |
| `src/shared/format.ts` | `formatPlayTime/formatRelative/formatBytes/formatCount/loaderLabel` |
| `src/pages/HomePage.tsx` + `home.css` | 已完成页面，**照此风格写** |

## 你可以创建的文件

只创建/修改分配给你的页面文件：`src/pages/XxxPage.tsx` 与 `src/pages/XxxPage.css`。
不要动 `App.tsx`、`package.json`、`vite.config.ts`、任何 `src/components/*`、`src/state/*`、`src/shared/*`。
如果你觉得共享组件缺东西，就在自己的页面里写局部组件 / 局部 CSS 类（类名加页面前缀，如 `.res-`、`.srv-`、`.acc-`、`.set-`、`.cfg-`、`.dl-`）。

## 页面组件签名（App.tsx 已按此调用，必须一致）

```tsx
export function ResourcesPage({ tab }: { tab?: string })           // tab: mod | resourcepack | shader | world | modpack
export function ServersPage({ tab }: { tab?: string })             // tab: servers | join
export function AccountsPage()                                     // 无 props
export function SettingsPage({ tab }: { tab?: string })            // tab: launch | download | appearance | account | join | data | about
export function ConfigPage({ instanceId }: { instanceId?: string })
export function DownloadPage()
```

每个页面根元素：`<div className="page page-enter">…</div>`（`.page` 已提供滚动与内边距 24px 30px 36px）。

**tab 同步**：页面内切换标签时应调用 `navigate(<page>, { tab })`，并把 `tab` prop 作为初始值；
`useEffect` 里监听 prop 变化即可。参考实现：

```tsx
const { navigate } = useRouter();
const active = tab && TABS.some(t => t.id === tab) ? tab : 'mod';
const change = (id: string) => navigate('resources', { tab: id });
```

## 可用组件（从 `../components/ui` 导入）

```ts
Icon({ as, size, strokeWidth })            // 包装 lucide-react 图标
Button({ variant: 'primary'|'secondary'|'ghost'|'soft'|'danger', size: 'sm'|'md'|'lg', icon, iconRight, block, ...buttonProps })
IconButton({ icon, label, active, ...buttonProps })
Card({ pad, hover, glass, className, ...divProps })
PageHead({ eyebrow, title, desc, actions })
SectionHead({ title, desc, action })
Badge({ tone: 'default'|'accent'|'green'|'blue'|'purple'|'red'|'outline', dot, children })
Toggle({ checked, onChange, disabled })
Slider({ value, min, max, step, onChange, suffix })
Progress({ value, indeterminate })
Tabs({ items: {id,label,count?}[], value, onChange })
Segmented({ items: {id,label}[], value, onChange, solid })
SearchInput({ value, onChange, placeholder, onEnter })
Field({ label, desc, children, inline })   // 设置项一行，底部自带分隔线
Notice({ tone: 'info'|'warn'|'danger'|'accent', icon, children })
EmptyState({ icon, title, desc, action })
Tile({ tone: 'default'|'accent'|'blue'|'green'|'purple', size, children })
Stat({ value, label, accent })
Modal({ open, onClose, title, desc, footer, width, children })
useToast() -> { push(text, 'ok'|'error'|'info') }
SkinAvatar({ src, size, radius })
api: LclApi        // 见 src/shared/types.ts 的接口定义
```

```ts
const { instances, accounts, servers, skins, settings, news, stats, java, activeInstance,
        activeAccount, activeInstanceId, activeAccountId, setActiveInstance, setActiveAccount,
        setInstances, setAccounts, setSkins, setServers, patchInstance, saveSettings, theme } = useApp();
const { navigate, route } = useRouter();
const { launch, showCrash, showDeps, showJava, confirm } = useDialogs();
```

## 数据接口（`api`）

页面里所有「真实操作」都通过 `api`（已在 Electron 里走 IPC、在浏览器预览里走 mock）。
关键方法（完整签名读 `src/shared/types.ts`）：

- `api.resources.search({ kind, q, gameVersion, loader, offset })`
- `api.resources.checkDependencies({ id, kind, instanceId, source })` → `{ item, missing }`
- `api.resources.install({ id, kind, instanceId, source })`
- `api.modpacks.search(q, source)` / `api.modpacks.install({ id, source, name, mode })` / `api.modpacks.deployServer({ instanceId, port, eula })`
- `api.servers.add/update/remove/ping/pingAll/join`
- `api.accounts.addOffline/beginMicrosoft/completeMicrosoft/addThirdParty/refresh/remove/setActive/uploadSkin`
- `api.accounts.listSkins/importSkin/applySkin/removeSkin`
- `api.browser…` 不存在；文件选择用 `api.shell.pickFiles()` / `api.shell.pickFolder()`
- `api.config.getProfile(instanceId)` / `api.config.saveProfile` / `api.config.syncTo`
- `api.settings.save(patch)`
- `api.tasks.onUpdate(cb)` / `api.tasks.list()`
- `api.versions.list(type)` / `api.versions.loaders(version)`
- `api.instances.create({ name, version, loader, loaderVersion, icon })`

mock 模式下这些方法会给出**合理的延迟与结果**，所以交互要处理 pending 状态（按钮 loading、骨架或进度条），
并用 `useToast()` 反馈成功/失败。演示数据在 `src/shared/fixtures.ts`，如需更多演示内容，
请**在你的页面文件里**写局部常量数组，不要改 fixtures。

## 视觉规则

1. 使用 CSS 变量，不要硬编码颜色：`var(--text)`、`var(--text-3)`、`var(--surface)`、`var(--surface-2)`、
   `var(--border)`、`var(--accent)`、`var(--accent-soft)`、`var(--green)`、`var(--blue)`、`var(--red)`、
   `var(--radius)`、`var(--radius-lg)`、`var(--radius-xl)`、`var(--shadow-md)` 等。
2. 卡片：`<Card pad>` 或 `<Card hover className="…">`；列表行用 `.list-row`（hover 高亮、分隔线）。
3. 标题层级：`PageHead` 的 h1 30px；区块标题用 `SectionHead`（h2 17px）；卡片标题 13px/700。
4. 间距：页面区块之间 24–28px，卡片内 14–18px，栅格 gap 12–16px。
5. 图标统一 lucide-react（`import { Server } from 'lucide-react'`），尺寸 14–18，strokeWidth 1.9。
6. 所有可点击元素要有 `:hover` 反馈与 `cursor: pointer`；禁用态降低透明度。
7. 浅色主题下不要用写死的白色/黑色文字，一律用变量。
8. 响应宽度 ≥1280px 不横向滚动；主内容区可用 `grid-template-columns: minmax(0,1fr) 340px` 这类布局。

## 质量要求

- TypeScript 严格模式通过（`tsc --noEmit`），不要 `any`（除非确实必要并加注释）。
- 不要引入新依赖、不要改 package.json。
- 不要运行 `pnpm install` / `vite` / `electron`（沙箱环境跑不了，会挂）。
- 文案要具体：真实的模组/服务器/版本/键位/参数，不要「示例1」「请输入」这种空壳。
- 页面在 1440×900 窗口、以及 1280×800 下都要好看、信息密度合理。

## 参考页面（HomePage）已实现的模式

- 大标题 hero + 右侧信息卡的分栏
- `<Card hover>` 卡片网格、徽标组合、`formatRelative` 时间
- 点击卡片 → `navigate('instances', { instanceId })`
- 启动按钮 `<Button variant="primary" icon={<Play size={16} fill="currentColor" />} onClick={() => void launch(id)}>启动游戏</Button>`
