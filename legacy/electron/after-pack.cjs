/**
 * electron-builder afterPack：删掉用不到的 Electron 资源，减小安装体积。
 * 保留 zh-CN / en-US 语言包，去掉其余 50 多个语言包与许可证文件。
 */
const fs = require('node:fs');
const path = require('node:path');

const KEEP_LOCALES = new Set(['zh-CN.pak', 'en-US.pak']);
const DROP_FILES = ['LICENSES.chromium.html'];

exports.default = async function afterPack(context) {
  const appOutDir = context.appOutDir;

  const localesDir = path.join(appOutDir, 'locales');
  if (fs.existsSync(localesDir)) {
    for (const file of fs.readdirSync(localesDir)) {
      if (!KEEP_LOCALES.has(file)) {
        try {
          fs.rmSync(path.join(localesDir, file), { force: true });
        } catch {
          /* ignore */
        }
      }
    }
  }

  for (const name of DROP_FILES) {
    try {
      fs.rmSync(path.join(appOutDir, name), { force: true });
    } catch {
      /* ignore */
    }
  }
};
