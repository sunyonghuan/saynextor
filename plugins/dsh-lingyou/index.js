import { execFile, spawn } from 'node:child_process';
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';

const execFileAsync = promisify(execFile);

const PLUGIN_DIR = path.dirname(fileURLToPath(import.meta.url));
const DEFAULT_CLI_PATH = './runtime/LeanYou.exe';
const COMMAND_NAMES = [
  'help',
  'list',
  'anims',
  'models',
  'model',
  'play',
  'pin',
  'queue',
  'idle',
  'stop',
  'speed',
  'reload',
  'size',
  'move',
  'topmost',
  'behavior',
  'status',
  'exit',
];

const COMMAND_REFERENCE = [
  '## 灵悠桌宠（LeanYou）',
  '用户本机的灵悠桌宠已通过 `leanyou` 工具接入。调用时把子命令写入 `command`，其余参数按 CLI 顺序写入 `args` 字符串数组；工具会直接执行 LeanYou.exe 并返回原始输出。',
  '',
  '可用命令：',
  '- `help`：显示全部命令。',
  '- `list`：按分组列出全部动作代码。',
  '- `anims [代码 | groups | check]`：动作总览，或查看单个动作、分组、校验配置。',
  '- `models`：列出可用模型（当前模型带 *）。',
  '- `model <名>`：切换模型并写回 model.config.json。',
  '- `play <动作> [once|pin]`：播放动作；不带 once 会循环，once 播完回待机，pin 常驻。',
  '- `pin` / `pin off`：查看或解除常驻（unpin 同义）。',
  '- `queue <a> <b> ...`：依次播放多个动作。',
  '- `idle` / `stop`：停止当前动作并回待机。',
  '- `speed [x|reset]`：查看或设置会话倍率（0.2~4.0，不写盘）。',
  '- `reload`：热重载 animations.json 与帧目录。',
  '- `size <120-1000>`：设置桌宠显示高度（像素）。',
  '- `move <x> <y>`：移动到屏幕物理坐标（左上角）。',
  '- `topmost [on|off]`：查看或设置窗口置顶（持久化）。',
  '- `behavior [on|off]`：查看行为引擎摘要，或暂停、恢复自动表演。',
  '- `status`：读取当前状态、当前动作、大小、位置、模型与速度。',
  '- `exit`：先播告别动作再退出桌宠。',
  '',
  '使用约束：',
  '- 播放动作前先用 `status` 和 `list`（或 `anims`）确认当前状态和动作代码，不要猜动作代码。',
  '- `play` 不带 `once` 会持续循环；临时表演优先用 `once`。',
  '- `exit` 会关闭桌宠；`model`、`size`、`move`、`topmost`、`behavior`、`pin` 会改变用户桌面状态，只在用户明确要求时执行。',
  '- 本工具不会在调用失败时自动重启桌宠；若 `status` 返回“灵悠未运行”，请告知用户。',
].join('\n');

function normalizeConfig(config = {}) {
  const configuredCliPath = typeof config.cliPath === 'string' && config.cliPath.trim()
    ? config.cliPath.trim()
    : DEFAULT_CLI_PATH;
  // Runtime paths are resolved against the plugin directory, so the bundle does
  // not depend on the original LeanYou installation folder.
  const cliPath = path.isAbsolute(configuredCliPath)
    ? configuredCliPath
    : path.resolve(PLUGIN_DIR, configuredCliPath);
  const rawWelcome = Array.isArray(config.welcomeArgs) ? config.welcomeArgs : ['play', 'greet', 'once'];
  const welcomeArgs = rawWelcome.map((value) => String(value)).filter((value) => value.length > 0);
  const positive = (value, fallback, max) => {
    const parsed = Number(value);
    return Number.isFinite(parsed) && parsed > 0 ? Math.min(parsed, max) : fallback;
  };
  return {
    cliPath,
    cliDir: path.dirname(cliPath),
    imageName: path.basename(cliPath),
    welcomeArgs,
    readyTimeoutMs: positive(config.readyTimeoutMs, 20000, 120000),
    commandTimeoutMs: positive(config.commandTimeoutMs, 30000, 120000),
    maxOutputChars: positive(config.maxOutputChars, 16000, 200000),
  };
}

function isNotRunningOutput(text) {
  return /灵悠未运行|命令发送失败/.test(text);
}

function truncateOutput(output, limit) {
  if (output.length <= limit) return output;
  return `${output.slice(0, limit)}\n…（已截断，共 ${output.length} 字符）`;
}

function runCli(cliPath, argv, { cwd, timeoutMs, signal }) {
  return new Promise((resolve, reject) => {
    const options = {
      cwd,
      encoding: 'utf8',
      maxBuffer: 1024 * 1024,
      timeout: timeoutMs,
      windowsHide: true,
    };
    if (signal) options.signal = signal;

    execFile(cliPath, argv, options, (error, stdout, stderr) => {
      if (error && (error.name === 'AbortError' || error.code === 'ABORT_ERR')) {
        reject(error);
        return;
      }

      let output = [stdout, stderr].filter(Boolean).join('\n').trim();
      let exitCode = 0;
      if (error) {
        exitCode = typeof error.code === 'number' ? error.code : -1;
        if (!output) output = error.message;
        else if (error.killed || error.signal) output += '\n[命令超时]';
      }
      resolve({ exitCode, output });
    });
  });
}

function abortableDelay(ms, signal) {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) {
      reject(signal.reason ?? new Error('操作已取消。'));
      return;
    }
    const timer = setTimeout(() => {
      signal?.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    const onAbort = () => {
      clearTimeout(timer);
      signal?.removeEventListener('abort', onAbort);
      reject(signal.reason ?? new Error('操作已取消。'));
    };
    signal?.addEventListener('abort', onAbort, { once: true });
  });
}

function hasProcessLine(text, imageName) {
  const prefix = `"${imageName.toLowerCase()}"`;
  return text.split(/\r?\n/).some((line) => line.trim().toLowerCase().startsWith(prefix));
}

async function detectProcess(cfg, signal) {
  try {
    const { stdout } = await execFileAsync('tasklist', [
      '/FI',
      `IMAGENAME eq ${cfg.imageName}`,
      '/NH',
      '/FO',
      'CSV',
    ], {
      encoding: 'utf8',
      timeout: 5000,
      windowsHide: true,
      signal,
    });
    return hasProcessLine(stdout, cfg.imageName);
  } catch (error) {
    if (signal?.aborted || error?.name === 'AbortError') throw error;
    // tasklist can be unavailable in a restricted Windows environment; fall back
    // to asking the CLI itself whether a pipe server is responding.
    const result = await runCli(cfg.cliPath, ['status'], {
      cwd: cfg.cliDir,
      timeoutMs: 5000,
      signal,
    });
    return result.exitCode === 0 && !isNotRunningOutput(result.output);
  }
}

function launchPet(cfg) {
  return new Promise((resolve, reject) => {
    let child;
    try {
      child = spawn(cfg.cliPath, [], {
        cwd: cfg.cliDir,
        detached: true,
        stdio: 'ignore',
        windowsHide: true,
      });
    } catch (error) {
      reject(error);
      return;
    }
    child.once('error', reject);
    child.once('spawn', () => {
      child.unref();
      resolve(child.pid);
    });
  });
}

async function waitUntilReady(cfg, signal, timeoutMs = cfg.readyTimeoutMs) {
  const deadline = Date.now() + timeoutMs;
  let lastOutput = '';
  while (Date.now() < deadline) {
    if (signal?.aborted) throw signal.reason ?? new Error('操作已取消。');
    const result = await runCli(cfg.cliPath, ['status'], {
      cwd: cfg.cliDir,
      timeoutMs: 5000,
      signal,
    });
    lastOutput = result.output;
    if (result.exitCode === 0 && !isNotRunningOutput(result.output) && /(?:^|\s)(?:ver|state)=/.test(result.output)) {
      return result;
    }
    await abortableDelay(350, signal);
  }
  const detail = lastOutput ? `：${lastOutput.slice(0, 300)}` : '';
  throw new Error(`等待灵悠桌宠响应超时${detail}`);
}

async function bootstrap(cfg, state, signal) {
  if (!existsSync(cfg.cliPath)) {
    state.phase = 'error';
    state.detail = `找不到 LeanYou CLI：${cfg.cliPath}`;
    return;
  }

  const running = await detectProcess(cfg, signal);
  if (signal.aborted) return;

  if (!running) {
    state.phase = 'launching';
    state.detail = '未检测到灵悠进程，正在启动…';
    await launchPet(cfg);
    state.launchedByPlugin = true;
    await waitUntilReady(cfg, signal);
    state.phase = 'running';
    state.detail = '灵悠已启动；启动问候由桌宠自身播放。';
    return;
  }

  state.phase = 'welcoming';
  state.detail = '灵悠已在运行，正在播放问候动画…';
  await waitUntilReady(cfg, signal, Math.min(cfg.readyTimeoutMs, 10000));

  if (cfg.welcomeArgs.length === 0) {
    state.phase = 'running';
    state.welcomePlayed = true;
    state.detail = '灵悠已在运行（未配置问候命令）。';
    return;
  }

  const result = await runCli(cfg.cliPath, cfg.welcomeArgs, {
    cwd: cfg.cliDir,
    timeoutMs: cfg.commandTimeoutMs,
    signal,
  });
  state.welcomePlayed = result.exitCode === 0 && !isNotRunningOutput(result.output);
  state.welcomeOutput = result.output;
  state.phase = 'running';
  state.detail = state.welcomePlayed
    ? '灵悠已在运行，已播放问候动画。'
    : `灵悠已在运行，但问候动画未确认播放：${result.output.slice(0, 300)}`;
}

function parseSkillFile(filePath, runtimeDir) {
  const raw = readFileSync(filePath, 'utf8');
  const match = /^---\r?\n([\s\S]*?)\r?\n---\r?\n?([\s\S]*)$/.exec(raw);
  if (!match) throw new Error('缺少 YAML front matter');
  const fields = {};
  for (const line of match[1].split(/\r?\n/)) {
    const field = /^([A-Za-z0-9_-]+):\s*(.*)$/.exec(line);
    if (field) fields[field[1]] = field[2].trim();
  }
  const name = fields.name;
  const description = fields.description;
  if (!name || !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(name)) {
    throw new Error('front matter 缺少合法的 name');
  }
  if (!description) throw new Error('front matter 缺少 description');
  const body = match[2].replace(/^\s+/, '');
  const note = [
    '> 本技能由“灵悠”DSH 插件内置，LeanYou 运行目录为：',
    `> \`${runtimeDir}\``,
    '> 下文示例里的 `docs/skills/...`、`model/...`、`leanyou.exe` 等相对路径，均以该目录为工作目录。',
    '',
  ].join('\n');
  return {
    name,
    description,
    content: `${note}${body}`,
    path: filePath,
    source: 'bundled',
    provider: 'dsh-lingyou',
    resourceBase: { kind: 'directory', path: runtimeDir },
    invocation: {
      modelInvocable: true,
      userInvocable: fields['user-invocable'] !== 'false',
    },
    metadata: fields.license ? { license: fields.license } : undefined,
  };
}

function loadBundledSkills(cfg) {
  const skillsRoot = path.join(cfg.cliDir, 'docs', 'skills');
  if (!existsSync(skillsRoot)) return [];
  const skills = [];
  for (const entry of readdirSync(skillsRoot, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const skillDir = path.join(skillsRoot, entry.name);
    const skillFile = path.join(skillDir, 'SKILL.md');
    if (!existsSync(skillFile)) continue;
    try {
      skills.push(parseSkillFile(skillFile, cfg.cliDir));
    } catch (error) {
      console.warn(`[leanyou-cli] 跳过技能 ${entry.name}：${error instanceof Error ? error.message : String(error)}`);
    }
  }
  return skills;
}

function validateToolArguments(args) {
  if (args === null || typeof args !== 'object' || Array.isArray(args)) {
    throw new TypeError('工具参数必须是 JSON 对象。');
  }
  for (const key of Object.keys(args)) {
    if (key !== 'command' && key !== 'args') throw new TypeError(`不支持的参数：${key}`);
  }
  if (typeof args.command !== 'string' || !COMMAND_NAMES.includes(args.command)) {
    throw new TypeError(`command 必须是以下之一：${COMMAND_NAMES.join(', ')}`);
  }
  const rawArgs = args.args === undefined ? [] : args.args;
  if (!Array.isArray(rawArgs)) throw new TypeError('args 必须是字符串数组。');
  if (rawArgs.length > 24) throw new RangeError('args 最多 24 项。');
  const normalized = rawArgs.map((value, index) => {
    if (typeof value !== 'string' && typeof value !== 'number' && typeof value !== 'boolean') {
      throw new TypeError(`args[${index}] 必须是字符串、数字或布尔值。`);
    }
    const text = String(value);
    if (text.length > 500) throw new RangeError(`args[${index}] 最多 500 字符。`);
    return text;
  });
  return { command: args.command, argv: [args.command, ...normalized] };
}

export const name = 'dsh-lingyou';
export const inject = ['tools', 'systemPrompt'];

export function apply(ctx, config = {}) {
  const cfg = normalizeConfig(config);
  const state = {
    phase: 'starting',
    detail: '正在检查灵悠桌宠…',
    launchedByPlugin: false,
    welcomePlayed: false,
  };
  let startupPromise = Promise.resolve();

  ctx.effect(() => {
    const lifetime = new AbortController();
    startupPromise = bootstrap(cfg, state, lifetime.signal).catch((error) => {
      if (lifetime.signal.aborted) return;
      state.phase = 'error';
      state.detail = error instanceof Error ? error.message : String(error);
      console.warn(`[leanyou-cli] ${state.detail}`);
    });
    return () => lifetime.abort(new Error('LeanYou 插件正在卸载。'));
  });

  ctx.effect(() => {
    const stopPrompt = ctx.systemPrompt.section({
      name: 'leanyou-cli',
      order: 900,
      text: COMMAND_REFERENCE,
    });
    const stopTool = ctx.tools.register({
      name: 'leanyou',
      description: '控制用户 Windows 桌面上的灵悠（LeanYou）桌宠。用 command 选择 CLI 子命令、args 传参，返回 CLI 原始输出。命令语法与使用约束见上下文中的灵悠命令表。',
      parameters: {
        type: 'object',
        properties: {
          command: {
            type: 'string',
            enum: COMMAND_NAMES,
            description: '要执行的 LeanYou 子命令。',
          },
          args: {
            type: 'array',
            items: { type: 'string' },
            description: '追加在子命令后的参数，按 CLI argv 顺序传入。例如播放一次问候：command="play", args=["greet","once"]。',
          },
        },
        required: ['command'],
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: {
            command: { type: 'string' },
            args: { type: 'array', items: { type: 'string' } },
            ok: { type: 'boolean' },
            exitCode: { type: 'integer' },
            output: { type: 'string' },
          },
          required: ['command', 'args', 'ok', 'exitCode', 'output'],
        },
        render(_args, value) {
          const invocation = [value.command, ...value.args].join(' ');
          return [{
            type: 'text',
            text: [
              `LeanYou: ${invocation}`,
              `exitCode: ${value.exitCode}`,
              value.output || '（无输出）',
            ].join('\n'),
          }];
        },
      },
      timeoutMs: cfg.commandTimeoutMs + 5000,
      presentCall(args) {
        return {
          card: 'generic',
          title: `灵悠：${args.command}`,
          kind: 'execute',
          rawInput: args,
        };
      },
      async execute(args, exec) {
        const { command, argv } = validateToolArguments(args);
        await startupPromise.catch(() => {});
        exec.signal?.throwIfAborted();
        const result = await runCli(cfg.cliPath, argv, {
          cwd: cfg.cliDir,
          timeoutMs: cfg.commandTimeoutMs,
          signal: exec.signal,
        });
        return {
          command,
          args: argv.slice(1),
          ok: result.exitCode === 0 && !isNotRunningOutput(result.output),
          exitCode: result.exitCode,
          output: truncateOutput(result.output, cfg.maxOutputChars),
        };
      },
    });
    return () => {
      stopTool?.();
      stopPrompt?.();
    };
  });

  if (typeof ctx.inject === 'function') {
    ctx.inject(['skills'], (skillsCtx) => {
      for (const skill of loadBundledSkills(cfg)) {
        skillsCtx.skills.register(skill);
      }
    });
  }
}
