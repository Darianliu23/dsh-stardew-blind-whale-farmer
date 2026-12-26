// 一键联机的流程（不真的开游戏：窗口、端口、启动都换成假的）。
// 运行：node --test tests/DshPlugin/coop.test.mjs
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { coopHandler, launchCoop, startCoop, waitCoop } from '../../lib/coop.js'

const P = 18080

/** 假电脑：windows 是 端口 → 窗口状态；启动时按环境变量在对应端口上长出一个窗口。 */
function fakePc({ windows = {}, busy = [], running = false, joinState = { state: 'joined', message: '已经进入你的农场，角色是 大肥鱼' }, boots = true, configured = null, aiMods = null } = {}) {
  const pc = { windows, starts: [], posts: [], progress: [], time: 0 }
  pc.options = {
    port: P, gamePath: '', onProgress: (t) => pc.progress.push(t),
    deps: {
      status: async (p) => pc.windows[p] ?? null,
      post: async (p, body) => {
        pc.posts.push([p, body])
        if (body.action === 'player') {
          delete pc.windows[p]
          pc.windows[body.port] = { role: 'player', screen: 'world', main: true }
        }
        if (body.action === 'join') Object.assign(pc.windows[p], joinState)
        return null
      },
      start: (options) => {
        pc.starts.push(options)
        if (boots) pc.windows[Number(options.env.BWF_MCP_PORT)] = { role: options.env.BWF_COOP_ROLE, screen: 'title', main: false }
        return null
      },
      running: () => running,
      free: async (p) => !busy.includes(p) && !pc.windows[p],
      modPort: () => configured,
      aiMods: () => aiMods,
      sleep: async (ms) => { pc.time += ms },
      now: () => pc.time,
    },
  }
  return pc
}

test('都没开：先开 AI 的窗口（插件端口），再开玩家的（旁边的端口），然后让 AI 加入', async () => {
  const pc = fakePc()
  const text = await launchCoop({ ...pc.options, newName: '小鱼' })
  assert.match(text, /^成功：联机好了.*大肥鱼/)
  assert.deepEqual(pc.starts.map((s) => s.env), [
    { BWF_MCP_PORT: '18080', BWF_COOP_ROLE: 'ai', BWF_COOP_PEER: '18081' },
    { BWF_MCP_PORT: '18081', BWF_COOP_ROLE: 'player' },
  ])
  assert.deepEqual(pc.posts, [[P, { action: 'join', peerPort: 18081, farmhand: '', newName: '小鱼' }]])
})

test('玩家的游戏已经开着：挪到旁边的端口，只多开 AI 的窗口', async () => {
  const pc = fakePc({ windows: { [P]: { role: 'none', screen: 'world', main: true } }, busy: [18081], running: true })
  assert.match(await launchCoop(pc.options), /^成功/)
  assert.deepEqual(pc.posts[0], [P, { action: 'player', port: 18082 }])
  assert.equal(pc.starts.length, 1)
  assert.equal(pc.starts[0].env.BWF_COOP_PEER, '18082')
})

test('AI 的窗口关掉了、玩家的还开着：只重开 AI 的', async () => {
  const pc = fakePc({ windows: { 18081: { role: 'player', screen: 'world', main: true } }, running: true })
  assert.match(await launchCoop(pc.options), /^成功/)
  assert.deepEqual(pc.starts.map((s) => s.env.BWF_COOP_ROLE), ['ai'])
})

test('模组配置的端口和插件不一样：玩家的窗口照样认得出来', async () => {
  const pc = fakePc({ windows: { 19000: { role: 'none', screen: 'title', main: false } }, running: true, configured: 19000 })
  assert.match(await launchCoop(pc.options), /^成功/)
  assert.equal(pc.starts.length, 1)
  assert.equal(pc.starts[0].env.BWF_COOP_PEER, '19000')
})

test('已经联机了：什么都不做', async () => {
  const pc = fakePc({ windows: { [P]: { role: 'ai', screen: 'world', main: false, player: '大肥鱼', farm: '白饭' } } })
  assert.match(await launchCoop(pc.options), /已经联机了.*大肥鱼.*白饭农场/)
  assert.equal(pc.starts.length + pc.posts.length, 0)
})

test('玩家在别人农场做客：不当成 AI，不换端口也不开新窗口', async () => {
  for (const [port, role] of [[P, 'none'], [P, 'player'], [P + 1, 'player'], [19000, 'none']]) {
    const guest = { role, screen: 'world', main: false, player: '小明', farm: '朋友' }
    const pc = fakePc({ windows: { [port]: guest }, configured: port, running: true })
    assert.match(await launchCoop(pc.options), /^失败：.*别人.*主机/)
    assert.deepEqual(pc.posts, [])
    assert.deepEqual(pc.starts, [])
  }
})

test('手动开的两个窗口已经在同一个农场：算已经联机；农场不同、没在当主机就不算', async () => {
  const ai = { role: 'none', screen: 'world', main: false, player: '大肥鱼', farm: '白饭' }
  const host = { role: 'none', screen: 'world', main: true, hosting: true, player: '小明', farm: '白饭' }
  for (const [guest, other, expected] of [
    [ai, host, /^成功：已经联机了.*大肥鱼.*白饭农场/],
    [ai, { ...host, farm: '朋友' }, /^失败：.*别人/],
    [ai, { ...host, hosting: false }, /^失败：.*别人/],
    [{ ...ai, farm: '' }, { ...host, farm: '' }, /^失败：.*别人/],
    [{ ...ai, role: 'player' }, host, /^失败：.*别人/],
  ]) {
    const pc = fakePc({ windows: { [P]: guest, 18081: other }, running: true })
    assert.match(await launchCoop(pc.options), expected)
    assert.equal(pc.starts.length + pc.posts.length, 0)
  }
})

test('玩家还没读档：等两分钟就先返回，说清楚在哪个窗口读档', async () => {
  const pc = fakePc({ joinState: { state: 'waiting', message: '在等你在自己的窗口里读档' } })
  const text = await launchCoop(pc.options)
  assert.match(text, /^成功：两个窗口都开好了.*你的窗口.*读档/)
  assert.ok(pc.time <= 130_000)
})

test('没有小屋、要选角色、AI 自己读了档：把模组的话原样说出来', async () => {
  const no = fakePc({ joinState: { state: 'no_cabin', message: '农场上没有空的联机小屋' } })
  assert.match(await launchCoop(no.options), /^失败：农场上没有空的联机小屋/)
  for (const state of ['choose', 'own_save']) {
    const pc = fakePc({ joinState: { state, message: '要你来定' } })
    assert.equal(await launchCoop(pc.options), '失败：要你来定')
  }
})

test('模组太旧、连不上、端口全占、开不起来：分别说原因，不乱开窗口', async () => {
  const old = fakePc({ windows: { [P]: { old: true } } })
  assert.match(await launchCoop(old.options), /^失败：.*版本太旧/)
  const deaf = fakePc({ running: true })
  assert.match(await launchCoop(deaf.options), /^失败：星露谷已经开着，但连不上/)
  const full = fakePc({ busy: Array.from({ length: 9 }, (_, i) => P + i) })
  assert.match(await launchCoop(full.options), /^失败：.*端口都被占用/)
  assert.equal(old.starts.length + deaf.starts.length + full.starts.length, 0)
  const dead = fakePc({ boots: false })
  assert.match(await launchCoop(dead.options), /^失败：AI 的窗口启动了，但 3 分钟还没连上/)
  assert.equal(dead.starts.length, 1)
})

test('以前建过 Mods-AI 的，AI 的窗口接着用它；玩家的窗口用平常的', async () => {
  const pc = fakePc({ aiMods: 'Mods-AI' })
  await launchCoop(pc.options)
  assert.deepEqual(pc.starts.map((s) => s.modsPath ?? null), ['Mods-AI', null])
})

test('连点几下只跑一次；会话取消了等待，开窗口照样继续', async () => {
  let finish
  let runs = 0
  const run = () => { runs++; return new Promise((resolve) => { finish = resolve }) }
  const a = startCoop({ port: 1 }, run)
  assert.equal(startCoop({ port: 1 }, run), a)
  assert.equal(runs, 1)
  const stop = new AbortController()
  const waiting = waitCoop({ port: 1 }, stop.signal)
  stop.abort(new Error('停'))
  await assert.rejects(waiting, /停/)
  assert.equal(a.running, true)
  finish('成功：好了')
  assert.equal(await a.done, '成功：好了')
  assert.equal(a.running, false)
})

test('按钮的后台：只认本机、POST 要带自己的头', () => {
  const began = []
  const handler = coopHandler(() => ({ port: P, gamePath: 'D:/SDV' }), { begin: (o) => { began.push(o); return { running: true, text: '准备中' } }, job: () => null })
  const call = (method, { ip = '127.0.0.1', headers = {} } = {}) => {
    const out = {}
    handler({ method, headers, socket: { remoteAddress: ip } }, { writeHead: (c) => { out.code = c }, end: (b) => { out.body = JSON.parse(b) } })
    return out
  }
  assert.deepEqual(call('GET'), { code: 200, body: { running: false, text: '' } })
  assert.equal(call('POST').code, 403)
  assert.equal(call('POST', { ip: '192.168.1.9', headers: { 'x-stardew-coop': '1' } }).code, 403)
  assert.equal(began.length, 0)
  assert.deepEqual(call('POST', { headers: { 'x-stardew-coop': '1' } }), { code: 200, body: { running: true, text: '准备中' } })
  assert.deepEqual(began, [{ port: P, gamePath: 'D:/SDV' }])
  assert.equal(call('DELETE').code, 405)
})

test('会话工具：参数传过去', async () => {
  const { coopTool, COOP_TOOL } = await import('../../lib/launcher.js')
  const calls = []
  const tool = coopTool({ port: 18090, gamePath: 'D:/SDV' }, async (o) => { calls.push(o); return '成功' })
  assert.equal(tool.name, COOP_TOOL)
  assert.equal(await tool.execute({ new_name: '小鱼' }), '成功')
  assert.deepEqual(calls[0], { port: 18090, gamePath: 'D:/SDV', farmhand: undefined, newName: '小鱼' })
})
