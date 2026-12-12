import { contextBridge, ipcRenderer } from 'electron';

const invoke = (channel: string, ...args: unknown[]) => ipcRenderer.invoke(channel, ...args);

function on<T extends unknown[]>(channel: string, cb: (...args: T) => void) {
  const listener = (_e: unknown, ...args: unknown[]) => cb(...(args as T));
  ipcRenderer.on(channel, listener as never);
  return () => ipcRenderer.removeListener(channel, listener as never);
}

const api = {
  bootstrap: () => invoke('bootstrap'),

  window: {
    minimize: () => ipcRenderer.send('window:minimize'),
    toggleMaximize: () => ipcRenderer.send('window:toggleMaximize'),
    close: () => ipcRenderer.send('window:close'),
    isMaximized: () => invoke('window:isMaximized'),
    onMaximizeChange: (cb: (max: boolean) => void) => on<[boolean]>('window:maximize', cb),
  },

  shell: {
    openExternal: (url: string) => invoke('shell:openExternal', url),
    openPath: (p: string) => invoke('shell:openPath', p),
    showItemInFolder: (p: string) => invoke('shell:showItemInFolder', p),
    pickFolder: () => invoke('shell:pickFolder'),
    pickFiles: (filters?: { name: string; extensions: string[] }[]) => invoke('shell:pickFiles', filters),
  },

  instances: {
    create: (input: unknown) => invoke('instances:create', input),
    remove: (id: string) => invoke('instances:remove', id),
    update: (id: string, patch: unknown) => invoke('instances:update', id, patch),
    duplicate: (id: string) => invoke('instances:duplicate', id),
    scanMods: (id: string) => invoke('instances:scanMods', id),
    toggleMod: (id: string, fileName: string, enabled: boolean) => invoke('instances:toggleMod', id, fileName, enabled),
    removeMod: (id: string, fileName: string) => invoke('instances:removeMod', id, fileName),
    importMods: (id: string) => invoke('instances:importMods', id),
    browse: (id: string, kind: string) => invoke('instances:browse', id, kind),
    backup: (id: string, note?: string) => invoke('instances:backup', id, note),
    backups: (id: string) => invoke('instances:backups', id),
    restoreBackup: (id: string, backupId: string) => invoke('instances:restoreBackup', id, backupId),
    openFolder: (id: string, sub?: string) => invoke('instances:openFolder', id, sub),
  },

  versions: {
    list: (type: string) => invoke('versions:list', type),
    loaders: (version: string) => invoke('versions:loaders', version),
  },

  launcher: {
    launch: (opts: unknown) => invoke('launcher:launch', opts),
    kill: () => invoke('launcher:kill'),
    onStage: (cb: (s: unknown) => void) => on<[unknown]>('launcher:stage', cb),
    onLog: (cb: (line: string, stream: 'stdout' | 'stderr') => void) => on<[string, 'stdout' | 'stderr']>('launcher:log', cb),
    onExit: (cb: (code: number | null) => void) => on<[number | null]>('launcher:exit', cb),
  },

  accounts: {
    addOffline: (name: string) => invoke('accounts:addOffline', name),
    beginMicrosoft: (clientId?: string) => invoke('accounts:beginMicrosoft', clientId),
    completeMicrosoft: (deviceCode: string) => invoke('accounts:completeMicrosoft', deviceCode),
    addThirdParty: (input: unknown) => invoke('accounts:addThirdParty', input),
    refresh: (id: string) => invoke('accounts:refresh', id),
    remove: (id: string) => invoke('accounts:remove', id),
    setActive: (id: string) => invoke('accounts:setActive', id),
    uploadSkin: (id: string, file: string, model: 'classic' | 'slim') => invoke('accounts:uploadSkin', id, file, model),
    listSkins: () => invoke('accounts:listSkins'),
    importSkin: (file?: string) => invoke('accounts:importSkin', file),
    applySkin: (accountId: string, skinId: string) => invoke('accounts:applySkin', accountId, skinId),
    removeSkin: (skinId: string) => invoke('accounts:removeSkin', skinId),
  },

  servers: {
    list: () => invoke('servers:list'),
    add: (input: unknown) => invoke('servers:add', input),
    remove: (id: string) => invoke('servers:remove', id),
    update: (id: string, patch: unknown) => invoke('servers:update', id, patch),
    ping: (id: string) => invoke('servers:ping', id),
    pingAll: () => invoke('servers:pingAll'),
    join: (id: string) => invoke('servers:join', id),
  },

  resources: {
    search: (query: unknown) => invoke('resources:search', query),
    install: (item: unknown) => invoke('resources:install', item),
    checkDependencies: (item: unknown) => invoke('resources:checkDependencies', item),
  },

  modpacks: {
    search: (q: string, source?: string) => invoke('modpacks:search', q, source),
    install: (input: unknown) => invoke('modpacks:install', input),
    deployServer: (input: unknown) => invoke('modpacks:deployServer', input),
    serverStatus: (input: unknown) => invoke('modpacks:serverStatus', input),
    serverAction: (input: unknown) => invoke('modpacks:serverAction', input),
    onServerLog: (cb: (line: string) => void) => on<[string]>('modpacks:serverLog', cb),
  },

  java: {
    detect: () => invoke('java:detect'),
    add: (p: string) => invoke('java:add', p),
  },

  crash: {
    report: (input: unknown) => invoke('crash:report', input),
    list: (instanceId?: string) => invoke('crash:list', instanceId),
    export: (reportId: string) => invoke('crash:export', reportId),
    onReport: (cb: (r: unknown) => void) => on<[unknown]>('crash:report', cb),
  },

  config: {
    getProfile: (instanceId: string) => invoke('config:getProfile', instanceId),
    saveProfile: (instanceId: string, patch: unknown) => invoke('config:saveProfile', instanceId, patch),
    syncTo: (ids: string[]) => invoke('config:syncTo', ids),
  },

  settings: {
    get: () => invoke('settings:get'),
    save: (patch: unknown) => invoke('settings:save', patch),
  },

  app: {
    version: () => invoke('app:version'),
    checkUpdate: () => invoke('app:checkUpdate'),
    stats: () => invoke('app:stats'),
    notify: (title: string, body: string) => invoke('app:notify', title, body),
  },

  tasks: {
    list: () => invoke('tasks:list'),
    onUpdate: (cb: (t: unknown) => void) => on<[unknown]>('task:update', cb),
  },
};

contextBridge.exposeInMainWorld('lcl', api);
