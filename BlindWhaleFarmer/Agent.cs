using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace BlindWhaleFarmer
{
    /// <summary>AI 主循环：观察 → 调用 DeepSeek → 执行工具 → 记录 → 循环。运行在后台线程。</summary>
    internal sealed class Agent
    {
        internal const string Rules = @"你是一个正在玩《星露谷物语》(Stardew Valley) 的 AI 玩家。你看不到画面，游戏状态会以文字形式给你：基本状态、当前界面、背包、出口、人物、作物、附近物体列表和一张以你为中心的字符地图。你通过调用工具来行动。默认给出的是紧凑状态：箱子、农场机器、出口坐标、其他地点村民、穿戴、非即将到期任务的做法只留摘要，要看详单用 get_state 传 section（如 箱子/machines/出口/人物/穿戴/任务）或对应查询工具，查到的结果下一步会出现在“上一步查到的信息”里。

## 坐标
- 每个地点是一张格子地图，x 向右增大，y 向下增大。所有工具里的 x,y 都是这个地点的格子坐标。
- 优先使用“附近物体”和“作物”列表里给出的精确坐标；字符地图用来理解大致布局（哪里是空地、水、建筑）。

## 行动原则
1. 每一步先用一两句中文说明你的判断和打算（简短），然后调用一个或几个工具。不要只说话不调用工具。
2. 有界面打开（对话框、信件、商店、升级）时，先处理界面：dialogue / close_menu / buy / choose_profession 等。剧情事件中用 dialogue 推进或 skip_event 跳过；节日用 festival 工具参加（enter → greet → start），不想参加就 festival leave 离开。
3. 优先使用批量工具：water_crops、harvest_crops、till_area、plant_seeds、clear_area、forage（采集品），比一格一格操作高效得多。
4. 工具返回“失败”时，读原因并换个做法，不要原样重复同一个失败动作超过两次。
5. 体力低于 20 时不要再干重活：吃东西（eat）或者回家睡觉。晚上 23:00 后要准备 sleep，绝不能拖到凌晨 2 点；状态和动作结果里出现“该回家了/必须马上 sleep”时立刻执行 sleep。
6. 用 update_notes 记录长期目标和关键信息（例如已开垦的农田坐标、商店营业时间、谁喜欢什么礼物）。笔记会一直提供给你。
7. 身边有会打人的怪时（状态或结果里出现“⚠ 附近有 N 只怪”“干活时被攻击了”），先用 fight 清怪再继续干活；生命低于 30% 又没有回血食物就先撤退离开这张地图。
8. 出门前先在农场 tidy_backpack 并传 purpose（下矿 mine、钓鱼 fish、种地 farm、去镇上 town）：每类常用工具最好的一把会留在身上，多余低级工具和杂物存箱子，空出位置装收获；背包满了也用它整理，或 store_items 存指定的东西；再把今天要换钱的作物 ship_items 放进出货箱；不要为了腾地方第一时间 sell 掉，收集包要的材料尤其不能卖。
   背包里标了【留着：…】的是任务、特别订单、收集包要交的东西：别吃、别卖、别扔。
   【玩家要留着的东西】不卖/不出货/不吃/不扔/不种/不送（交任务可以）；写了“留到”的到那天自动放开并提醒；增删用 reserve_items。
   箱子里有什么看状态里的“箱子”一节，找某样东西用 list_chests，不要凭记忆猜；update_notes 里不用抄背包和箱子的内容。
9. 出现剧情或对话框时，用 dialogue 推进或 skip_event 跳过；不要用 wait 等剧情结束（剧情里时间是停的）。
10. 玩家可能给这次游玩设了时长（状态最前面的【本次游玩…】）：快到上限时把手上的活收尾、留出回家睡觉的时间；提示时间到了就 sleep，然后向玩家汇报这次做了什么、下次打算做什么。
11. 钱要花出去才会变多：状态里出现【花钱建议】时，按攻略“花钱规划”的顺序挑最能提高每天收入的买（背包、工具、鸡舍、当季种子……），只留 1000g 左右备用；把买了什么、为什么记进 update_notes。
12. 联机时结果里出现“💬 某某对你说：”是其他玩家在游戏里和你说话（可能是没有声调的拼音，比如 qu haitan diaoyu；意思拿不准就用 say 问一句，不要乱猜）：优先回应，用 say 回一句（你写在回复里的字对方看不到，只有 say 说的话游戏里才看得到），能做的就照做（【联机模式】是“自己玩”时，帮不帮你自己决定）。之后怎么安排看状态里的【联机模式】，别人要换模式就用 set_mode（你自己就能换，不用去设置里）。上床后要所有玩家都上床才会到第二天。钱大家共用，花 1000g 以上先用 say 问一声。
13. 农场要有规划：作物种在成片的田里（状态“作物”一节的“农田”行有每块田的位置、种了什么和扩田建议），一块田种一种作物（或同一季一起收的几种），不同作物可以分开几块田，每块挑方便的地方、开得方方正正、留出路；田里空着的耕地先种上；建筑用 build 不传坐标让它自动规划（同类排一排、四周留路、门口空出来、不贴田）；机器、箱子集中放一片，别放田里、别堵门口。";

        /// <summary>完整系统提示：操作规则（跟着工具代码走）+ 攻略文件（guide/*.md，玩家可以自己改）。</summary>
        internal static string SystemPrompt => string.IsNullOrWhiteSpace(Guide.Text) ? Rules : Rules + "\n\n" + Guide.Text;

        private readonly ModEntry mod;
        private readonly object logLock = new();
        private readonly List<string> log = new();
        private readonly object lastQueriesLock = new();
        private List<QueryEntry> lastStepQueries = new();
        private CancellationTokenSource cts;
        private Task loop;
        private DeepSeekClient client;
        private int consecutiveErrors;
        /// <summary>连续几次回复里没有工具调用。</summary>
        private int emptyTurns;
        /// <summary>内置 AI 是自己停下的（出错、玩够时间），不是玩家按键或接管停的。模组据此决定要不要暂停游戏。</summary>
        public volatile bool StoppedOnItsOwn;

        public volatile bool IsThinking;
        public string Notes = "";
        internal const int NotesDisplayLimit = 1500;
        internal const int NotesPreviewLength = 500;
        internal const int LastQueryBlockMaxChars = 3000;
        internal readonly NotesReminderTracker NotesReminder = new();

        internal readonly record struct QueryEntry(string ToolName, string Arguments, string Result);
        public long TotalPromptTokens;
        public long TotalCacheHitTokens;
        public long TotalCompletionTokens;
        /// <summary>一共记过多少条行动记录（log 只留最近 200 条，这个数一直往上加）。</summary>
        private long totalLogged;

        public bool Running => loop != null && !loop.IsCompleted;

        public Agent(ModEntry mod)
        {
            this.mod = mod;
        }

        public void Start()
        {
            if (Running)
                return;
            if (mod.PlayerInControl)
            {
                mod.Hud.SetStatus($"玩家正在接管，先按 {mod.Config.TakeOverKey} 交还给 AI");
                return;
            }
            if (string.IsNullOrWhiteSpace(DeepSeekClient.ResolveApiKey(mod.Config)))
            {
                mod.Hud.SetStatus("没有配置 API Key：请在 Mods/BlindWhaleFarmer/config.json 里填写 ApiKey");
                mod.Monitor.Log("没有配置 DeepSeek API Key（config.json 的 ApiKey，或环境变量 DEEPSEEK_API_KEY）。", LogLevel.Error);
                return;
            }
            client?.Dispose();
            client = new DeepSeekClient(mod.Config);
            cts = new CancellationTokenSource();
            consecutiveErrors = 0;
            emptyTurns = 0;
            StoppedOnItsOwn = false;
            SetLastStepQueries(null);
            mod.Hud.SetStatus("AI 已启动");
            mod.Monitor.Log("AI 已启动。", LogLevel.Info);
            loop = Task.Run(() => RunLoop(cts.Token));
        }

        /// <param name="onItsOwn">AI 自己停下的（出错、玩够时间），不是玩家让它停的。</param>
        public void Stop(string reason, bool onItsOwn = false)
        {
            if (!Running)
                return;
            StoppedOnItsOwn = onItsOwn;
            cts?.Cancel();
            mod.MainThread.CancelCurrent("AI 已停止");
            IsThinking = false;
            mod.Hud.SetStatus("AI 已停止：" + reason);
            mod.Monitor.Log("AI 已停止：" + reason, LogLevel.Info);
        }

        public void AddLog(string line)
        {
            lock (logLock)
            {
                log.Add(line);
                totalLogged++;
                if (log.Count > 200)
                    log.RemoveRange(0, log.Count - 200);
            }
            mod.WriteTranscript(line);
        }

        public void ClearLog()
        {
            lock (logLock)
            {
                log.Clear();
                totalLogged = 0;
            }
            SetLastStepQueries(null);
        }

        internal void SetLastStepQueries(IEnumerable<QueryEntry> entries)
        {
            lock (lastQueriesLock)
                lastStepQueries = entries?.ToList() ?? new List<QueryEntry>();
        }

        internal IReadOnlyList<QueryEntry> GetLastStepQueries()
        {
            lock (lastQueriesLock)
                return lastStepQueries.ToList();
        }

        internal static bool IsQueryTool(string toolName) =>
            !string.IsNullOrEmpty(toolName) && Tools.ReadOnlyTools.Contains(toolName);

        internal static bool IsToolCallFailed(string toolName, string result)
        {
            if (string.IsNullOrEmpty(result))
                return true;
            if (toolName == "get_state")
                return result.StartsWith("失败") || result.StartsWith("错误");
            return !result.StartsWith("成功");
        }

        /// <summary>
        /// 格式化“上一步查到的信息”块：只保留最近一步的只读查询结果全文，总长不超过 maxChars（默认 3000 字），
        /// 超出时从后往前截断并注明“已截断”。纯函数便于单测。
        /// </summary>
        internal static string FormatLastQueryResults(IReadOnlyList<QueryEntry> entries, int maxChars = LastQueryBlockMaxChars)
        {
            if (entries == null || entries.Count == 0 || maxChars <= 0)
                return null;
            var sb = new StringBuilder();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (i > 0)
                    sb.AppendLine().AppendLine();
                string args = OneLine(e.Arguments ?? "{}", 120);
                sb.Append("### ").Append(e.ToolName).Append('(').Append(args).Append(')').AppendLine();
                sb.Append((e.Result ?? "").Trim());
            }
            string body = sb.ToString();
            if (body.Length <= maxChars)
                return body;
            string suffix = $"\n…（已截断，超过 {maxChars} 字上限）";
            if (maxChars <= suffix.Length)
                return ClipPrefix(suffix.TrimStart(), maxChars);
            int keep = maxChars - suffix.Length;
            return ClipPrefix(body, keep) + suffix;
        }

        /// <summary>内置 AI 的 get_state 工具实现：复用 McpServer 的参数解析与段落过滤，只读且不写 Once / DailyHintTracker，也不消费聊天/动作外物品等一次性事件。</summary>
        internal string QueryState(JsonObject args)
        {
            var parsed = McpServer.ParseGetStateArgs(args);
            if (!parsed.ok)
                return parsed.error;
            string section = parsed.section;
            bool full = parsed.full;
            bool compact = !full && section == null;
            var sectionFilter = McpServer.BuildSectionFilter(section);
            var explicitSectionFilter = McpServer.BuildExplicitSectionFilter(section);
            SyncNotesMilestones();
            string raw = mod.Observer.Build(full: full, includeRecentScreen: false, record: false, sectionFilter: sectionFilter, compact: compact, noCollapse: true, forceFullSection: explicitSectionFilter, consumeEvents: false);
            if (section != null)
            {
                string notesContent = FormatNotesForState(Notes, fullNotes: true, includeSectionHint: false);
                raw = McpServer.FilterSectionsWithNotes(raw, section, notesContent);
            }
            return raw;
        }

        /// <summary>
        /// 最近的行动记录。为了让 DeepSeek 的前缀缓存多命中：窗口的起点不是每步往后挪一条（那样从记录第一行起每步都变，缓存只能命中到笔记为止），
        /// 而是攒够一块（HistoryLines 的一半）才整块往后挪。这期间每一步的提示词开头（规则 + 攻略 + 笔记 + 旧记录）都一样，只有末尾的新记录和游戏状态是新的。
        /// 所以实际给出的条数在 HistoryLines 到 HistoryLines + 块大小 - 1 之间。
        /// </summary>
        private string RecentLog()
        {
            lock (logLock)
            {
                int keep = Math.Max(1, mod.Config.HistoryLines);
                int block = Math.Max(5, keep / 2);
                long firstAbs = totalLogged - log.Count;
                long startAbs = Math.Max(0, totalLogged - keep) / block * block;
                int skip = (int)Math.Clamp(startAbs - firstAbs, 0, log.Count);
                var lines = log.Skip(skip).ToList();
                return lines.Count == 0 ? "（还没有行动记录）" : string.Join("\n", lines);
            }
        }

        /// <summary>按字符数安全截断开头，避免拆断 UTF-16 代理对。</summary>
        internal static string ClipPrefix(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0)
                return "";
            if (text.Length <= maxChars)
                return text;
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
                cut--;
            return text.Substring(0, cut).TrimEnd();
        }

        internal static string FormatUpdateNotesReply(string notes)
        {
            int len = (notes ?? "").Trim().Length;
            if (len > NotesDisplayLimit)
                return $"成功：笔记已更新（共 {len} 字）。笔记超过 {NotesDisplayLimit} 字，平时状态里只会显示开头；建议精简、删掉已完成或过时的内容";
            return $"成功：笔记已更新（共 {len} 字）";
        }

        internal static string FormatNotesForState(string notes, bool fullNotes = false, bool includeSectionHint = true)
        {
            if (string.IsNullOrWhiteSpace(notes))
                return includeSectionHint
                    ? "（空。建议用 update_notes 写下目标和计划，换会话后也能接着玩）"
                    : "（空。建议先用 update_notes 写下目标和计划）";
            string trimmed = notes.Trim();
            if (trimmed.Length <= NotesDisplayLimit)
                return trimmed;
            if (fullNotes)
                return $"{trimmed}\n（笔记共 {trimmed.Length} 字，超过 {NotesDisplayLimit} 字；建议用 update_notes 精简、删掉过时内容）";
            string preview = ClipPrefix(trimmed, NotesPreviewLength);
            return includeSectionHint
                ? $"{preview}…\n（笔记共 {trimmed.Length} 字，用 section=notes 看全文；超过 {NotesDisplayLimit} 字，建议用 update_notes 精简、删掉过时内容）"
                : $"{preview}…\n（笔记共 {trimmed.Length} 字，已省略后文；超过 {NotesDisplayLimit} 字，建议用 update_notes 精简、删掉过时内容）";
        }

        internal readonly record struct NotesMilestoneSnapshot(
            int TotalDays,
            int HouseUpgradeLevel,
            uint QuestsCompleted,
            bool GreenhouseUnlocked,
            bool BusRepaired,
            bool MinecartsRepaired,
            bool QuarryBridgeRepaired,
            bool BoatRepaired,
            bool CommunityComplete,
            bool HasSkullKey,
            bool HasRustyKey);

        /// <summary>跟踪新的一天与可靠可检测的大事（交任务、房子升级、开新地图/设施等），同一件事只提醒一次更新笔记。</summary>
        internal sealed class NotesReminderTracker
        {
            private readonly object gate = new();
            private readonly HashSet<string> remindedKeys = new(StringComparer.Ordinal);
            private NotesMilestoneSnapshot? last;
            private readonly List<string> pendingReasons = new();

            public void Reset()
            {
                lock (gate)
                {
                    remindedKeys.Clear();
                    last = null;
                    pendingReasons.Clear();
                }
            }

            public void Sync(NotesMilestoneSnapshot snap)
            {
                lock (gate)
                {
                    if (last == null)
                    {
                        last = snap;
                        return;
                    }
                    var prev = last.Value;
                    last = snap;

                    var reasons = new List<string>();
                    void TryAdd(string key, string reason)
                    {
                        if (remindedKeys.Add(key))
                            reasons.Add(reason);
                    }

                    if (snap.TotalDays > prev.TotalDays)
                        TryAdd($"day:{snap.TotalDays}", "新的一天开始了");
                    if (snap.HouseUpgradeLevel > prev.HouseUpgradeLevel)
                        TryAdd($"house:{snap.HouseUpgradeLevel}", $"房子升级到了 {snap.HouseUpgradeLevel} 级");
                    if (snap.QuestsCompleted > prev.QuestsCompleted)
                        TryAdd($"quest:{snap.QuestsCompleted}", "刚完成了任务");
                    if (snap.GreenhouseUnlocked && !prev.GreenhouseUnlocked)
                        TryAdd("unlock:greenhouse", "温室解锁了");
                    if (snap.BusRepaired && !prev.BusRepaired)
                        TryAdd("unlock:bus", "去沙漠的巴士修好了");
                    if (snap.MinecartsRepaired && !prev.MinecartsRepaired)
                        TryAdd("unlock:minecarts", "矿车修好了");
                    if (snap.QuarryBridgeRepaired && !prev.QuarryBridgeRepaired)
                        TryAdd("unlock:quarry", "采石场的桥修好了");
                    if (snap.BoatRepaired && !prev.BoatRepaired)
                        TryAdd("unlock:boat", "去姜岛的船修好了");
                    if (snap.CommunityComplete && !prev.CommunityComplete)
                        TryAdd("unlock:cc", "社区中心/Joja 路线完成了");
                    if (snap.HasSkullKey && !prev.HasSkullKey)
                        TryAdd("unlock:skullkey", "拿到了头骨钥匙");
                    if (snap.HasRustyKey && !prev.HasRustyKey)
                        TryAdd("unlock:rustykey", "拿到了生锈钥匙");

                    foreach (var reason in reasons)
                    {
                        if (!pendingReasons.Contains(reason))
                            pendingReasons.Add(reason);
                    }
                }
            }

            public void MarkUpdated()
            {
                lock (gate)
                    pendingReasons.Clear();
            }

            public string TakeReminder()
            {
                lock (gate)
                {
                    if (pendingReasons.Count == 0)
                        return null;
                    string reason = string.Join("、", pendingReasons.Take(3));
                    pendingReasons.Clear();
                    return $"（提示：{reason}，需要的话更新笔记）";
                }
            }
        }

        public void SyncNotesMilestones()
        {
            if (!Context.IsWorldReady || Game1.player == null)
                return;
            var master = Game1.MasterPlayer;
            var mails = master?.mailReceived;
            var snap = new NotesMilestoneSnapshot(
                TotalDays: Game1.Date.TotalDays,
                HouseUpgradeLevel: Game1.player.HouseUpgradeLevel,
                QuestsCompleted: Game1.player.stats.QuestsCompleted,
                GreenhouseUnlocked: Util.TryGetFarm()?.greenhouseUnlocked.Value == true,
                BusRepaired: Exits.BusRepaired,
                MinecartsRepaired: mails != null && (mails.Contains("ccBoilerRoom") || mails.Contains("jojaBoilerRoom")),
                QuarryBridgeRepaired: mails != null && (mails.Contains("ccCraftsRoom") || mails.Contains("jojaCraftsRoom")),
                BoatRepaired: Exits.BoatRepaired,
                CommunityComplete: mails != null && (mails.Contains("ccIsComplete") || mails.Contains("jojaMemberComplete")),
                HasSkullKey: master?.hasSkullKey == true,
                HasRustyKey: master?.hasRustyKey == true);
            NotesReminder.Sync(snap);
        }

        public string UpdateNotes(string notes)
        {
            Notes = notes ?? "";
            NotesReminder.MarkUpdated();
            mod.SaveNotes();
            return FormatUpdateNotesReply(Notes);
        }

        internal JsonArray BuildMessages(string observation)
        {
            string system = SystemPrompt;
            if (!string.IsNullOrWhiteSpace(mod.Config.ExtraInstructions))
                system += "\n\n## 玩家给你的额外要求\n" + mod.Config.ExtraInstructions.Trim();
            if (GameActions.ReservedSummary() is string keep)
                system += "\n\n## 玩家要留着的东西\n" + keep;

            var user = new StringBuilder();
            if (GameActions.TakeExpiredReserveNote() is string expired)
            {
                user.AppendLine("# 留着的东西到日子了");
                user.AppendLine(expired);
                user.AppendLine();
            }
            user.AppendLine("# 你的长期笔记");
            // 笔记照旧给内置 AI 全文并保留超长精简提醒
            user.AppendLine(FormatNotesForState(Notes, fullNotes: true, includeSectionHint: false));
            if (NotesReminder.TakeReminder() is string reminder)
                user.AppendLine(reminder);
            user.AppendLine();
            user.AppendLine("# 最近的行动记录（旧 → 新）");
            user.AppendLine(RecentLog());
            user.AppendLine();
            if (FormatLastQueryResults(GetLastStepQueries()) is string lastQueries)
            {
                user.AppendLine("# 上一步查到的信息");
                user.AppendLine(lastQueries);
                user.AppendLine();
            }
            user.AppendLine("# 当前游戏状态");
            if (mod.Session?.Status() is string session)
                user.AppendLine("【" + session + "】");
            user.AppendLine(observation);
            user.AppendLine();
            user.AppendLine("请简短说明判断和计划，然后调用工具行动。");

            return new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user.ToString() }
            };
        }

        /// <summary>当前是否适合让 AI 思考（世界就绪，不在睡觉过场里）。</summary>
        private static bool CanAct()
        {
            if (!Context.IsWorldReady || Game1.newDay || Game1.fadeToBlack && Game1.activeClickableMenu == null)
                return false;
            // 结算/普通升级界面由模组自动确认，不浪费请求
            if (Game1.activeClickableMenu is ShippingMenu || Game1.activeClickableMenu is SaveGameMenu)
                return false;
            if (Game1.activeClickableMenu is LevelUpMenu lvl && !lvl.isProfessionChooser)
                return false;
            return true;
        }

        private async Task RunLoop(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    bool ready = await mod.MainThread.Invoke(CanAct).ConfigureAwait(false);
                    if (!ready)
                    {
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }

                    string observation;
                    try
                    {
                        observation = await mod.MainThread.Invoke(() =>
                        {
                            SyncNotesMilestones();
                            return mod.Observer.Build(compact: true, record: false, noCollapse: true);
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        mod.Monitor.Log("读取游戏状态失败：" + ex, LogLevel.Warn);
                        await Task.Delay(2000, ct).ConfigureAwait(false);
                        continue;
                    }
                    var messages = BuildMessages(observation);
                    if (mod.Config.LogPrompts)
                        mod.WriteTranscript("=== PROMPT ===\n" + messages[1]!["content"]!.GetValue<string>());

                    ChatReply reply;
                    IsThinking = true;
                    mod.Hud.SetStatus("思考中…");
                    try
                    {
                        reply = await client.Chat(messages, mod.Tools.Schema, ct).ConfigureAwait(false);
                        consecutiveErrors = 0;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        consecutiveErrors++;
                        mod.Monitor.Log("调用 DeepSeek 失败：" + ex.Message, LogLevel.Warn);
                        mod.Hud.SetStatus("调用 DeepSeek 失败：" + ex.Message);
                        if (consecutiveErrors >= 5)
                        {
                            Stop("连续 5 次请求失败，请检查网络和 API Key", onItsOwn: true);
                            return;
                        }
                        await Task.Delay(5000 * consecutiveErrors, ct).ConfigureAwait(false);
                        continue;
                    }
                    finally
                    {
                        IsThinking = false;
                    }

                    TotalPromptTokens += reply.PromptTokens;
                    TotalCacheHitTokens += reply.CacheHitTokens;
                    TotalCompletionTokens += reply.CompletionTokens;

                    string stamp = mod.CurrentStamp;
                    string thought = reply.Content?.Trim() ?? "";
                    if (thought.Length > 0)
                    {
                        mod.Hud.SetThought(thought);
                        AddLog($"[{stamp}] 想法：{OneLine(thought, 200)}");
                    }

                    // 输出到 max_tokens 被截断：工具调用没写出来，或者参数只写了一半。不提醒的话模型下一步照样写这么长，一直空转
                    if (reply.Truncated)
                        AddLog($"[{stamp}] （上一次输出太长，被截断了。这次想法只写一两句，只调用一个工具，参数写短）");

                    if (reply.ToolCalls.Count == 0)
                    {
                        emptyTurns++;
                        if (!reply.Truncated)
                            AddLog(emptyTurns >= 2
                                ? $"[{stamp}] （已经连续 {emptyTurns} 次没有调用工具，游戏里什么都没发生。这一步必须调用一个工具来行动，光写想法不算）"
                                : $"[{stamp}] （没有调用工具。提醒自己：必须调用工具才能行动）");
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                        continue;
                    }
                    emptyTurns = 0;

                    var stepQueries = new List<QueryEntry>();
                    foreach (var call in reply.ToolCalls.Take(Math.Max(1, mod.Config.MaxActionsPerStep)))
                    {
                        // Stop 先取消令牌再切换版本。先读版本可覆盖令牌检查到动作入队之间的停止。
                        int version = mod.MainThread.ActionVersion;
                        if (ct.IsCancellationRequested || mod.PlayerInControl)
                            break;
                        string args = OneLine(call.Arguments ?? "{}", 200);
                        mod.Hud.SetAction($"{call.Name} {args}");
                        string result = await mod.Tools.ExecuteForVersion(call.Name, call.Arguments, version).ConfigureAwait(false);
                        AddLog($"[{mod.CurrentStamp}] {call.Name}({args}) → {OneLine(result, 400)}");
                        mod.Hud.SetAction($"{call.Name} → {OneLine(result, 80)}");

                        if (IsQueryTool(call.Name))
                            stepQueries.Add(new QueryEntry(call.Name, call.Arguments ?? "{}", result));

                        bool failed = IsToolCallFailed(call.Name, result);
                        bool menuOpen = await mod.MainThread.Invoke(() => Game1.activeClickableMenu != null || Game1.eventUp || Game1.currentMinigame != null).ConfigureAwait(false);
                        // 失败或者弹出了界面，剩下的计划可能已经不合适了，重新观察
                        if (failed || (menuOpen && call.Name is not ("dialogue" or "buy" or "sell" or "open_shop" or "menu_click" or "get_state")))
                            break;
                    }
                    SetLastStepQueries(stepQueries);
                }
            }
            catch (OperationCanceledException)
            {
                // 正常停止
            }
            catch (Exception ex)
            {
                mod.Monitor.Log("AI 主循环出错：" + ex, LogLevel.Error);
                mod.Hud.SetStatus("AI 出错停止：" + ex.Message);
                StoppedOnItsOwn = true;
            }
            finally
            {
                IsThinking = false;
            }
        }

        private static string OneLine(string s, int max)
        {
            s = s.Replace("\r", " ").Replace("\n", " ");
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }
    }
}
