// dsh-stardew-blind-whale-farmer：在 DSH 插件页的配置卡片里调整大肥鱼种白饭（Blind Whale Farmer）星露谷模组。
//
// 怎么起作用：
//   模组在游戏里开了一个只监听本机的 HTTP 服务（和 MCP 同一个端口），/settings 接收设置。
//   这个插件每 15 秒问一次游戏“你现在用的是哪一版设置”，不一样就把 DSH 里的设置推过去。
//   所以：改了设置马上生效；游戏没开时什么也不做，开了以后自动补推；游戏重开也会重推。
//   模组会把设置写回自己的 config.json，下次不开 DSH 也照样有效。
//
// 为什么 schemastery 要绕一圈找：
//   DSH 靠导出的 Config（schemastery 写的配置结构）校验、补默认值，插件页的配置卡片（lib/client.js，
//   由 tools/build-client.mjs 照着 Config 生成）才读得到设置。从 npm / GitHub 装的时候，
//   它作为依赖装在插件旁边，直接 import 就行；但用 link: 从本地文件夹装时，插件的真实路径在仓库里，
//   那里找不到它（dsh-speak-up 的作者也在注释里提过这个坑）。所以 import 失败时再去 DSH 自己的
//   目录里找；实在找不到就不导出 Config——插件照样按默认值工作，只是配置卡片读不到设置，不会整个加载失败。

import { createRequire } from 'node:module'
import { createHash, randomUUID } from 'node:crypto'
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { homedir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { findGameDir, installMod } from './mod-install.js'
import { registerCoopRoute, waitCoop } from './coop.js'
import { launchGame, mcpCall, parseSseResult } from './game-control.js'

export { parseSseResult }

export const name = 'dsh-stardew-blind-whale-farmer'

const SYNC_EVERY_MS = 15 * 1000
const INSTALL_EVERY_MS = 60 * 1000

/**
 * 取 DSH 自带的包（@deepseek-ai/schemastery、@deepseek-ai/dsh-tools）：先直接 import，
 * 不行再去 DSH_HOME 的 profile 目录和 DSH 程序目录里找；都找不到返回 null，绝不让插件加载失败。
 */
async function loadHostModule(name) {
  try {
    return await import(name)
  } catch {}
  const bases = []
  // DSH 的 profile 目录（市场插件装在这里，schemastery 通常也在）
  const home = process.env.DSH_HOME
  if (home && existsSync(join(home, 'profiles'))) {
    for (const profile of readdirSync(join(home, 'profiles'))) bases.push(join(home, 'profiles', profile))
  }
  // DSH 主程序所在的目录，一级级往上找 node_modules
  for (const start of [process.argv[1], process.execPath, process.cwd()]) {
    let dir = start ? dirname(start) : null
    for (let i = 0; dir && i < 8; i++, dir = dirname(dir)) bases.push(dir)
  }
  for (const base of bases) {
    try {
      const resolved = createRequire(join(base, 'noop.js')).resolve(name)
      return await import(pathToFileURL(resolved).href)
    } catch {}
  }
  return null
}

const schemasteryModule = await loadHostModule('@deepseek-ai/schemastery')
const z = schemasteryModule ? (schemasteryModule.default ?? schemasteryModule) : null

// defineTool 只做校验、原样返回定义；dsh-tools 在桌面版 profile 里可能 import 不了（它有好几个 peer 依赖），
// 拿不到就用等价的“原样返回”（dsh-fish-memory 也是这么兜底的）
const dshToolsModule = await loadHostModule('@deepseek-ai/dsh-tools')
export const defineTool = dshToolsModule?.defineTool ?? ((definition) => definition)

const DEFAULTS = {
  port: 18080,
  sessionDays: 3,
  sessionMinutes: 60,
  freezeTime: true,
  showThoughtInGame: true,
  hudOpacity: 1,
  hudBackgroundOpacity: 0.85,
  hudX: 0,
  hudY: 0,
  idleSeconds: 120,
  forageRadius: 1,
  companionMode: 'hybrid',
  allowSpendSharedMoney: false,
  aiHomeLocation: '',
  coSleepDefault: '',
  passbyEmoteEnabled: true,
  passbyEmoteChance: 0.35,
  passbyEmoteCooldownMinutes: 5,
  idleFollowEnabled: true,
  idleFollowIntervalSeconds: 180,
  idleFollowDurationSeconds: 30,
  proactiveGiftEnabled: true,
  proactiveGiftChance: 0.5,
  proactiveGiftCooldownDays: 1,
  extraInstructions: '',
  reservedItems: '',
  guideFile: 'guide/攻略.md',
  presetEnabled: false,
  gatewayEnabled: false,
  autoContinue: true,
  keepAwake: true,
  autoContinueMax: 3,
  autoContinueDays: 3,
  presetName: '大肥鱼种白饭',
  basePreset: 'standard',
  toolTimeoutMinutes: 16,
  autoInstallMod: true,
  gamePath: '',
}

/** 我们注册的会话预设 id（会话里保存的就是它）。 */
export const PRESET_ID = 'dsh-stardew-blind-whale-farmer'

/**
 * 设置页里能直接改的攻略：设置项 → 篇名（模组 guide/ 下的文件名）。
 * 文本框的默认值是插件包里带的那份攻略（和模组同一个仓库），玩家改了才推给游戏；没改的篇目游戏照常读自己的文件。
 */
export const GUIDE_FIELDS = [
  ['guideMain', '攻略', '主攻略：游戏常识、装备、第一年路线。每次连接都会读给 AI'],
  ['guideFishing', '钓鱼', '钓鱼专题：各水域的鱼、传说鱼、鱼饵钓具。AI 去钓鱼前会读'],
  ['guideMining', '采矿', '采矿专题：各层的矿石怪物、楼梯、宝箱。AI 下矿前会读'],
  ['guideFestival', '节日', '节日专题：每个节日什么时候、去哪、做什么。节日当天 AI 会读'],
  ['guideDesertFestival', '沙漠节', '沙漠节专题：三花蛋、骷髅洞穴挑战、钓鱼和摊位'],
]
const GUIDE_DIR = join(dirname(fileURLToPath(import.meta.url)), '..', 'BlindWhaleFarmer', 'guide')
export const BUNDLED_GUIDES = Object.fromEntries(GUIDE_FIELDS.map(([key, file]) => {
  try {
    return [key, readFileSync(join(GUIDE_DIR, file + '.md'), 'utf8').trim()]
  } catch {
    return [key, '']
  }
}))

/**
 * DSH 只把标了 volatile 的设置交给插件页的配置卡片（dsh-settings 的 describe 里滤掉了其余字段）。
 * volatile 的字段在 config 里是活引用（{ get() }），在卡片里改了就地更新、不重启插件，所以插件处处用
 * currentConfig() 现读。老版本 schemastery 没有 volatile() 就原样返回（那时卡片读不到设置，插件照常工作）。
 */
const volatileAll = (dict) => Object.fromEntries(Object.entries(dict)
  .map(([key, schema]) => [key, typeof schema.volatile === 'function' ? schema.volatile() : schema]))

/** 只在 DSH 启动时读一次的设置，说明里提醒改了要重启。 */
const RESTART = '改了以后重启 DSH 才生效。'

export const Config = z
  ? z.object(volatileAll({
      sessionDays: z.natural().default(DEFAULTS.sessionDays)
        .description('每次游玩最多玩几个游戏日（睡一觉算一天，默认 3；0 = 不限），到了让她停下向你汇报。与“每次玩多少分钟”先到哪个先停；改成 0 且开启“保持唤醒”时 AI 会一直玩并持续消耗 API 额度。每次读档重新计。'),
      sessionMinutes: z.natural().default(DEFAULTS.sessionMinutes)
        .description('每次游玩最多玩多少现实分钟（从这次第一个动作开始算，默认 60；0 = 不限），到了让她回家睡觉存档后停下。与“每次玩几个游戏日”先到哪个先停；改成 0 且开启“保持唤醒”时 AI 会一直玩并持续消耗 API 额度。改这个值会从现在重新计时。'),
      freezeTime: z.boolean().default(DEFAULTS.freezeTime)
        .description('AI 思考时冻结游戏时间（仅单人有效，联机时时间不冻结）'),
      showThoughtInGame: z.boolean().default(DEFAULTS.showThoughtInGame)
        .description('在游戏左上角面板显示 AI 的思考和说话内容（默认开，需模组开启 ShowHud）。只转发玩星露谷的会话，不转发工具调用参数。'),
      hudOpacity: z.number().min(0).max(1).step(0.05).default(DEFAULTS.hudOpacity)
        .description('游戏里状态面板文字的不透明度（0~1）。1 = 完全看得清，数字越小越透，0 = 看不见。'),
      hudBackgroundOpacity: z.number().min(0).max(1).step(0.05).default(DEFAULTS.hudBackgroundOpacity)
        .description('游戏里状态面板底板和边框的不透明度（0~1，默认 0.85）。数字越小越透，0 = 只剩文字。'),
      hudX: z.number().min(0).max(100).step(1).default(DEFAULTS.hudX)
        .description('状态面板的左右位置（0~100）。0 = 最左，50 = 居中，100 = 最右。放右边时上下位置填 50 左右，免得盖住时钟。'),
      hudY: z.number().min(0).max(100).step(1).default(DEFAULTS.hudY)
        .description('状态面板的上下位置（0~100）。0 = 最上，50 = 居中，100 = 最下。正下方会盖住工具栏。'),
      idleSeconds: z.number().min(10).max(3600).step(1).default(DEFAULTS.idleSeconds)
        .description('多少秒没有新指令就当 AI 不玩了，把游戏整个暂停（按任意键或 AI 再次行动时继续）'),
      forageRadius: z.number().min(0).max(10).step(1).default(DEFAULTS.forageRadius)
        .description('走路时顺手采集野菜、贝壳这类野生采集物的范围（格）。0 = 不顺手采，1 = 只采紧挨着路的，更大会离开路线几步去采再回来。'),
      companionMode: z.union([
        z.const('hybrid').description('指令做完接着自己玩'),
        z.const('command').description('主要听指令'),
        z.const('solo').description('自己玩'),
      ]).default(DEFAULTS.companionMode)
        .description('联机时 AI 怎么安排自己：“指令做完接着自己玩”和“主要听指令”会放下手里的事听你说话，“自己玩”只回一句，来不来帮看她心情。'
          + '也可以在游戏聊天里说“你自己玩吧”“听我的”“做完自己玩”来切换（拼音也行）。单人游戏不起作用。'),
      allowSpendSharedMoney: z.boolean().default(DEFAULTS.allowSpendSharedMoney)
        .description('联机共用钱包时，允许 AI 在聊天播报后直接花共用金币。默认关闭，由玩家同意后才采购。'),
      aiHomeLocation: z.string().default(DEFAULTS.aiHomeLocation)
        .description('联机时 AI 回家、睡觉要去的房子。填地图 NameOrUniqueName，比如主机的 FarmHouse 或小屋的唯一地图名。留空用游戏登记的家，房屋归属由游戏管理。'),
      coSleepDefault: z.string().default(DEFAULTS.coSleepDefault)
        .description('联机睡觉未指定对象或房子时的默认同睡设置：留空按 AI 的家或自己家；填玩家名默认去该玩家屋里一起睡；填 random 随机选一位在线玩家一起睡。'),
      passbyEmoteEnabled: z.boolean().default(DEFAULTS.passbyEmoteEnabled)
        .description('联机走路经过其他玩家附近时，停下转身发一个可爱表情（温和不打断任务）。'),
      passbyEmoteChance: z.number().min(0).max(1).step(0.05).default(DEFAULTS.passbyEmoteChance)
        .description('路上遇到其他玩家时发表情的触发概率（0~1，默认 0.35）。'),
      passbyEmoteCooldownMinutes: z.number().min(1).max(120).step(1).default(DEFAULTS.passbyEmoteCooldownMinutes)
        .description('路上遇到同一位玩家发表情的冷却间隔（现实分钟，范围 1~120，默认 5）。'),
      idleFollowEnabled: z.boolean().default(DEFAULTS.idleFollowEnabled)
        .description('联机空闲没有任务时，偶尔随机挑一位在线玩家跟一会儿并发表情卖萌（有新任务或聊天立刻停下）。'),
      idleFollowIntervalSeconds: z.number().min(30).max(3600).step(1).default(DEFAULTS.idleFollowIntervalSeconds)
        .description('联机空闲多少现实秒后触发一次跟着玩家卖萌（范围 30~3600，默认 180）。'),
      idleFollowDurationSeconds: z.number().min(10).max(180).step(1).default(DEFAULTS.idleFollowDurationSeconds)
        .description('每次空闲跟着玩家卖萌持续多少现实秒（范围 10~180，默认 30）。'),
      proactiveGiftEnabled: z.boolean().default(DEFAULTS.proactiveGiftEnabled)
        .description('联机且附近有在线玩家时，偶尔提醒 AI 挑一件有心意的小礼物（自己做的菜、捡的花、钓的鱼等）主动送给玩家。单机不触发。'),
      proactiveGiftChance: z.number().min(0).max(1).step(0.05).default(DEFAULTS.proactiveGiftChance)
        .description('联机主动给玩家送礼提示的触发概率（0~1，默认 0.5）。'),
      proactiveGiftCooldownDays: z.number().min(1).max(28).step(1).default(DEFAULTS.proactiveGiftCooldownDays)
        .description('联机主动给玩家送礼的冷却间隔（游戏日，范围 1~28，默认 1 表示每天最多一次）。'),
      extraInstructions: z.string().role('textarea').default(DEFAULTS.extraInstructions)
        .description('给 AI 的额外要求，比如“这次专心钓鱼，攒钱买背包”。每次读游戏状态时都会看到。'),
      reservedItems: z.string().default(DEFAULTS.reservedItems)
        .description('要 AI 留着的东西，逗号分隔，比如“草莓种子, 远古水果”。AI 不卖、不出货、不吃、不扔、不种、不送、不捐博物馆（交任务除外）。这里是所有存档都管用的；也可以直接跟 AI 说“这个留着”，它会按存档另外记下。'),
      guideFile: z.string().default(DEFAULTS.guideFile)
        .description('攻略文件（相对游戏 Mods/BlindWhaleFarmer 目录）。想换打法就复制一份改名后填在这里。'),
      ...Object.fromEntries(GUIDE_FIELDS.map(([key, file, what]) => [key, z.string().role('textarea').default(BUNDLED_GUIDES[key])
        .description(`攻略·${file}（${what}）。直接在这里改，十几秒内就会推给游戏里的 AI；清空或改回原样就用模组自带的。`)])),
      port: z.number().min(1).max(65535).step(1).default(DEFAULTS.port)
        .description('游戏里模组 MCP 服务器的端口（和模组 config.json 的 McpPort 一致）。' + RESTART),
      presetEnabled: z.boolean().default(DEFAULTS.presetEnabled)
        .description(
          '开启后会多出一个“大肥鱼种白饭”会话预设，新建会话时选它就能玩星露谷；只有选了它的会话才会连上游戏、加载玩游戏的工具和说明，其他会话的上下文完全不受影响。\n'
          + '⚠ 已经对话过的会话用不了：DSH 规定会话开始聊天后就不能再换预设（这是 DSH 的限制，插件改不了），所以要玩请新建一个会话、在发第一条消息前选这个预设。\n'
          + '不用担心接不上：游戏进度存在存档里，AI 用 update_notes 写的长期笔记也会出现在每次读取的游戏状态最前面，新会话能接着上次的计划玩。\n'
          + '开关改了以后如果预设列表里没有变化，重启一下 DSH。'),
      gatewayEnabled: z.boolean().default(DEFAULTS.gatewayEnabled)
        .description(
          '开启后，所有会话（包括已经聊过的老会话）都会多一个小工具“stardew”，不用换预设也能玩星露谷。\n'
          + '它只是一个入口：常驻上下文里只有这一个工具的简短说明（一两百 token），不会把四十多个游戏工具和长说明塞进每个会话；'
          + 'AI 真要玩时会先调 action="help" 把操作规则和动作列表读进那个会话，攻略用 action="get_guide" 按需读。\n'
          + '和“大肥鱼种白饭”预设的区别：预设里每个动作都是独立的工具、参数检查更严格、规则一开始就在上下文里，专门开会话玩体验更好；'
          + '入口工具胜在随时随地，聊天时顺口一句“去看看农场”就能玩。\n'
          + '已经开着的会话一般下一轮就能用上；如果没有出现，重启一下 DSH。'),
      autoContinue: z.boolean().default(DEFAULTS.autoContinue)
        .description(
          '自动续玩总开关。开启后，在玩星露谷的会话里遇到以下情况会自动替你发一句“接着玩”：\n'
          + '① 模型把工具调用吐成坏掉的文字（如“</｜｜DSML｜｜ invoke>”）；② 玩家要求的游玩时长（play_for）还没玩够；③ 开启下方“保持唤醒”时，每轮正常说完回合结束；④ 关闭“保持唤醒”时，睡醒进入新的一天（受“睡醒自动续玩天数”限制）。不玩游戏的会话不受影响。'),
      keepAwake: z.boolean().default(DEFAULTS.keepAwake)
        .description(
          '开启后，玩星露谷的会话里 AI 每轮正常说完、回合结束就自动接着玩（不限于睡觉之后），直到达到“每次玩几个游戏日 / 每次玩多少分钟”的游玩上限（默认 3 天或 1 小时，先到哪个先停）、玩家接管或手动中断才停。\n'
          + '⚠ 如果把游玩上限都改成 0（不限），AI 会一直玩下去，持续消耗 API 额度。\n'
          + '开启本开关时，下面的“睡醒自动续玩天数”不起作用；关闭本开关后恢复原行为（只在回复坏掉、play_for 未玩够或睡醒进入新的一天时自动续玩）。受上面的自动续玩总开关和连续次数上限控制。'),
      autoContinueMax: z.number().min(1).max(20).step(1).default(DEFAULTS.autoContinueMax)
        .description('连续自动续玩最多几次（中间只要有一次游戏动作成功就重新计数），防止模型一直坏掉或卡死时无限循环'),
      autoContinueDays: z.number().min(0).max(30).step(1).default(DEFAULTS.autoContinueDays)
        .description('仅在“保持唤醒”关闭时生效：玩家没说要玩多久时，AI 睡觉进入新的一天后最多自动接着玩几天（范围 0~30，默认 3；0 = 关闭）。开启“保持唤醒”时本项不起作用（停不停改由游玩上限控制）。'),
      presetName: z.string().default(DEFAULTS.presetName)
        .description('这个预设在会话里显示的名字。' + RESTART),
      basePreset: z.string().default(DEFAULTS.basePreset)
        .description('在哪个预设的基础上加星露谷工具（默认 standard：和普通会话一样的能力，再多一套玩游戏的工具）。' + RESTART),
      autoInstallMod: z.boolean().default(DEFAULTS.autoInstallMod)
        .description('自动把插件带的星露谷模组装进游戏的 Mods 文件夹：没装或者比插件带的旧就装上，插件更新后模组也跟着更新。'
          + '需要先装好 SMAPI；游戏开着时文件被占用，关掉游戏后一分钟内会自动装。已有的 config.json 不会被覆盖。'),
      gamePath: z.string().default(DEFAULTS.gamePath)
        .description('星露谷的安装目录（里面有 StardewModdingAPI.exe 的那个文件夹）。留空会自动在 Steam 的各个游戏库里找。'),
      toolTimeoutMinutes: z.number().min(1).max(60).step(1).default(DEFAULTS.toolTimeoutMinutes)
        .description('单个游戏动作最长等多少分钟（钓鱼、下矿一次最长要 15 分钟）。' + RESTART),
    }))
  : undefined

/** 活引用（volatile 设置）取当前值，普通值原样返回。 */
const read = (value) => (value !== null && typeof value === 'object' && typeof value.get === 'function' ? value.get() : value)

/** 这一刻的全部设置：活引用取当前值，没设置的用默认值。 */
export function currentConfig(config) {
  const set = Object.entries(config ?? {}).map(([key, value]) => [key, read(value)]).filter(([, value]) => value !== undefined)
  const merged = { ...DEFAULTS, ...Object.fromEntries(set) }
  // 从备份恢复、但没能写回 DSH 的设置：DSH 那边还是默认值的项，用备份里的值
  for (const [key, value] of Object.entries(restoredOverlay?.settings ?? {}))
    if (isDefault(key, merged[key])) merged[key] = value
  return merged
}

// ── 设置备份 ──
// DSH 更新插件是“先卸载、再装新版”，有的用户更新后插件页的设置全回到了默认值；插件随后又会把默认值推给游戏，
// 模组 config.json 里原来的设置也跟着被覆盖。所以插件自己在插件目录外面另存一份“玩家改过的设置”，
// 更新后第一次启动时发现设置全是默认值、而备份是上一个版本存的，就把备份写回 DSH（写不回去也先在内存里用上）。

const PKG_VERSION = (() => {
  try {
    return JSON.parse(readFileSync(join(dirname(fileURLToPath(import.meta.url)), '..', 'package.json'), 'utf8')).version ?? ''
  } catch {
    return ''
  }
})()

/** 备份文件：放在插件目录外面（更新插件会把插件目录整个换掉）。 */
export const BACKUP_FILE = process.env.DSH_STARDEW_BACKUP
  || join(process.env.DSH_HOME || homedir(), 'dsh-stardew-blind-whale-farmer', 'settings-backup.json')

/**
 * 从备份恢复、但 DSH 里还没有的设置（见 currentConfig）。插件被重启时模块不会重新加载，这个值会留着：
 * 写回 DSH 之前插件可能被重启好几次，每次都要接着用，而且不能当成“玩家把设置改回了默认”去覆盖备份。
 * 等 DSH 交来的设置里真有改过的项了（写回成功，或者玩家在插件页填了），才清掉。
 */
let restoredOverlay = null

function isDefault(key, value) {
  const def = key in DEFAULTS ? DEFAULTS[key] : BUNDLED_GUIDES[key]
  return JSON.stringify(value ?? '') === JSON.stringify(def ?? '')
}

/** 玩家改过的设置：和默认值（攻略篇目是插件自带的那份）不一样的项。fromDsh 为真时只看 DSH 交来的，不算恢复的值。 */
export function customizedSettings(config, fromDsh = false) {
  const overlay = restoredOverlay
  if (fromDsh) restoredOverlay = null
  try {
    const c = currentConfig(config)
    const known = new Set([...Object.keys(DEFAULTS), ...GUIDE_FIELDS.map(([key]) => key)])
    return Object.fromEntries(Object.entries(c).filter(([key, value]) => known.has(key) && value !== undefined && !isDefault(key, value)))
  } finally {
    restoredOverlay = overlay
  }
}

function readBackup() {
  try {
    const data = JSON.parse(readFileSync(BACKUP_FILE, 'utf8'))
    return data && typeof data.settings === 'object' ? data : null
  } catch {
    return null
  }
}

let lastBackupText = ''

/** 把现在改过的设置存进备份（内容没变就不写）。 */
export function saveBackup(config, log) {
  // DSH 里已经有改过的设置了，恢复的值就用不着了
  if (restoredOverlay && Object.keys(customizedSettings(config, true)).length > 0) restoredOverlay = null
  const settings = customizedSettings(config)
  // 版本号会立刻更新。把未完成的写回一起记到磁盘，进程中途退出也能继续恢复。
  const backup = { version: PKG_VERSION, settings, pendingRestore: restoredOverlay?.pending === true }
  const body = JSON.stringify(backup)
  if (body === lastBackupText) return
  try {
    mkdirSync(dirname(BACKUP_FILE), { recursive: true })
    writeFileSync(BACKUP_FILE, JSON.stringify({ ...backup, savedAt: new Date().toISOString() }, null, 2))
    lastBackupText = body
  } catch (err) {
    log?.('warn', `设置备份写不进 ${BACKUP_FILE}：${err?.message ?? err}`)
  }
}

/**
 * DSH 设置全是默认值，而且刚更新了插件或上次还没写回成功，就从备份恢复。
 * 同一个版本里玩家自己把设置全改回默认值不算（备份会跟着变成空的）。返回恢复了哪些项，没恢复返回 null。
 *
 * 写回 DSH 用 DSH 的设置服务（settings.update，插件页的配置卡片也是用它存进 cordis.patch.yml 的）。
 * 不能用 ctx.fiber.update：它只改内存里的配置、重启插件，不写文件，过一会儿 DSH 又按文件里的默认值改回去。
 */
export function restoreFromBackup(ctx, config, log, readModConfig = modConfigSettings, retry = { every: 2000, tries: 60 }) {
  if (Object.keys(customizedSettings(config, true)).length > 0) {
    restoredOverlay = null
    return null
  }
  let saved, from
  if (restoredOverlay) {
    // 这个进程里已经恢复过，还没写进 DSH（插件被重启了）：接着用、接着写。备份这时已经是新版本号了，不能再按它判断
    saved = restoredOverlay.settings
    from = '备份'
  } else {
    const backup = readBackup()
    if (backup) {
      if (backup.version === PKG_VERSION && backup.pendingRestore !== true) return null
      saved = knownOnly(backup.settings)
      from = `备份（${backup.version} 版存的）`
    } else {
      // 还没有备份（从没有备份功能的老版本更新上来）：游戏模组的 config.json 里存着上次推过去的设置，从那里读回来
      saved = knownOnly(readModConfig(currentConfig(config).gamePath))
      from = '游戏模组的 config.json'
    }
    if (Object.keys(saved).length === 0) return null
  }
  restoredOverlay = { settings: saved, pending: true }
  writeBackSettings(ctx, config, restoredOverlay, from, log, retry)
  return saved
}

/** 把恢复的设置写进 DSH 的配置文件。设置服务可能比本插件晚起来，等一会儿；插件被停掉就不写了（下次启动接着写）。 */
function writeBackSettings(ctx, config, overlay, from, log, { every, tries }) {
  const saved = overlay.settings
  const names = Object.keys(saved).join('、')
  const fail = (why) => log?.('warn', `插件的设置全是默认值，已经按${from}继续用：${names}；`
    + `但没能写回 DSH（${why}），插件页里显示的还是默认值，请在插件页里重新填一次`)
  const id = ctx?.fiber?.entry?.options?.id
  if (!id) return fail('找不到插件在 DSH 配置里的条目')
  let stopped = false
  let timer = null
  let n = 0
  const attempt = async () => {
    if (stopped || restoredOverlay !== overlay) return
    let settings
    try {
      settings = ctx.get?.('settings')
    } catch {}
    if (typeof settings?.update !== 'function') {
      if (++n < tries) timer = setTimeout(attempt, every)
      else fail('这个版本的 DSH 没有设置服务')
      return
    }
    try {
      // 等服务时玩家可能已填了新设置，让这些设置优先。
      if (Object.keys(customizedSettings(config, true)).length > 0) {
        saveBackup(config, log)
        return
      }
      await settings.update(id, { ...saved })
      if (stopped || restoredOverlay !== overlay) return
      overlay.pending = false
      saveBackup(config, log)
      log?.('info', `插件的设置全是默认值，已经从${from}恢复并写回 DSH：${names}`)
    } catch (err) {
      if (!stopped) fail(err?.message ?? err)
    }
  }
  try {
    ctx.effect?.(() => () => {
      stopped = true
      clearTimeout(timer)
    })
  } catch {}
  attempt()
}

/** 只留插件认识、而且不是默认值的设置项。 */
function knownOnly(settings) {
  const known = new Set([...Object.keys(DEFAULTS), ...GUIDE_FIELDS.map(([key]) => key)])
  return Object.fromEntries(Object.entries(settings ?? {}).filter(([key, value]) => known.has(key) && value !== undefined && value !== null && !isDefault(key, value)))
}

/**
 * 游戏里模组 config.json 中由插件推过去的那些设置，换成插件的字段名（字段对应见模组 ModEntry.ApplyRemoteSettings）。
 * 找不到游戏或文件、读不了都返回 {}。
 */
export function modConfigSettings(gamePath) {
  try {
    const dir = findGameDir(gamePath)
    if (!dir) return {}
    const raw = JSON.parse(readFileSync(join(dir, 'Mods', 'BlindWhaleFarmer', 'config.json'), 'utf8').replace(/^﻿/, ''))
    const out = {
      sessionDays: raw.SessionDays,
      sessionMinutes: raw.SessionMinutes,
      freezeTime: raw.McpFreezeTime,
      idleSeconds: raw.McpIdleSeconds,
      hudOpacity: raw.HudOpacity,
      hudBackgroundOpacity: raw.HudBackgroundOpacity,
      hudX: raw.HudX,
      hudY: raw.HudY,
      forageRadius: raw.ForageRadius,
      companionMode: ['hybrid', 'command', 'solo'].includes(raw.CompanionMode) ? raw.CompanionMode : undefined,
      allowSpendSharedMoney: raw.AllowSpendSharedMoney,
      aiHomeLocation: raw.AiHomeLocation,
      coSleepDefault: raw.CoSleepDefault,
      passbyEmoteEnabled: raw.PassbyEmoteEnabled,
      passbyEmoteChance: raw.PassbyEmoteChance,
      passbyEmoteCooldownMinutes: raw.PassbyEmoteCooldownMinutes,
      idleFollowEnabled: raw.IdleFollowEnabled,
      idleFollowIntervalSeconds: raw.IdleFollowIntervalSeconds,
      idleFollowDurationSeconds: raw.IdleFollowDurationSeconds,
      proactiveGiftEnabled: raw.ProactiveGiftEnabled,
      proactiveGiftChance: raw.ProactiveGiftChance,
      proactiveGiftCooldownDays: raw.ProactiveGiftCooldownDays,
      extraInstructions: raw.ExtraInstructions,
      reservedItems: raw.ReservedItems,
      guideFile: raw.GuideFile,
      port: raw.McpPort,
    }
    for (const [key, file] of GUIDE_FIELDS)
      if (typeof raw.GuideOverrides?.[file] === 'string') out[key] = raw.GuideOverrides[file]
    return out
  } catch {
    return {}
  }
}

/** 推给模组的设置（字段名和模组 McpServer 的 /settings 对应）。 */
function settingsOf(config) {
  const c = currentConfig(config)
  return {
    sessionDays: c.sessionDays,
    sessionMinutes: c.sessionMinutes,
    freezeTime: c.freezeTime,
    idleSeconds: c.idleSeconds,
    hudOpacity: c.hudOpacity,
    hudBackgroundOpacity: c.hudBackgroundOpacity,
    hudX: c.hudX,
    hudY: c.hudY,
    forageRadius: c.forageRadius,
    companionMode: c.companionMode,
    allowSpendSharedMoney: c.allowSpendSharedMoney,
    aiHomeLocation: c.aiHomeLocation ?? '',
    coSleepDefault: c.coSleepDefault ?? '',
    passbyEmoteEnabled: c.passbyEmoteEnabled,
    passbyEmoteChance: c.passbyEmoteChance,
    passbyEmoteCooldownMinutes: c.passbyEmoteCooldownMinutes,
    idleFollowEnabled: c.idleFollowEnabled,
    idleFollowIntervalSeconds: c.idleFollowIntervalSeconds,
    idleFollowDurationSeconds: c.idleFollowDurationSeconds,
    proactiveGiftEnabled: c.proactiveGiftEnabled,
    proactiveGiftChance: c.proactiveGiftChance,
    proactiveGiftCooldownDays: c.proactiveGiftCooldownDays,
    extraInstructions: c.extraInstructions ?? '',
    reservedItems: c.reservedItems ?? '',
    guideFile: c.guideFile ?? '',
    // 只推玩家改过的篇目：和插件自带的一样（或者清空了）就不推，游戏读自己的文件
    guides: Object.fromEntries(GUIDE_FIELDS
      .map(([key, file]) => [file, (c[key] ?? '').trim()])
      .filter(([file, text]) => text && text !== BUNDLED_GUIDES[GUIDE_FIELDS.find((f) => f[1] === file)[0]])),
  }
}

export function apply(ctx, config) {
  const log = (level, msg) => {
    const text = '[dsh-stardew-blind-whale-farmer] ' + msg
    try {
      if (typeof ctx.logger?.[level] === 'function') ctx.logger[level](text)
      else if (typeof ctx.logger === 'function') ctx.logger(level, text)
    } catch {}
  }
  if (!z) log('warn', '找不到 @deepseek-ai/schemastery，插件页的配置卡片读不到设置；插件按默认设置工作')

  // 更新插件后设置被清空了就先从备份恢复，再做别的（端口、预设这些只在启动时读一次）
  restoreFromBackup(ctx, config, log)
  saveBackup(config, log)

  let running = false

  const sync = async () => {
    // 顺便更新设置备份（插件页里改了设置不会重启插件，所以每轮看一眼）
    saveBackup(config, log)
    if (running) return
    running = true
    try {
      // 每次现读：配置卡片里改了设置不会重启插件
      const url = `http://127.0.0.1:${Number(currentConfig(config).port)}/settings`
      const settings = settingsOf(config)
      // 版本号 = 设置内容的哈希：游戏那边记着上次收到的版本号，不一样（改了设置、或者游戏重开过）才推
      const revision = createHash('sha256').update(JSON.stringify(settings)).digest('hex').slice(0, 16)
      const current = await fetch(url, { signal: AbortSignal.timeout(3000) }).then((r) => r.json())
      if (current?.revision === revision) return
      const res = await fetch(url, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ revision, settings }),
        signal: AbortSignal.timeout(5000),
      })
      const body = await res.json().catch(() => ({}))
      if (res.ok) log('info', body?.message ?? '已把设置推送到游戏')
      else log('warn', `游戏拒绝了设置（HTTP ${res.status}）：${body?.error ?? ''}`)
    } catch {
      // 游戏没开或者还在加载：下一轮再试
    } finally {
      running = false
    }
  }

  ctx.effect(() => {
    sync()
    const timer = setInterval(sync, SYNC_EVERY_MS)
    return () => clearInterval(timer)
  })

  // 自动装模组：结果和上次一样就不重复记日志（游戏开着时每分钟都会是 busy）
  let lastInstall = ''
  const install = () => {
    const c = currentConfig(config)
    if (!c.autoInstallMod) return
    let result
    try { result = installMod({ gameDir: c.gamePath }) } catch (err) { result = { state: 'error', message: String(err?.message ?? err) } }
    if (result.message === lastInstall) return
    lastInstall = result.message
    log(result.state === 'installed' || result.state === 'current' ? 'info' : 'warn', result.message)
  }
  ctx.effect(() => {
    install()
    const timer = setInterval(install, INSTALL_EVERY_MS)
    return () => clearInterval(timer)
  })

  const c = currentConfig(config)
  if (c.presetEnabled) registerPreset(ctx, c, log)
  if (c.gatewayEnabled) registerGateway(ctx, c, log)
  // 自动续玩一直挂着，开关和次数在出事的时候现读，卡片里改了马上生效
  registerAutoContinue(ctx, config, log)
  // 在游戏左上角显示 AI 想法：监听会话与流式事件，开关和端口现读，卡片里改了马上生效
  registerThoughtForwarding(ctx, config)
  // 配置卡片里的“一键联机”按钮
  registerCoopRoute(ctx, () => ({ port: c.port, gamePath: currentConfig(config).gamePath }), log)
}

/** 预设里连游戏的 MCP 客户端这一行（DSH 自带的 @deepseek-ai/dsh-mcp-client）。 */
export function mcpClientRow(config) {
  const c = currentConfig(config)
  return {
    id: 'mcp-stardew',
    name: '@deepseek-ai/dsh-mcp-client',
    config: {
      serverName: 'stardew',
      transport: 'streamable-http',
      url: `http://127.0.0.1:${c.port}/mcp`,
      toolCallTimeoutMs: c.toolTimeoutMinutes * 60 * 1000,
      // 先开 DSH 后开游戏、或者游戏关了很久再开都没关系：一直在后台重连（间隔最长 30 秒）。
      // dsh-mcp-client 用完次数就注销工具、不再重试，所以给一个用不完的次数（10 万次约 35 天）
      reconnect: { maxAttempts: 100000 },
    },
  }
}

/** 预设里“开游戏”工具这一行（本包的 ./launcher 子模块）：游戏没开时 AI 用它启动游戏、读存档。 */
export function launcherRow(config) {
  const c = currentConfig(config)
  return {
    id: 'stardew-launcher',
    name: 'dsh-stardew-blind-whale-farmer/launcher',
    config: { port: c.port, gamePath: c.gamePath, toolTimeoutMinutes: c.toolTimeoutMinutes },
  }
}

/**
 * 注册“星露谷”会话预设 = 基础预设（默认 standard）的全部子插件 + 连游戏的 MCP 客户端。
 * 只有选了这个预设的会话才会加载星露谷的工具和说明，其他会话的上下文里没有它们。
 *
 * 每次 DSH 启动都从基础预设现读一遍，DSH 升级 standard 时这里自动跟着变，不会留着旧副本。
 * 不在 inject 里声明 agentPresets：cordis 只有“必需依赖”，声明了的话没有预设服务的 DSH 上
 * 整个插件（包括设置同步）都起不来；所以运行时去取，取不到就只做设置同步。
 */
function registerPreset(ctx, config, log) {
  const c = currentConfig(config)
  ctx.effect(() => {
    let disposed = false
    let unregister = null
    let tries = 0
    const attempt = async () => {
      if (disposed) return
      let presets
      try {
        presets = ctx.get?.('agentPresets')
      } catch {}
      const base = presets?.definitions?.get?.(c.basePreset)
      if (!presets || !base) {
        // 预设都是启动时注册的，可能比本插件晚一点；等 2 分钟还没有就放弃
        if (++tries <= 60) timer = setTimeout(attempt, 2000)
        else log('warn', presets ? `找不到基础预设“${c.basePreset}”，没有创建星露谷预设` : '这个版本的 DSH 没有会话预设服务，没有创建星露谷预设')
        return
      }
      if (presets.definitions.has(PRESET_ID)) {
        log('warn', `已经有 id 为“${PRESET_ID}”的预设了（可能在 profile 里手动写过），没有重复创建`)
        return
      }
      try {
        const remove = await presets.register({
          id: PRESET_ID,
          name: c.presetName,
          description: `在“${c.basePreset}”预设的基础上，加上玩星露谷的工具（需要装了大肥鱼种白饭模组；游戏没开时 AI 能自己启动游戏、读存档）`,
          order: 50,
          // 每一行浅拷贝一份：Loader 可能会给行补 id 之类的字段，别改到 standard 自己的数据
          plugins: [...base.config.plugins.map((row) => ({ ...row })), mcpClientRow(c), launcherRow(c)],
        })
        if (disposed) await remove?.()
        else {
          unregister = remove
          log('info', `已创建会话预设“${c.presetName}”（${PRESET_ID}）：新建会话时选它就能玩星露谷`)
        }
      } catch (error) {
        log('warn', '创建星露谷预设失败：' + (error?.message ?? error))
      }
    }
    let timer = setTimeout(attempt, 0)
    return () => {
      disposed = true
      clearTimeout(timer)
      unregister?.()
    }
  })
}

// ───────────────────────── 单入口工具 stardew ─────────────────────────

/** 入口工具的名字。 */
export const GATEWAY_TOOL = 'stardew'

/** DSH 会把正常返回的字符串记成成功。保留模组的错误说明，同时让宿主把这次调用记成失败。 */
function gatewayResult(text, isError = false) {
  if (!text?.trim()) throw new Error('游戏没有返回内容')
  if (isError || /^(失败|错误)[：:]/.test(text.trimStart())) throw new Error(text)
  return text
}

/**
 * action="help" 的内容：操作规则 + MCP 说明 + 精简的动作列表。
 * 连接说明里还夹着整份攻略（“## 游戏常识”到“## 通过 MCP 玩的额外说明”之间），这里去掉，要看再用 get_guide。
 */

export function helpText(instructions, tools) {
  let rules = instructions ?? ''
  const guideStart = rules.indexOf('## 游戏常识')
  const mcpNotes = rules.indexOf('## 通过 MCP 玩的额外说明')
  if (guideStart >= 0 && mcpNotes > guideStart) rules = rules.slice(0, guideStart) + rules.slice(mcpNotes)
  const lines = tools.map((t) => {
    const props = t.inputSchema?.properties ?? {}
    const required = new Set(t.inputSchema?.required ?? [])
    const params = Object.keys(props).map((k) => (required.has(k) ? k : k + '?')).join(', ')
    const summary = String(t.description ?? '').split(/[。.\n]/)[0]
    return `- ${t.name}(${params})：${summary}`
  })
  return [
    `# 用 ${GATEWAY_TOOL} 工具玩星露谷`,
    `下面说的每个“工具”，都通过 ${GATEWAY_TOOL} 工具调用：action 填动作名，args 填参数对象，例如 {"action":"move_to","args":{"x":64,"y":15}}。参数后面带 ? 的可以不填。`,
    '',
    rules.trim(),
    '',
    `## 全部动作（${tools.length} 个；不确定参数含义时，先按名字和说明猜，失败信息会告诉你哪里不对）`,
    ...lines,
  ].join('\n')
}

/**
 * 在所有会话里注册一个入口工具：常驻上下文里只有它自己的简短说明，
 * 真要玩时 action="help" 再把规则和动作列表读进来；具体动作转发给游戏里的 MCP 服务器。
 * 和预设一样不在 inject 里声明 tools，运行时去取，取不到就不注册（不影响设置同步）。
 */
function registerGateway(ctx, config, log) {
  const c = currentConfig(config)
  const timeoutMs = c.toolTimeoutMinutes * 60 * 1000
  const tool = defineTool({
    name: GATEWAY_TOOL,
    description:
      '玩《星露谷物语》（装了“大肥鱼种白饭”模组）。游戏没开时先 action="launch_game"（会启动游戏并读存档，args 可传 {"save":"存档名"}，不传优先读 AI 的存档）；'
      + '玩家想和你一起玩（联机）时先说一声会多开一个窗口、请玩家在标着“你的窗口”的游戏里照平时读档，再 action="launch_coop"；'
      + '第一次用先调 action="help"，会告诉你操作规则和全部动作；'
      + '每次行动前先 action="get_state" 看游戏状态；然后 action=动作名、args=参数对象，比如 {"action":"water_crops"}、{"action":"move_to","args":{"x":64,"y":15}}。'
      + '攻略用 action="get_guide"。',
    parameters: {
      action: { type: 'string', required: true, description: '动作名：launch_game、launch_coop、help、get_state、get_guide，或 help 列出的任意动作' },
      args: { type: 'object', additionalProperties: true, description: '动作的参数对象；没有参数就不填' },
    },
    output: {
      schema: { type: 'string' },
      render: (_args, value) => [{ type: 'text', text: String(value) }],
    },
    async execute(args, exec) {
      const action = String(args?.action ?? '').trim()
      const signal = exec?.signal ? AbortSignal.any([exec.signal, AbortSignal.timeout(timeoutMs)]) : AbortSignal.timeout(timeoutMs)
      try {
        // 开游戏、读存档：游戏没开时模组不在，只能插件这边做
        if (action === 'launch_game')
          return gatewayResult(await launchGame({ port: c.port, gamePath: currentConfig(config).gamePath, save: args?.args?.save, signal }))
        if (action === 'launch_coop')
          return gatewayResult(await waitCoop({ port: c.port, gamePath: currentConfig(config).gamePath, farmhand: args?.args?.farmhand, newName: args?.args?.new_name }, signal))
        if (!action || action === 'help') {
          const init = await mcpCall(c.port, 'initialize', {
            protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'dsh-stardew-gateway', version: '1' },
          }, signal)
          const list = await mcpCall(c.port, 'tools/list', {}, signal)
          return helpText(init?.instructions, list?.tools ?? [])
        }
        const result = await mcpCall(c.port, 'tools/call', { name: action, arguments: args?.args ?? {} }, signal)
        const text = (result?.content ?? []).filter((p) => p.type === 'text').map((p) => p.text).join('\n')
        return gatewayResult(text, result?.isError)
      } catch (error) {
        if (exec?.signal?.aborted) throw error
        if (signal.aborted) throw new Error(`失败：等了 ${c.toolTimeoutMinutes} 分钟还没做完，已放弃等待（游戏里的动作可能还在继续）。先 action="get_state" 看看现在的情况`, { cause: error })
        if (/^(失败|错误)[：:]/.test(error?.message?.trimStart())) throw error
        const reason = error?.cause?.code === 'ECONNREFUSED' || /fetch failed/i.test(String(error?.message))
          ? '连不上游戏：游戏可能没开。用 action="launch_game" 启动游戏并读存档（args 可传 {"save":"存档名"}）'
          : String(error?.message ?? error)
        throw new Error('失败：' + reason, { cause: error })
      }
    },
  })
  ctx.effect(() => {
    let tools
    try {
      tools = ctx.get?.('tools')
    } catch {}
    if (!tools?.register) {
      log('warn', '这个版本的 DSH 没有工具注册服务，没有添加 stardew 入口工具')
      return () => {}
    }
    let off
    try {
      off = tools.register(tool)
      log('info', '已在所有会话里添加 stardew 入口工具')
    } catch (error) {
      log('warn', '添加 stardew 入口工具失败：' + (error?.message ?? error))
    }
    return () => {
      try { typeof off === 'function' ? off() : off?.dispose?.() } catch {}
    }
  })
}

// ───────────────────────── 模型回复坏掉时自动续玩 ─────────────────────────

/** 模型把工具调用标记当成普通文字吐出来（服务商没解析成工具调用）的样子。 */
const BROKEN_TOOL_CALL = /｜DSML｜|<｜tool▁call/

export const AUTO_CONTINUE_TEXT =
  '（自动续玩）你上一条回复的工具调用格式坏了，没有执行。不用解释，直接接着玩：先 get_state 看看现在的情况再行动。'

/** 玩家说了“玩半小时”“玩 4 个游戏日”（AI 用 play_for 记下），AI 却做完一件事就停了：接着玩的提示。 */
export function goalAsk(goal) {
  const parts = []
  if (Number(goal.days) > 0) parts.push(`${goal.days} 个游戏日`)
  if (Number(goal.minutes) > 0) parts.push(`${goal.minutes} 分钟`)
  return parts.join('、')
}

export function goalContinueText(goal) {
  const parts = []
  const days = Number(goal.days) || 0
  const minutes = Number(goal.minutes) || 0
  if (days > 0) {
    const done = Number(goal.daysDone) || 0
    parts.push(done >= days ? `${days} 个游戏日已经玩够` : `要玩 ${days} 个游戏日，现在才第 ${done + 1}/${days} 天`)
  }
  if (minutes > 0) {
    const played = Number(goal.played) || 0
    parts.push(played >= minutes
      ? `${minutes} 分钟已经玩够`
      : `要玩 ${minutes} 分钟，现在才玩了 ${Math.floor(played)} 分钟，还剩约 ${Math.max(1, Math.ceil(minutes - played))} 分钟`)
  }
  const sleep = days > 0 && (Number(goal.daysDone) || 0) < days ? '今天的活做完就 sleep，醒来接着玩新的一天；' : ''
  return `（自动续玩）玩家的游玩要求：${parts.join('；')}。`
    + `没玩够，不用跟玩家汇报，也不要问玩家做什么：直接接着玩，${sleep}先 get_state 看看现在的情况再挑下一件事做。`
    + '（玩家要是已经说了不玩了，就用 play_for 传 minutes=0、days=0 取消，然后停下。）'
}

/** 开启“保持唤醒”后，AI 正常说完、回合结束时自动续玩的提示。 */
export const KEEP_AWAKE_TEXT =
  '（自动续玩）继续玩，按自己的计划做下一件事：先 get_state 看看现在的情况再行动。（玩家要是说过不玩了就停下。）'

/** 玩家没说玩多久时，AI 睡醒进入新的一天后自动接着玩的提示。 */
export function sleepContinueText(day, maxDays) {
  return '（自动续玩）新的一天开始了，玩家没说停，接着玩：不用跟玩家汇报，也不要问玩家做什么，先 get_state 看看现在的情况再挑事做。'
    + `（这是第 ${day}/${maxDays} 天自动续玩，玩家要是说过不玩了就停下。）`
}

/** 问游戏里的模组当前游玩状态：目标、是否到游玩上限、是否玩家接管或内置 AI 运行中。连不上返回 null。 */
async function gameStatus(port) {
  try {
    const res = await fetch(`http://127.0.0.1:${Number(port)}/settings`, { signal: AbortSignal.timeout(3000) })
    const data = await res.json()
    const goal = data?.goal?.pending ? data.goal : null
    const sessionText = typeof data?.session === 'string' ? data.session : ''
    const sessionEnded = Boolean(data?.sessionEnded)
      || sessionText.includes('本次游玩已经结束')
      || sessionText.includes('本次游玩时间到了')
    return {
      goal,
      sessionEnded,
      playerInControl: Boolean(data?.playerInControl),
      agentRunning: Boolean(data?.agentRunning),
    }
  } catch {
    return null
  }
}

/** 问游戏里的模组：玩家要求的游玩时长还没玩够吗？没够返回 {minutes, played, days, daysDone}，否则（或连不上）返回 null。 */
export async function pendingGoal(port) {
  return (await gameStatus(port))?.goal ?? null
}

/** 是不是星露谷的工具：预设里的 mcp__stardew__*，或者入口工具 stardew。 */
function isStardewTool(name) {
  return typeof name === 'string' && (name === GATEWAY_TOOL || name.startsWith('mcp__stardew__'))
}

/** 是不是调用了 sleep 工具（预设的 mcp__stardew__sleep 或入口工具 stardew 的 action="sleep"）。 */
function isSleepCall(data) {
  const toolName = data?.name
  if (toolName === 'mcp__stardew__sleep') return true
  if (toolName === GATEWAY_TOOL) {
    let args = data?.arguments
    if (typeof args === 'string') {
      try { args = JSON.parse(args) } catch { return false }
    }
    return String(args?.action ?? '').trim() === 'sleep'
  }
  return false
}

/** 从 tool/result 消息里抽出纯文本。 */
function resultText(msg) {
  const content = msg?.content
  if (typeof content === 'string') return content
  if (Array.isArray(content)) return content.filter((c) => c?.type === 'text' && typeof c.text === 'string').map((c) => c.text).join('\n')
  return ''
}

/** sleep 的返回文字是否说明已经进入（或正在进入）新的一天（排除失败、联机等待、夜里选职业/起名/弹窗等）。 */
const SLEPT_NEW_DAY = /睡醒了|正在进入新的一天|可以开始新的一天/

function isSleptNewDay(text) {
  const t = String(text ?? '').trim()
  return Boolean(t) && !/^失败[：:]/.test(t) && SLEPT_NEW_DAY.test(t)
}

/**
 * 盯着每个会话的事件：这一轮调用过星露谷工具、这一轮正常结束了，并且满足以下之一：
 *   1. 最后一条回复是坏掉的工具调用；
 *   2. 玩家要求的游玩时长（play_for）还没玩够；
 *   3. 开启了“保持唤醒”（keepAwake，默认开），且未到游玩上限、未玩家接管、未运行内置 AI；
 *   4. 关闭了“保持唤醒”，但这一轮成功 sleep 进入了新的一天且没到连续续玩天数上限（autoContinueDays）。
 * 满足条件就等会话空闲后排一条“接着玩”（和 DSH 自己的目标续跑、后台任务通知一样用 agent.followup）。
 * 玩家按了停止（回合不是正常结束）、或者自己发了话，都不续；玩家发一条消息后，睡醒续玩天数清零。
 * 连续 autoContinueMax 次都没有一次游戏动作成功就不再续，免得模型一直坏掉时无限循环。
 */
function registerAutoContinue(ctx, config, log) {
  if (typeof ctx.on !== 'function') return
  const sessions = new Map()
  const stateOf = (id) => {
    let s = sessions.get(id)
    if (!s) {
      sessions.set(id, (s = {
        id,
        generation: 0,
        timer: null,
        playing: false,
        broken: false,
        streak: 0,
        calls: new Set(),
        sleepCalls: new Set(),
        sleptNewDay: false,
        sleepDays: 0,
        // 玩完一轮后还没发出去的续玩。系统插进来的回合没碰游戏时，等那一回合结束再接着办。
        owed: null,
      }))
    }
    return s
  }
  // 回合切换或玩家发话时，旧的状态查询和等空闲的定时器一起作废。
  const invalidate = (s) => {
    s.generation++
    clearTimeout(s.timer)
    s.timer = null
  }

  const continueLater = (s, text = AUTO_CONTINUE_TEXT, summary = '模型回复坏了，自动接着玩', onSent = null) => {
    const { id, generation } = s
    const send = (attempt) => {
      if (generation !== s.generation) return
      s.timer = null
      // 只有还在等的时候才留着 owed；发出去了、或者决定不发，都算办完了。
      const owed = s.owed
      s.owed = null
      if (!currentConfig(config).autoContinue) return
      const agent = ctx.get?.('agents')?.get?.(id)
      if (!agent) return
      if (agent.status !== 'idle') {
        if (attempt >= 20) return
        s.owed = owed
        s.timer = setTimeout(send, 1500, attempt + 1)
        return
      }
      // 收件箱也可能是系统注入的消息，只有收到玩家本人的 user/message 才清零天数、不再续玩。
      if (agent.inbox?.nextTurn?.length) {
        s.owed = owed
        return
      }
      // 会话里有 DSH 自己的 /目标 在跑：它的续跑会接着发，这里不重复发
      try {
        if (ctx.get?.('goals')?.get?.(agent)?.phase === 'active') return
      } catch {}
      if (generation !== s.generation) return
      try {
        agent.followup(Object.freeze({
          id: randomUUID(),
          role: 'user',
          content: [{ type: 'text', text }],
          source: { kind: name, form: 'notice', summary },
        }))
        // 只计实际发出的续玩。被新回合、玩家消息等取消的等待不占次数。
        s.streak++
        onSent?.()
        log('info', `会话 ${id}：${summary}，已自动发“接着玩”`)
      } catch (error) {
        log('warn', `自动续玩失败：${error?.message ?? error}`)
      }
    }
    s.timer = setTimeout(send, 1500, 0)
  }

  ctx.effect(() => {
    const off = ctx.on('session/event', (session, event) => {
      const id = session?.id
      if (!id || !event) return
      const s = stateOf(id)
      switch (event.type) {
        case 'user/message': {
          // 只有玩家本人发的消息（kind === 'user'）才清零睡醒自动续玩计数；
          // DSH 注入的 time-context / runtime-context / repeat-tool-reminder / 本插件 followup / 缺省 kind 都不清零，避免无限续玩
          const kind = event.data?.source?.kind ?? event.data?.message?.source?.kind
          if (kind === 'user') {
            invalidate(s)
            s.owed = null
            s.sleepDays = 0
          }
          return
        }
        case 'turn/start':
          invalidate(s)
          s.playing = false
          s.broken = false
          s.calls.clear()
          s.sleepCalls.clear()
          s.sleptNewDay = false
          return
        case 'tool/call':
          if (isStardewTool(event.data?.name)) {
            s.playing = true
            s.calls.add(event.data.callId)
            if (isSleepCall(event.data)) s.sleepCalls.add(event.data.callId)
          }
          return
        case 'tool/result': {
          // 游戏动作成功过一次，说明模型恢复正常了，续玩次数重新计
          const msg = event.data?.message
          if (msg && !msg.isError && s.calls.has(msg.toolCallId)) {
            s.streak = 0
            if (s.sleepCalls.has(msg.toolCallId) && isSleptNewDay(resultText(msg))) s.sleptNewDay = true
          }
          return
        }
        case 'assistant/message': {
          const content = event.data?.message?.content ?? []
          const text = content.filter((c) => c.type === 'text').map((c) => c.text).join('')
          s.broken = !content.some((c) => c.type === 'tool-call') && BROKEN_TOOL_CALL.test(text)
          return
        }
        case 'turn/end': {
          invalidate(s)
          if (event.data?.reason?.kind !== 'completed') {
            s.owed = null
            return
          }
          if (s.playing) s.owed = { broken: s.broken, sleptNewDay: s.sleptNewDay || s.owed?.sleptNewDay === true }
          if (!s.owed) return
          const generation = s.generation
          const owed = s.owed
          const { broken, sleptNewDay } = owed
          s.broken = false
          s.sleptNewDay = false
          const c = currentConfig(config)
          if (!c.autoContinue) {
            s.owed = null
            return
          }
          const later = (...message) => {
            s.owed = owed
            continueLater(s, ...message)
          }
          const tooMany = () => {
            if (s.streak < Number(c.autoContinueMax)) return false
            log('warn', `会话 ${id} 连续 ${s.streak} 次自动续玩都没有成功的游戏动作，不再自动续玩`)
            return true
          }
          if (broken) {
            s.owed = null
            if (tooMany()) return
            later()
            return
          }
          // 正常说完了：优先看玩家要求的时长（play_for）有没有玩够；
          // 没有目标时，如果开着“保持唤醒”就自动接着玩（受游玩上限、玩家接管、内置 AI、防循环次数控制）；
          // 关掉“保持唤醒”时保持原行为：只有刚睡醒进入新的一天且没到 autoContinueDays 上限时才续。
          gameStatus(c.port).then((status) => {
            if (generation !== s.generation) return
            s.owed = null
            if (!status) return
            if (status.goal) {
              if (tooMany()) return
              later(goalContinueText(status.goal), `玩家要玩 ${goalAsk(status.goal)}，还没玩够`)
              return
            }
            if (status.playerInControl || status.agentRunning || status.sessionEnded) return
            if (c.keepAwake) {
              if (tooMany()) return
              later(KEEP_AWAKE_TEXT, '保持唤醒，自动接着玩')
              return
            }
            if (!sleptNewDay) return
            const maxDays = Math.max(0, Math.floor(Number(c.autoContinueDays) || 0))
            if (maxDays <= 0) return
            if (s.sleepDays >= maxDays) {
              log('info', `会话 ${id}：已自动续玩 ${maxDays} 天，停下等玩家`)
              return
            }
            if (tooMany()) return
            const nextDay = s.sleepDays + 1
            later(
              sleepContinueText(nextDay, maxDays),
              `睡醒自动续玩 第 ${nextDay}/${maxDays} 天`,
              () => { s.sleepDays = nextDay },
            )
          })
          return
        }
      }
    })
    return () => {
      off?.()
      sessions.forEach(invalidate)
      sessions.clear()
    }
  })
}

// ───────────────────────── 在游戏左上角显示 AI 想法 ─────────────────────────

/** 发给游戏 HUD 的单条想法最大长度（合成一行，和内置 AI 一致）。 */
export const THOUGHT_MAX_CHARS = 200

/** 流式增量转发节流间隔（毫秒）：最多每秒发一次 POST /thought。 */
export const THOUGHT_THROTTLE_MS = 1000

/** 整理自然语言想法：去控制字符、合成一行、截断到上限；坏掉的工具调用文字不当成想法。 */
export function formatThoughtText(text, maxLen = THOUGHT_MAX_CHARS) {
  if (typeof text !== 'string') return ''
  const cleaned = text
    .replace(/[\r\n\t]+/g, ' ')
    .replace(/[\u0000-\u001f\u007f-\u009f]/g, '')
    .replace(/\s+/g, ' ')
    .trim()
  if (!cleaned || BROKEN_TOOL_CALL.test(cleaned)) return ''
  if (maxLen > 0 && cleaned.length > maxLen) return maxLen === 1 ? '…' : cleaned.slice(0, maxLen - 1) + '…'
  return cleaned
}

/**
 * 从 assistant/message 的 content blocks 中抽出自然语言文字（忽略 tool-call 等非文字块）。
 * 优先显示对用户可见的 text，其次显示思考/推理（reasoning）。
 */
export function extractAssistantThought(content) {
  if (!Array.isArray(content)) return ''
  const text = formatThoughtText(content.filter((c) => c?.type === 'text' && typeof c.text === 'string').map((c) => c.text).join(' '))
  if (text) return text
  return formatThoughtText(content.filter((c) => c?.type === 'reasoning' && typeof c.text === 'string').map((c) => c.text).join(' '))
}

/**
 * 监听 DSH 的 agent/assistant-stream（流式增量：reasoning-delta / text-delta / block-end）和
 * session/event 的 assistant/message，把玩星露谷会话里 AI 的思考与说话内容节流后 POST 给模组 /thought。
 * 模组没开或请求失败时静默忽略，不影响 DSH 正常运行。
 */
function registerThoughtForwarding(ctx, config) {
  if (typeof ctx.on !== 'function') return
  const stardewSessions = new Set()
  const streamBuffers = new Map()
  let lastSentAt = 0
  let lastSentText = ''
  let pendingText = null
  let throttleTimer = null

  const isStardewSession = (id, session) => {
    if (!id) return false
    if (stardewSessions.has(id)) return true
    if (session?.header?.agentPreset === PRESET_ID) {
      stardewSessions.add(id)
      return true
    }
    return false
  }

  const postThought = (text) => {
    const c = currentConfig(config)
    if (!c.showThoughtInGame) return
    const url = `http://127.0.0.1:${Number(c.port)}/thought`
    fetch(url, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ text }),
      signal: AbortSignal.timeout(2000),
    }).catch(() => {
      // 游戏没开或请求失败时静默忽略
    })
  }

  const scheduleThought = (rawText) => {
    if (!currentConfig(config).showThoughtInGame) return
    const text = formatThoughtText(rawText)
    if (!text) return
    if (text === lastSentText && pendingText === null) return
    const now = Date.now()
    const elapsed = now - lastSentAt
    if (elapsed >= THOUGHT_THROTTLE_MS && !throttleTimer) {
      lastSentAt = now
      lastSentText = text
      pendingText = null
      postThought(text)
      return
    }
    pendingText = text
    if (!throttleTimer) {
      const waitMs = Math.max(0, THOUGHT_THROTTLE_MS - elapsed)
      throttleTimer = setTimeout(() => {
        throttleTimer = null
        const next = pendingText
        pendingText = null
        if (!next || next === lastSentText) return
        if (!currentConfig(config).showThoughtInGame) return
        lastSentAt = Date.now()
        lastSentText = next
        postThought(next)
      }, waitMs)
    }
  }

  ctx.effect(() => {
    const offSession = ctx.on('session/event', (session, event) => {
      const id = session?.id
      if (!id || !event) return
      if (session?.header?.agentPreset === PRESET_ID) stardewSessions.add(id)
      if (event.type === 'tool/call') {
        if (isStardewTool(event.data?.name)) stardewSessions.add(id)
        return
      }
      if (event.type === 'assistant/message') {
        const content = Array.isArray(event.data?.message?.content) ? event.data.message.content : []
        if (content.some((c) => c?.type === 'tool-call' && isStardewTool(c.name))) stardewSessions.add(id)
        if (!isStardewSession(id, session)) return
        streamBuffers.delete(id)
        const thought = extractAssistantThought(content)
        if (thought) scheduleThought(thought)
      }
    })

    const offStream = ctx.on('agent/assistant-stream', (payload) => {
      const agent = payload?.agent
      const frame = payload?.frame
      const id = agent?.id ?? agent?.session?.id
      if (!id || !frame) return
      if (agent?.session?.header?.agentPreset === PRESET_ID) stardewSessions.add(id)
      if (frame.type === 'start') {
        streamBuffers.set(id, { reasoning: '', text: '' })
        return
      }
      if (frame.type === 'end') {
        const buf = streamBuffers.get(id)
        streamBuffers.delete(id)
        if (buf && isStardewSession(id, agent?.session)) {
          const text = buf.text.trim() ? buf.text : buf.reasoning
          if (text) scheduleThought(text)
        }
        return
      }
      if (frame.type === 'chunk') {
        const chunk = frame.chunk
        if (!chunk) return
        if (chunk.type === 'tool-call-delta') {
          if (isStardewTool(chunk.name)) stardewSessions.add(id)
          return
        }
        let buf = streamBuffers.get(id)
        if (!buf) {
          buf = { reasoning: '', text: '' }
          streamBuffers.set(id, buf)
        }
        if (chunk.type === 'text-delta' && typeof chunk.text === 'string') {
          buf.text += chunk.text
          if (isStardewSession(id, agent?.session)) scheduleThought(buf.text)
        } else if (chunk.type === 'reasoning-delta' && typeof chunk.text === 'string') {
          buf.reasoning += chunk.text
          if (isStardewSession(id, agent?.session) && !buf.text.trim()) scheduleThought(buf.reasoning)
        } else if (chunk.type === 'block-end' && chunk.block) {
          if (chunk.block.type === 'text' && typeof chunk.block.text === 'string') {
            buf.text = chunk.block.text
            if (isStardewSession(id, agent?.session)) scheduleThought(buf.text)
          } else if (chunk.block.type === 'reasoning' && typeof chunk.block.text === 'string') {
            buf.reasoning = chunk.block.text
            if (isStardewSession(id, agent?.session) && !buf.text.trim()) scheduleThought(buf.reasoning)
          }
        }
      }
    })

    return () => {
      offSession?.()
      offStream?.()
      clearTimeout(throttleTimer)
      throttleTimer = null
      pendingText = null
    }
  })
}
