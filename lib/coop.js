// 一键联机：同一台电脑开两个游戏窗口，玩家用一个，AI 用一个。
//
// 端口怎么分：AI 的窗口一直用插件设置里的端口 P（会话里的游戏工具连的就是它），玩家的窗口用旁边的端口。
// 端口和“这个窗口归谁”用环境变量交给模组，不改任何配置文件，DSH 也不用重启。
// 玩家的窗口已经开着、正占着 P 时，让模组自己把它挪到旁边的端口（POST /coop），不用关游戏。
// 开好以后：玩家在自己的窗口照平时读档，模组自动开成联机；AI 的窗口看到农场开好了就自己加入。

import { existsSync } from 'node:fs'
import { createServer } from 'node:net'
import { join } from 'node:path'
import { findGameDir } from './mod-install.js'
import { modPort, pause, smapiRunning, startSmapi } from './game-control.js'

/** 玩家的窗口从 P+1 开始，往后找几个端口。 */
const PORT_RANGE = 8

/**
 * 问这个端口上的游戏窗口现在什么情况（模组 CoopLink.Status）。
 * 连不上返回 null；连得上但模组太旧、没有 /coop 返回 { old: true }。
 */
export async function coopStatus(port, timeoutMs = 3000) {
  try {
    const res = await fetch(`http://127.0.0.1:${port}/coop`, { signal: AbortSignal.timeout(timeoutMs) })
    if (!res.ok) return { old: true }
    const body = await res.json()
    return typeof body?.role === 'string' ? body : { old: true }
  } catch {
    return null
  }
}

/** 让游戏窗口换身份或去加入，返回错误说明，成功返回 null。 */
async function coopPost(port, body) {
  try {
    const res = await fetch(`http://127.0.0.1:${port}/coop`, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(20000),
    })
    const reply = await res.json().catch(() => ({}))
    return res.ok && reply.ok ? null : reply.error || `HTTP ${res.status}`
  } catch (error) {
    return error?.message ?? String(error)
  }
}

/** 这个端口现在有没有别的程序在用。 */
function portFree(port) {
  return new Promise((resolve) => {
    const server = createServer()
    server.once('error', () => resolve(false))
    server.listen(port, '127.0.0.1', () => server.close(() => resolve(true)))
  })
}

/** 以前按手动方法建过 Mods-AI 的，AI 的窗口继续用它（她的笔记在那里面）；没有就和玩家共用 Mods，两边模组一定一样。 */
export function aiModsPath(gamePath) {
  const dir = findGameDir(gamePath)
  return dir && existsSync(join(dir, 'Mods-AI', 'BlindWhaleFarmer')) ? 'Mods-AI' : null
}

const OLD_MOD = '开着的游戏里模组版本太旧，还不会一键联机：请关掉游戏（先睡觉存档），等一分钟让插件更新模组，再点一次'

/**
 * 一键联机的全过程，返回给玩家 / AI 看的文字（“成功：”或“失败：”开头）。
 * onProgress 收到中途的进展。两个窗口都开好以后最多再等 joinTimeoutMs；玩家还没读档就先返回，AI 的窗口会自己接着等。
 * deps 给测试替换。
 */
export async function launchCoop({
  port, gamePath, farmhand, newName, signal, onProgress = () => {},
  startTimeoutMs = 180_000, joinTimeoutMs = 120_000, deps = {},
} = {}) {
  const status = deps.status ?? coopStatus
  const post = deps.post ?? coopPost
  const start = deps.start ?? ((options) => startSmapi(gamePath, options))
  const running = deps.running ?? smapiRunning
  const free = deps.free ?? portFree
  const configured = deps.modPort ?? (() => modPort(gamePath))
  const aiMods = deps.aiMods ?? (() => aiModsPath(gamePath))
  const sleep = deps.sleep ?? ((ms) => pause(ms, signal))
  const now = deps.now ?? Date.now

  const side = Array.from({ length: PORT_RANGE }, (_, i) => port + 1 + i)
  /** 找已经开着的窗口：AI 的在 P；玩家的在 P、旁边的端口，或者模组自己配置的端口。 */
  const look = async () => {
    const extra = configured()
    const ports = [port, ...side, ...(Number.isInteger(extra) && extra !== port && !side.includes(extra) ? [extra] : [])]
    const all = await Promise.all(ports.map(async (p) => ({ port: p, s: await status(p) })))
    const main = all[0].s
    const others = all.slice(1).filter((w) => w.s)
    const mine = (w) => w.s && !w.s.old && w.s.role !== 'ai'
    return {
      main,
      player: others.find((w) => mine(w) && w.s.role === 'player') ?? others.find(mine) ?? null,
      old: main?.old || others.some((w) => w.port === extra && w.s.old),
    }
  }
  /** 等一个端口上的窗口变成要的样子。 */
  const until = async (p, ok, timeoutMs) => {
    const deadline = now() + timeoutMs
    for (;;) {
      const s = await status(p)
      if (ok(s)) return true
      if (now() >= deadline) return false
      await sleep(2000)
    }
  }

  onProgress('正在看游戏开了没有')
  let seen = await look()
  if (!seen.main && !seen.player && !seen.old && running()) {
    onProgress('游戏正在启动，等它好了再接着弄')
    const deadline = now() + 60_000
    while (!seen.main && !seen.player && !seen.old && now() < deadline) {
      await sleep(3000)
      seen = await look()
    }
    if (!seen.main && !seen.player && !seen.old)
      return '失败：星露谷已经开着，但连不上里面的模组。请把开着的游戏关掉（先睡觉存档），再点一次'
  }
  if (seen.old) return '失败：' + OLD_MOD

  // 玩家也可能在别人农场当客人，不能一看到客人就算 AI 已加入。
  const isGuest = (s) => s?.screen === 'world' && s.main === false
  // 手动开的窗口（coop.ps1）没有标记：旁边的窗口正开着同一个农场当主机，也说明 AI 已经进来了。
  const host = seen.player?.s
  const joinedByHand = seen.main?.role === 'none' && host?.screen === 'world' && host.main === true && host.hosting === true
    && Boolean(host.farm) && host.farm === seen.main.farm
  if (isGuest(seen.main) && (seen.main.role === 'ai' || joinedByHand))
    return `成功：已经联机了，AI 的角色是 ${seen.main.player}，在${seen.main.farm}农场`
  if (isGuest(seen.main) || isGuest(seen.player?.s))
    return '失败：你正在别人的农场做客。一键联机需要你当主机，请先回到标题画面，读取自己的存档后再试'

  let aiOpen = false
  let player = seen.player?.port ?? 0
  if (seen.main) {
    if (seen.main.role === 'ai') aiOpen = true
    else if (player) return '失败：开着的两个窗口都是你在用，不知道该把哪个给 AI。请关掉一个再点一次'
    else {
      // 玩家的窗口占着 AI 要用的端口：让它挪到旁边
      const next = await firstFree(side, free)
      if (!next) return `失败：${side[0]} 到 ${side.at(-1)} 的端口都被占用了，开不了第二个窗口`
      onProgress('正在把开着的游戏留给你自己玩')
      const error = await post(port, { action: 'player', port: next })
      if (error) return '失败：' + error
      player = next
      if (!await until(port, (s) => !s, 20_000)) return `失败：原来的窗口没有让出端口 ${port}，请关掉游戏再点一次`
    }
  }
  if (player && seen.player) {
    // 玩家的窗口本来就在别的端口上：告诉它要联机，端口不变
    const error = await post(player, { action: 'player', port: player })
    if (error) return '失败：' + error
  }

  // 先开 AI 的，再开玩家的：后开的窗口在最前面
  const playerOpen = player > 0
  if (!player) {
    player = await firstFree(side, free)
    if (!player) return `失败：${side[0]} 到 ${side.at(-1)} 的端口都被占用了，开不了第二个窗口`
  }
  const late = (whose) => `失败：${whose}窗口启动了，但 ${Math.round(startTimeoutMs / 60000)} 分钟还没连上模组。`
    + '请看一下新开的游戏和 SMAPI 窗口，可能在等你确认更新提示，或者报了错'
  if (!aiOpen) {
    if (!await free(port)) return `失败：端口 ${port} 被别的程序占用了，AI 的窗口用不了它`
    onProgress('正在打开 AI 的窗口（大约半分钟）')
    const error = start({ modsPath: aiMods(), env: { BWF_MCP_PORT: String(port), BWF_COOP_ROLE: 'ai', BWF_COOP_PEER: String(player) } })
    if (error) return '失败：' + error
    if (!await until(port, (s) => s?.role === 'ai', startTimeoutMs)) return late('AI 的')
  }
  if (!playerOpen) {
    onProgress('正在打开你的窗口（大约半分钟）')
    const error = start({ env: { BWF_MCP_PORT: String(player), BWF_COOP_ROLE: 'player' } })
    if (error) return '失败：' + error
    if (!await until(player, (s) => s?.role === 'player', startTimeoutMs)) return late('你的')
  }
  const error = await post(port, { action: 'join', peerPort: player, farmhand: farmhand ?? '', newName: newName ?? '' })
  if (error) return '失败：' + error

  const deadline = now() + joinTimeoutMs
  let last = null
  while (now() < deadline) {
    await sleep(2000)
    last = await status(port)
    if (last?.state === 'joined') return `成功：联机好了，AI ${last.message}`
    if (last?.state === 'choose' || last?.state === 'own_save') return `失败：${last.message}`
    if (last?.message) onProgress(last.message === '在等你在自己的窗口里读档' ? WAIT_LOAD : last.message)
  }
  if (!last) return '失败：AI 的窗口关掉了，再点一次就会重新打开'
  return last.state === 'no_cabin'
    ? `失败：${last.message}`
    : `成功：两个窗口都开好了，还差最后一步（${last.message}）。${WAIT_LOAD}`
}

const WAIT_LOAD = '请在标着“你的窗口”的游戏里照平时读档，读好后 AI 会自己进来；标着“大肥鱼的窗口”的那个放到后面就行，别关'

async function firstFree(ports, free) {
  for (const p of ports) if (await free(p)) return p
  return 0
}

/** 正在进行的一键联机（按端口）：按钮和 AI 的工具同时用、或者连点几下，都只跑一次。 */
const jobs = new Map()

/** 开始一键联机（已经在进行就接着等那一次），返回 { running, text, done }；text 随进展更新，done 在结束时给出结果文字。 */
export function startCoop(options, run = launchCoop) {
  const current = jobs.get(options.port)
  if (current?.running) return current
  const job = { running: true, text: '准备中', done: null }
  jobs.set(options.port, job)
  job.done = run({ ...options, onProgress: (text) => { job.text = text } })
    .catch((error) => '失败：' + (error?.message ?? error))
    .then((text) => {
      job.running = false
      job.text = text
      return text
    })
  return job
}

/** 最近一次一键联机的进展，没点过返回 null。 */
export const coopJob = (port) => jobs.get(port) ?? null

/** 会话工具用：等结果；会话中途取消了就不再等（窗口照样继续开）。 */
export function waitCoop(options, signal, begin = startCoop) {
  const { done } = begin(options)
  if (!signal) return done
  return Promise.race([done, new Promise((_, reject) => {
    if (signal.aborted) reject(signal.reason ?? new Error('已取消'))
    signal.addEventListener('abort', () => reject(signal.reason ?? new Error('已取消')), { once: true })
  })])
}

/** 配置卡片里按钮用的地址。 */
export const COOP_ROUTE = '/dsh-stardew-blind-whale-farmer/coop'

const LOOPBACK = new Set(['127.0.0.1', '::1', '::ffff:127.0.0.1'])

/**
 * 按钮的后台：GET 看进展，POST 开始。只接受这台电脑自己的请求；POST 要带 x-stardew-coop 头，
 * 别的网页发不出这个头（浏览器会先问 DSH 允不允许，DSH 不答应），免得随便一个网页就能开你的游戏。
 */
export function coopHandler(getConfig, { begin = startCoop, job = coopJob } = {}) {
  return (req, res) => {
    const send = (code, body) => {
      res.writeHead(code, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' })
      res.end(JSON.stringify(body))
    }
    if (!LOOPBACK.has(req.socket?.remoteAddress)) return send(403, { error: '只能在开着 DSH 的这台电脑上用' })
    const c = getConfig()
    const port = Number(c.port)
    if (req.method === 'GET') {
      const now = job(port)
      return send(200, { running: now?.running === true, text: now?.text ?? '' })
    }
    if (req.method !== 'POST') return send(405, { error: '只支持 GET 和 POST' })
    if (!req.headers?.['x-stardew-coop']) return send(403, { error: '缺少 x-stardew-coop 头' })
    const now = begin({ port, gamePath: c.gamePath })
    return send(200, { running: now.running, text: now.text })
  }
}

/** 登记按钮的后台。没有网页服务的 DSH（纯命令行）上这段不会执行，别的功能照常。 */
export function registerCoopRoute(ctx, getConfig, log) {
  if (typeof ctx.inject !== 'function') return
  ctx.inject(['webServer'], (web) => {
    web.effect(() => {
      try {
        return web.webServer.register({ kind: 'exact', path: COOP_ROUTE, handler: coopHandler(getConfig) })
      } catch (error) {
        log('warn', '一键联机按钮用不了：' + (error?.message ?? error))
        return () => {}
      }
    })
  })
}
