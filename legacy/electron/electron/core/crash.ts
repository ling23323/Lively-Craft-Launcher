import fs from 'node:fs';
import path from 'node:path';
import type { CrashKind, CrashReport, CrashSection } from '../../src/shared/types';

interface Analysis {
  kind: CrashKind;
  summary: string;
  sections: CrashSection[];
  suggestions: string[];
}

const MISSING_DEP = /Mod '([^']+)'[^,;]*?requires (?:version )?(any version|[\w.+\-]+)(?: or (?:later|newer))? of ([a-z0-9_\-]+), which is missing!/i;
const MISSING_DEP_2 = /requires (?:version )?(any version|[\w.+\-]+)(?: or (?:later|newer))? of ([a-z0-9_\-]+), which is missing!/i;

/** 崩溃日志特征：Minecraft 崩溃报告头 / JVM 致命错误 */
const CRASH_LOG_MARKERS = /---- Minecraft Crash Report ----|A fatal error has been detected by the Java Runtime/i;

/** 日志中是否包含崩溃特征（即使退出码为 0 也据此判定崩溃） */
export function looksLikeCrash(lines: string[]): boolean {
  return CRASH_LOG_MARKERS.test(lines.join('\n'));
}

/** 是否需要生成崩溃报告：非 0 退出码，或日志中出现崩溃特征 */
export function shouldMakeReport(lines: string[], exitCode: number | null): boolean {
  return (exitCode !== null && exitCode !== 0) || looksLikeCrash(lines);
}

export function analyzeLog(lines: string[], exitCode: number | null): Analysis {
  const text = lines.join('\n');
  const tail = lines.slice(-120).join('\n');

  const dep = tail.match(MISSING_DEP);
  if (dep) {
    const rawName = dep[1];
    const modName = rawName.replace(/\s*\([^)]*\)\s*$/, '');
    const modId = rawName.match(/\(([^)]+)\)/)?.[1] ?? modName;
    const requiredVersion = dep[2];
    const depId = dep[3];
    return {
      kind: 'missing-dependency',
      summary: `“${modName}” 需要依赖 ${depId}，但当前实例中没有找到它。`,
      sections: [
        {
          label: '缺少必要模组或依赖',
          text: `${modName} (${modId}) 需要依赖 ${depId} ${requiredVersion}，但当前实例未安装该依赖。`,
          tone: 'warn',
        },
        { label: '原始原因', text: dep[0] },
        { label: 'Loader 建议', text: `Install ${depId}, version ${requiredVersion === 'any version' ? 'any' : requiredVersion} or later.`, tone: 'muted' },
      ],
      suggestions: [`自动下载并安装 ${depId}`, `禁用 ${modName} 后重试启动`, '查看完整崩溃报告以确认其他冲突'],
    };
  }
  const dep2 = tail.match(MISSING_DEP_2);
  if (dep2) {
    const [, requiredVersion, depId] = dep2;
    return {
      kind: 'missing-dependency',
      summary: `缺少依赖 ${depId}，游戏在加载时中止。`,
      sections: [
        { label: '缺少必要模组或依赖', text: `当前实例缺少 ${depId}（需要 ${requiredVersion}），加载器因此中止启动。`, tone: 'warn' },
        { label: '原始原因', text: dep2[0] },
      ],
      suggestions: [`自动下载并安装 ${depId}`, '使用「检查模组依赖」补齐前置', '禁用最近安装的模组后重试'],
    };
  }

  if (/UnsupportedClassVersionError|has been compiled by a more recent version of the Java Runtime/i.test(text)) {
    const m = text.match(/class file version (\d+)/i);
    const major = m ? Number(m[1]) - 44 : 0;
    return {
      kind: 'java-version',
      summary: `游戏使用的 Java 版本过低${major ? `（需要 Java ${major}）` : ''}。`,
      sections: [
        { label: 'Java 版本不匹配', text: '模组或游戏本体由更高版本的 Java 编译，当前 Java 无法加载这些类文件。', tone: 'warn' },
        { label: '原始原因', text: (text.match(/.{0,160}UnsupportedClassVersionError.{0,220}/s) ?? [''])[0] || tail.slice(-400) },
        { label: '建议', text: '在设置中选择对应的 Java（1.20.5+ 需要 Java 21，1.17+ 需要 Java 17，1.12.2 需要 Java 8）。', tone: 'muted' },
      ],
      suggestions: ['切换到合适版本的 Java', '在设置中启用「自动选择 Java」', '强制启动可能导致更多崩溃'],
    };
  }

  if (/OutOfMemoryError/i.test(text)) {
    return {
      kind: 'memory',
      summary: '游戏因内存不足而崩溃。',
      sections: [
        { label: '内存不足', text: 'Java 堆内存耗尽，常见于大型整合包或渲染距离过高。', tone: 'warn' },
        { label: '原始原因', text: (text.match(/.{0,120}OutOfMemoryError.{0,200}/s) ?? [''])[0] },
      ],
      suggestions: ['在实例设置中提高分配内存（整合包建议 6–10 GB）', '降低渲染距离或关闭光影', '关闭占用内存的后台程序'],
    };
  }

  if (/OptiFine|optifine/i.test(text) && /(mixin|conflict|crash)/i.test(text)) {
    return {
      kind: 'optifine',
      summary: 'OptiFine 与其他渲染模组（Sodium / Iris 等）发生冲突。',
      sections: [
        { label: '模组冲突', text: 'OptiFine 与 Sodium / Iris / Embeddium 等渲染优化模组不能同时安装。', tone: 'warn' },
        { label: '原始原因', text: (text.match(/.{0,120}OptiFine.{0,200}/i) ?? [''])[0] },
      ],
      suggestions: ['移除 OptiFine 或改用 Iris + Sodium', '检查 mods 目录中重复的渲染模组'],
    };
  }

  if (/ModResolutionException|Duplicate mods|Missing or unsupported mandatory dependencies/i.test(text)) {
    return {
      kind: 'mod-conflict',
      summary: '加载器解析模组依赖失败，存在冲突或缺失。',
      sections: [
        { label: '模组解析失败', text: '加载器在启动前校验模组依赖时失败，常见于版本不匹配或重复安装。', tone: 'warn' },
        { label: '原始原因', text: (text.match(/.{0,120}(ModResolutionException|Duplicate mods).{0,260}/s) ?? [''])[0] },
      ],
      suggestions: ['禁用最近安装的模组后重试', '使用「检查模组依赖」补齐前置', '确认所有模组支持当前游戏版本'],
    };
  }

  if (/GLFW|OpenGL|Pixel format|Failed to create window|显卡/i.test(text)) {
    return {
      kind: 'graphics-driver',
      summary: '图形驱动或 OpenGL 初始化失败。',
      sections: [
        { label: '图形设备异常', text: '游戏无法创建渲染窗口，通常是显卡驱动或远程桌面环境导致。', tone: 'warn' },
        { label: '原始原因', text: (text.match(/.{0,100}(GLFW|OpenGL).{0,200}/i) ?? [''])[0] },
      ],
      suggestions: ['更新显卡驱动', '在远程桌面下改用「软件渲染」启动', '降低图形设置或关闭光影'],
    };
  }

  return {
    kind: 'unknown',
    summary: exitCode ? `游戏异常退出（退出码 ${exitCode}）。` : '游戏异常退出，未能自动定位原因。',
    sections: [
      { label: '退出信息', text: `退出码：${exitCode ?? '未知'}`, tone: 'muted' },
      { label: '日志末尾', text: lines.slice(-25).join('\n') || '（没有捕获到日志）' },
    ],
    suggestions: ['查看完整日志以定位错误', '尝试禁用最近安装的模组', '在设置中开启崩溃分析并再次启动'],
  };
}

/**
 * 生成崩溃报告（调用方可用 shouldMakeReport 判断是否需要，退出码为 0 但日志含崩溃特征时同样生成）。
 * title 固定为「游戏异常退出」，kind 沿用现有日志规则匹配，匹配不到即为 unknown。
 */
export function makeReport(input: {
  instanceId: string;
  exitCode: number | null;
  lines: string[];
  logsDir: string;
}): CrashReport {
  const crashed = shouldMakeReport(input.lines, input.exitCode);
  const analysis = analyzeLog(input.lines, input.exitCode);
  const id = `${Date.now().toString(36)}`;
  fs.mkdirSync(input.logsDir, { recursive: true });
  const logPath = path.join(input.logsDir, `crash-${id}.log`);
  try {
    fs.writeFileSync(logPath, input.lines.join('\n'), 'utf8');
  } catch {
    /* ignore */
  }
  return {
    id,
    instanceId: input.instanceId,
    createdAt: Date.now(),
    title: crashed ? '游戏异常退出' : '游戏退出',
    kind: analysis.kind,
    summary: analysis.summary,
    sections: analysis.sections,
    suggestions: analysis.suggestions,
    rawLogPath: logPath,
    exitCode: input.exitCode ?? undefined,
  };
}
