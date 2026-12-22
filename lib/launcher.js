// “大肥鱼种白饭”会话预设里的一个小插件：给这个预设的会话加 stardew_launch_game（开游戏）和 stardew_launch_coop（一键联机）两个工具。
// 游戏没开时，预设里连游戏的 MCP 客户端连不上，会话里一个游戏工具都没有，AI 只能干等；
// 有了它，AI 自己就能把游戏开起来、读存档。只在这个预设的会话里有，别的会话看不到。
//
// 预设注册时把这一行加进去（见 index.js 的 launcherRow）：
//   { id: 'stardew-launcher', name: 'dsh-stardew-blind-whale-farmer/launcher', config: { port, gamePath, toolTimeoutMinutes } }

import { defineTool } from './index.js'
import { waitCoop } from './coop.js'
import { launchGame } from './game-control.js'

export const name = 'dsh-stardew-blind-whale-farmer-launcher'

export const LAUNCH_TOOL = 'stardew_launch_game'
export const COOP_TOOL = 'stardew_launch_coop'

export function launchTool(config, launch = launchGame) {
  const port = Number(config?.port ?? 18080)
  const timeoutMs = Math.max(5, Number(config?.toolTimeoutMinutes ?? 16)) * 60 * 1000
  return defineTool({
    name: LAUNCH_TOOL,
    description:
      '启动《星露谷物语》并读取存档（通过 SMAPI，带“大肥鱼种白饭”模组）。游戏没开、你的工具列表里没有星露谷的游戏工具（get_state 等）时用它。'
      + '会等到进了存档才返回，大约要一两分钟；游戏已经开着就直接告诉你。进游戏后半分钟内游戏工具会出现，然后先 get_state。',
    parameters: {
      save: { type: 'string', description: '存档名（农夫名字或存档文件夹名的一部分）。不传优先读 AI 自己的存档（无记录时读最近玩的）' },
    },
    output: {
      schema: { type: 'string' },
      render: (_args, value) => [{ type: 'text', text: String(value) }],
    },
    async execute(args, exec) {
      const signal = exec?.signal ? AbortSignal.any([exec.signal, AbortSignal.timeout(timeoutMs)]) : AbortSignal.timeout(timeoutMs)
      try {
        const text = await launch({ port, gamePath: config?.gamePath ?? '', save: args?.save, signal })
        // 预设里的游戏工具是 MCP 客户端在后台重连后才注册的，刚进游戏时可能还没有
        return text.startsWith('成功') ? text + '。如果工具列表里还没有游戏工具，等半分钟再试' : text
      } catch (error) {
        return '失败：' + (error?.message ?? error)
      }
    },
  })
}

/** 一键联机工具：玩家说“一起玩”“联机”时用。 */
export function coopTool(config, launch = waitCoop) {
  const port = Number(config?.port ?? 18080)
  return defineTool({
    name: COOP_TOOL,
    description:
      '一键联机：在玩家的电脑上开两个星露谷窗口，玩家用一个，你用另一个当农场工人一起玩。玩家说想一起玩、联机时用它；玩家自己的游戏已经开着也没关系，会接着用那个窗口。'
      + '调用之前先告诉玩家：会多开一个游戏窗口，等一下请在标着“你的窗口”的游戏里照平时读档，读好后你会自己进去。'
      + '两个窗口开好后最多再等两分钟；玩家还没读档就先返回，等玩家说读好了再调用一次看结果。进了农场后游戏工具就是你自己窗口的，先 get_state。',
    parameters: {
      farmhand: { type: 'string', description: '用农场上哪个已有角色（名字）。一般不传：会接着用上次的，第一次联机就新建一个' },
      new_name: { type: 'string', description: '玩家要你新建角色并指定名字时传，最多 12 个字' },
    },
    output: {
      schema: { type: 'string' },
      render: (_args, value) => [{ type: 'text', text: String(value) }],
    },
    async execute(args, exec) {
      try {
        return await launch({ port, gamePath: config?.gamePath ?? '', farmhand: args?.farmhand, newName: args?.new_name }, exec?.signal)
      } catch (error) {
        return '失败：' + (error?.message ?? error)
      }
    },
  })
}

export function apply(ctx, config) {
  for (const tool of [launchTool(config), coopTool(config)]) register(ctx, tool)
}

function register(ctx, tool) {
  ctx.effect(() => {
    let tools
    try {
      tools = ctx.get?.('tools')
    } catch {}
    if (!tools?.register) return () => {}
    let off
    try {
      off = tools.register(tool)
    } catch (error) {
      try { ctx.logger?.('warn', '[dsh-stardew-blind-whale-farmer] 添加开游戏工具失败：' + (error?.message ?? error)) } catch {}
    }
    return () => {
      try { typeof off === 'function' ? off() : off?.dispose?.() } catch {}
    }
  })
}
