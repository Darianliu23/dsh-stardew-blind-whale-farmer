using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace BlindWhaleFarmer
{
    /// <summary>
    /// 本地 MCP 服务器（Streamable HTTP 传输；工具调用在客户端接受时用 SSE 回复并定时发心跳，其余用 JSON）。
    /// 让 WorkBuddy、Claude Code、Cursor 等 MCP 客户端直接调用和内置 AI 相同的工具来玩游戏，
    /// 思考由客户端完成，消耗的是客户端自己的额度。只监听 127.0.0.1。
    /// </summary>
    internal sealed class McpServer : IDisposable
    {
        private static readonly string[] SupportedVersions = { "2025-06-18", "2025-03-26", "2024-11-05" };

        internal const int MaxInstructionsBytes = 32768;
        internal const int InstructionsHeaderReserveBytes = 256;
        internal const string GuideOmittedNotice = "\n\n## 攻略\n（自定义攻略过长，已超出 MCP 连接说明 32768 字节上限，此处省略；请先调用 get_guide 读取完整攻略）";

        internal static (string text, bool truncated, int originalBytes) BuildSafeInstructions(string rules, string guide, string mcpNotes)
        {
            string r = rules ?? "";
            string m = mcpNotes ?? "";
            string full = (string.IsNullOrWhiteSpace(guide) ? r : r + "\n\n" + guide) + m;
            int origBytes = Encoding.UTF8.GetByteCount(full);
            int budget = MaxInstructionsBytes - InstructionsHeaderReserveBytes;
            if (origBytes <= budget)
                return (full, false, origBytes);

            string fallback = r + GuideOmittedNotice + m;
            if (Encoding.UTF8.GetByteCount(fallback) <= budget)
                return (fallback, true, origBytes);

            // 极端情况下连不含攻略的文本也超限：按 UTF-8 字节安全截断（不拆代理对）
            int hi = fallback.Length, lo = 0;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                int cut = mid > 0 && char.IsHighSurrogate(fallback[mid - 1]) ? mid - 1 : mid;
                if (Encoding.UTF8.GetByteCount(fallback.AsSpan(0, cut)) <= budget)
                    lo = mid;
                else
                    hi = mid - 1;
            }
            int finalCut = lo > 0 && char.IsHighSurrogate(fallback[lo - 1]) ? lo - 1 : lo;
            return (fallback.Substring(0, finalCut), true, origBytes);
        }

        internal static (string text, bool truncated, int originalBytes) BuildSafeInstructions() =>
            BuildSafeInstructions(Agent.Rules, Guide.Text, McpNotes);

        private static string Instructions => BuildSafeInstructions().text;

        /// <summary>只读取信息、不在游戏里执行动作的工具：不走 Tools、不记 transcript、结果不算“失败”。</summary>
        private static readonly HashSet<string> InfoTools = new() { "get_state", "get_guide" };

        /// <summary>只有 MCP 有的控制工具（无人值守用）：开关内置 AI、列出存档、在标题画面读档。内置 AI 自己用不着。</summary>
        private static readonly HashSet<string> ControlTools = new() { "toggle_ai", "list_saves", "load_save" };

        private const string McpNotes = @"

## 通过 MCP 玩的额外说明
- 你看不到游戏，每次行动前先调用 get_state 读取当前状态（时间、界面、背包、地图、附近物体等），根据它决定下一步。
- get_state 默认返回紧凑版：基本状态里常驻“世界进度”、“今日可做”（今天过时就没的事，同一项当天首次给全文、之后留索引，内容变了会再给一次，可随时传 section=今日可做 看全文）以及当前生效的“临时增益/状态”（食物/饮料/负面效果与疲惫，不计入技能等级，无则略）；穿戴、箱子、农场机器详单、出口坐标、其他地点村民去向、非即将到期任务的“怎么做”默认只给摘要，珍奇乌鸦缺哪几号在 section=背包 里，按需传 section（穿戴/箱子/machines/出口/人物/任务/背包/今日可做/notes）或用 list_chests、list_machines、gift_info 查，传 full=true 看全部。
- 不确定该怎么玩时调用 get_guide 读攻略（游戏常识和第一年路线）。如果上面已经有“游戏常识”一节，就不用再读。
- 攻略还有专题（钓鱼、采矿、节日等），get_guide 传 topic 读：去钓鱼前看看哪片水域有值钱的鱼，下矿前看看要带什么，节日当天看看怎么参加。
- get_state 最前面的【你的长期笔记】是之前（可能是别的会话）用 update_notes 写下的目标和计划：接着它玩，计划有变化就用 update_notes 更新，换会话也不会丢。
- 一个工具执行完会返回结果文字；动作执行期间游戏时间照常流逝，单人时你思考游戏时间会冻结，联机时时间不冻结。
- 长动作（fish、water_crops、wait 等）可能要几十秒到几分钟，fish 一次建议 casts 不超过 5。
- “内置 AI”是模组自带的另一个 AI：玩家在游戏里按 F8 启动，它会自己接管游戏，花的是玩家自己的 API 额度。你就是在玩游戏的 AI，不需要、也不要去启动它。它和你不能同时操作：它运行时你只能查信息（get_state、get_guide、gift_info、bundle_info、list_chests、list_machines、map_info、museum_info、storage_info），其他工具会返回“内置 AI 正在运行”。玩家让你来玩时，用 toggle_ai 传 on=false 停掉它，或请玩家按 F8。
- get_state 说游戏还在标题画面时，先用 list_saves 看存档（标出 AI 的存档），再用 load_save 读档（不传参数优先读 AI 的存档）。
- 玩家让你玩一段时间（“玩半小时”“玩 4 个游戏日”）时，先用 play_for 记下（现实时间传 minutes，游戏日传 days），然后一件事做完直接接着做下一件、一天做完就 sleep 醒来接着玩，玩够之前不要停下来汇报或问玩家下一步；每个动作结果后面会写还剩多少。";

        private readonly ModEntry mod;
        private readonly HttpListener listener = new();
        private CancellationTokenSource cts;

        /// <summary>最近一次 MCP 请求的时间（UTC ticks），用于判断客户端是否在“玩”。</summary>
        private long lastActivityTicks;

        public int Port { get; }

        public McpServer(ModEntry mod, int port)
        {
            this.mod = mod;
            Port = port;
        }

        public bool EverActive => Interlocked.Read(ref lastActivityTicks) > 0;

        public DateTime LastActivityUtc
        {
            get
            {
                long ticks = Interlocked.Read(ref lastActivityTicks);
                return ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue;
            }
        }

        public bool IsActive(int idleSeconds)
        {
            long last = Interlocked.Read(ref lastActivityTicks);
            return last > 0 && DateTime.UtcNow.Ticks - last < TimeSpan.FromSeconds(Math.Max(10, idleSeconds)).Ticks;
        }

        public void Start()
        {
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();
            cts = new CancellationTokenSource();
            Task.Run(() => AcceptLoop(cts.Token));
        }

        public void Dispose()
        {
            cts?.Cancel();
            try
            {
                listener.Close();
            }
            catch
            {
                // 进程退出时可能已经关了
            }
        }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    if (ct.IsCancellationRequested || !listener.IsListening)
                        return;
                    continue;
                }
                // 每个请求单独处理：工具调用可能要几分钟，不能挡住 ping 等请求
                _ = Task.Run(() => Handle(ctx));
            }
        }

        private async Task Handle(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                // 防 DNS rebinding：浏览器发来的请求会带 Origin，只接受本机来源
                string origin = req.Headers["Origin"];
                if (!string.IsNullOrEmpty(origin) && !IsLocalOrigin(origin))
                {
                    await Write(resp, 403, null);
                    return;
                }
                if (req.Url?.AbsolutePath.TrimEnd('/') == "/settings")
                {
                    await HandleSettings(req, resp);
                    return;
                }
                if (req.Url?.AbsolutePath.TrimEnd('/') == "/thought")
                {
                    await HandleThought(req, resp);
                    return;
                }
                if (req.Url?.AbsolutePath.TrimEnd('/') == "/coop")
                {
                    await HandleCoop(req, resp);
                    return;
                }
                if (req.Url?.AbsolutePath.TrimEnd('/') != "/mcp")
                {
                    await Write(resp, 404, null);
                    return;
                }
                if (req.HttpMethod == "GET" || req.HttpMethod == "DELETE")
                {
                    // 不提供服务器主动推送的 SSE 流，也没有需要删除的会话
                    resp.AddHeader("Allow", "POST");
                    await Write(resp, 405, null);
                    return;
                }
                if (req.HttpMethod != "POST")
                {
                    await Write(resp, 405, null);
                    return;
                }

                string body;
                using (var rd = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = await rd.ReadToEndAsync();
                Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);

                JsonNode parsed;
                try
                {
                    parsed = JsonNode.Parse(body);
                }
                catch
                {
                    await Write(resp, 400, Error(null, -32700, "Parse error"));
                    return;
                }

                if (parsed is JsonArray batch)
                {
                    var results = new JsonArray();
                    foreach (var msg in batch)
                    {
                        var r = await Dispatch(msg as JsonObject);
                        if (r != null)
                            results.Add(r);
                    }
                    await Write(resp, results.Count > 0 ? 200 : 202, results.Count > 0 ? results : null);
                }
                else if (parsed is JsonObject call && call["method"]?.GetValue<string>() == "tools/call"
                         && (req.Headers["Accept"] ?? "").Contains("text/event-stream"))
                {
                    streamedCall.Value = true;
                    await WriteStreamed(resp, call);
                }
                else
                {
                    var deliveryAcks = new ConcurrentBag<Action>();
                    MainThread.CallerDeliveryRegistrar.Value = ack => { if (ack != null) deliveryAcks.Add(ack); };
                    try
                    {
                        var r = await Dispatch(parsed as JsonObject);
                        await Write(resp, r != null ? 200 : 202, r);
                        foreach (var ack in deliveryAcks)
                            ack();
                    }
                    finally
                    {
                        MainThread.CallerDeliveryRegistrar.Value = null;
                    }
                }
                // 工具调用结束时也算一次活动，避免长动作后立刻判定为空闲
                Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);
            }
            catch (Exception ex)
            {
                // 这里绝不能再抛异常，否则响应发不出去，客户端会一直等到超时
                try
                {
                    mod.Monitor?.Log("MCP 请求处理出错：" + ex, LogLevel.Warn);
                }
                catch
                {
                    // 忽略日志失败
                }
                try
                {
                    await Write(resp, 500, Error(null, -32603, ex.Message));
                }
                catch
                {
                    // 连接可能已经断了
                }
            }
        }

        private static bool IsLocalOrigin(string origin)
        {
            return Uri.TryCreate(origin, UriKind.Absolute, out var u)
                && (u.Host == "localhost" || u.Host == "127.0.0.1" || u.Host == "[::1]" || u.Host == "::1");
        }

        /// <summary>处理一条 JSON-RPC 消息；通知（没有 id）返回 null。</summary>
        internal async Task<JsonNode> Dispatch(JsonObject msg)
        {
            if (msg == null)
                return Error(null, -32600, "Invalid Request");
            string method = msg["method"]?.GetValue<string>();
            var id = msg["id"]?.DeepCloneValue();
            if (id == null)
                return null; // notifications/initialized 等通知，或客户端发来的响应
            var p = msg["params"] as JsonObject;

            switch (method)
            {
                case "initialize":
                {
                    // 新连接（可能是新会话）：状态里省略过的段落下次全部重给
                    mod.Observer?.ResetSeen();
                    string want = p?["protocolVersion"]?.GetValue<string>();
                    string version = Array.IndexOf(SupportedVersions, want) >= 0 ? want : SupportedVersions[0];
                    var (instr, instrTruncated, instrOrigBytes) = BuildSafeInstructions(Agent.Rules, Guide.Text, McpNotes);
                    if (instrTruncated)
                        mod.Monitor?.Log($"MCP instructions 原始大小 {instrOrigBytes} 字节超过安全上限 {MaxInstructionsBytes - InstructionsHeaderReserveBytes}（总限 {MaxInstructionsBytes}），已自动省略攻略并提示 AI 用 get_guide 读取（请精简自定义攻略）", LogLevel.Warn);
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = version,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "dsh-stardew-blind-whale-farmer", ["title"] = "大肥鱼种白饭 Blind Whale Farmer（星露谷）", ["version"] = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" },
                        ["instructions"] = instr
                    });
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = ToolList() });
                case "tools/call":
                {
                    string name = p?["name"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(name))
                        return Error(id, -32602, "缺少工具名");
                    if (!InfoTools.Contains(name) && !ControlTools.Contains(name) && !mod.Tools.IsKnown(name))
                        return Error(id, -32602, $"没有叫 {name} 的工具");
                    string text = await CallTool(name, p["arguments"] as JsonObject);
                    bool isError = !text.StartsWith("成功") && !InfoTools.Contains(name);
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
                        ["isError"] = isError
                    });
                }
                default:
                    return Error(id, -32601, "Method not found: " + method);
            }
        }

        /// <summary>
        /// section 能写的名字 → 段落标题里的关键词。中文写标题本身或常见说法都行（背包/物品栏、箱子/储物、地图/文字地图……），
        /// 英文不分大小写，单复数都认。
        /// </summary>
        private static readonly Dictionary<string, string> SectionAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["basic"] = "基本状态", ["status"] = "基本状态", ["state"] = "基本状态", ["基本"] = "基本状态", ["状态"] = "基本状态",
            ["buff"] = "基本状态", ["buffs"] = "基本状态", ["debuff"] = "基本状态", ["debuffs"] = "基本状态", ["增益"] = "基本状态",
            ["menu"] = "当前界面", ["ui"] = "当前界面", ["dialog"] = "当前界面", ["dialogue"] = "当前界面", ["界面"] = "当前界面", ["对话"] = "当前界面",
            ["location"] = "位置", ["position"] = "位置", ["where"] = "位置", ["地点"] = "位置",
            ["inventory"] = "背包", ["bag"] = "背包", ["backpack"] = "背包", ["items"] = "背包", ["物品"] = "背包", ["物品栏"] = "背包", ["包"] = "背包",
            ["equipment"] = "穿戴", ["gear"] = "穿戴", ["equip"] = "穿戴", ["装备"] = "穿戴",
            ["chests"] = "箱子", ["chest"] = "箱子", ["storage"] = "箱子", ["储物"] = "箱子", ["储物箱"] = "箱子",
            ["machines"] = "农场机器", ["machine"] = "农场机器", ["机器"] = "农场机器", ["农场机器"] = "农场机器",
            ["exits"] = "出口", ["exit"] = "出口", ["doors"] = "出口", ["本地出口"] = "出口",
            ["people"] = "人物", ["npc"] = "人物", ["npcs"] = "人物", ["characters"] = "人物", ["村民"] = "人物",
            ["animals"] = "动物", ["animal"] = "动物", ["动物"] = "动物", ["牲畜"] = "动物", ["畜牧"] = "动物",
            ["crops"] = "作物", ["crop"] = "作物", ["farm"] = "作物", ["fields"] = "作物", ["农田"] = "作物", ["庄稼"] = "作物",
            ["objects"] = "附近物体", ["object"] = "附近物体", ["nearby"] = "附近物体", ["附近"] = "附近物体", ["物体"] = "附近物体",
            ["map"] = "地图", ["文字地图"] = "地图",
            ["quests"] = "任务", ["quest"] = "任务", ["tasks"] = "任务", ["委托"] = "任务",
            ["notes"] = "笔记", ["note"] = "笔记", ["笔记"] = "笔记", ["长期笔记"] = "笔记",
            ["today"] = "今日可做", ["todo"] = "今日可做", ["hints"] = "今日可做", ["hint"] = "今日可做", ["提示"] = "今日可做", ["可做"] = "今日可做", ["今日可做"] = "今日可做",
        };

        private static List<string> SplitSectionTokens(string section) =>
            section.Split(new[] { ',', '，', '、', ' ', ';', '；', '/', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.Trim('"', '\'', '“', '”', '【', '】', '[', ']', '#', ' '))
                .Where(s => s.Length > 0)
                .ToList();

        /// <summary>根据 section 参数生成“会保留哪些段落”的判断函数，供 Observer.Build 只给真正输出的段落记 Once。</summary>
        internal static Func<string, bool> BuildSectionFilter(string section)
        {
            if (string.IsNullOrWhiteSpace(section))
                return null;
            var want = SplitSectionTokens(section)
                .Select(s => SectionAliases.TryGetValue(s, out var zh) ? zh : s)
                .ToList();
            want.Add("基本状态");
            want.Add("当前界面");
            want.Add("最近的提示");
            return head => want.Any(w => head.Contains(w, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>仅匹配调用方显式点名的 section（不含默认附带的基本状态/当前界面/最近的提示），被点名的段不走 Once 折叠。</summary>
        internal static Func<string, bool> BuildExplicitSectionFilter(string section)
        {
            if (string.IsNullOrWhiteSpace(section))
                return null;
            var want = SplitSectionTokens(section)
                .Select(s => SectionAliases.TryGetValue(s, out var zh) ? zh : s)
                .ToList();
            if (want.Count == 0)
                return null;
            return head => want.Any(w => head.Contains(w, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>get_state 只留要看的几段（按“## 标题”切）。基本状态、当前界面和最近的提示台词总留着；第一个标题前的内容也留着。</summary>
        internal static string FilterSections(string text, string section) => FilterSectionsWithNotes(text, section, null);

        /// <summary>
        /// 按“## 标题”过滤状态段落。notesContent 独立传入而不拼进待切原文，避免笔记正文里的 Markdown “## ”标题
        /// 把 section=notes 截断或串进其他 section。
        /// </summary>
        internal static string FilterSectionsWithNotes(string text, string section, string notesContent)
        {
            var asked = SplitSectionTokens(section);
            var want = asked.Select(s => SectionAliases.TryGetValue(s, out var zh) ? zh : s).ToList();
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            want.Add("基本状态");
            want.Add("当前界面");
            want.Add("最近的提示");
            var parts = System.Text.RegularExpressions.Regex.Split(text ?? "", @"(?=^## )", System.Text.RegularExpressions.RegexOptions.Multiline);
            var kept = new List<string>();
            var names = new List<string>();
            bool notesAdded = false;
            if (notesContent != null)
            {
                names.Add("长期笔记");
                var noteHits = want.Where(w => "长期笔记".Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (noteHits.Count > 0)
                {
                    matched.UnionWith(noteHits);
                    notesAdded = true;
                }
            }
            bool insertedNotes = false;
            foreach (var p in parts)
            {
                if (!p.StartsWith("## "))
                {
                    if (p.Trim().Length > 0)
                        kept.Add(p);
                    continue;
                }
                if (notesAdded && !insertedNotes)
                {
                    kept.Add("## 长期笔记\n" + notesContent.TrimEnd() + "\n\n");
                    insertedNotes = true;
                }
                string title = p.Substring(3, Math.Max(0, p.IndexOf((char)10) - 3)).Trim();
                names.Add(title);
                // 只比标题括号前的部分（“穿戴（背包里有更好的鞋子…）”不算背包）
                string head = title.Split('（', '(')[0];
                var hits = want.Where(w => head.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count > 0)
                {
                    kept.Add(p);
                    matched.UnionWith(hits);
                }
            }
            if (notesAdded && !insertedNotes)
                kept.Add("## 长期笔记\n" + notesContent.TrimEnd() + "\n\n");
            // 写错的名字说一声，别让它以为那一段是空的
            var unknown = asked.Where(s => !matched.Contains(SectionAliases.TryGetValue(s, out var zh) ? zh : s)).ToList();
            string res = string.Join("", kept).TrimEnd();
            string all = string.Join("、", names.Select(n => n.Split('（', '(')[0]).Distinct());
            return res + Environment.NewLine + Environment.NewLine
                + (unknown.Count > 0 ? $"（section 里的 {string.Join("、", unknown)} 没有对应的段落，没给。" : "（")
                + $"只给了 section={section} 这几段；全部段落：{all}，中英文都能写，比如 背包/inventory、箱子/chests、任务/quests）";
        }

        private JsonArray ToolList()
        {
            var list = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "get_state",
                    ["description"] = "读取当前游戏状态（默认紧凑版：含世界进度、今日可做、当前临时增益/负面状态（不计入技能等级，无则略）、界面、位置、背包、地图、附近物体及各段摘要；详单传 section 或 full=true）。"
                        + "每次决定行动前先调用。今日可做的长提示同一项当天首次给全文、之后只留索引；穿戴、箱子、农场机器详单、本地出口坐标、其他地点村民去向及非即将到期任务的怎么做默认省略详单，按需传 section 或用 list_chests/list_machines/gift_info 查，要全部重看传 full=true。",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["full"] = new JsonObject { ["type"] = "boolean", ["description"] = "true 时返回完整版（所有段落详单、全部提示和完整笔记；换了会话或需要全量状态时用）" },
                            ["section"] = new JsonObject { ["type"] = "string", ["description"] = "按需查看某几段详单，逗号分隔：基本状态、今日可做、当前界面、位置、背包、穿戴、箱子、农场机器、出口、人物、作物、附近物体、地图、任务、笔记（也认英文 basic/today/menu/location/inventory/equipment/chests/machines/exits/people/crops/objects/map/quests/notes）。基本状态和当前界面总会带上。不传就是默认紧凑版" }
                        }
                    }
                },
                new JsonObject
                {
                    ["name"] = "get_guide",
                    ["description"] = "读取攻略。不传 topic 读主攻略（游戏常识、装备、第一年路线）；传专题名读专题"
                                      + (Guide.Topics.Count > 0 ? $"（{string.Join("、", Guide.Topics)}）" : "")
                                      + "，比如去钓鱼前读“钓鱼”看哪里有什么鱼，下矿前读“采矿”，节日当天读“节日”。不花游戏时间。",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["topic"] = new JsonObject { ["type"] = "string", ["description"] = "专题名，不传读主攻略" }
                        }
                    }
                },
                new JsonObject
                {
                    ["name"] = "toggle_ai",
                    ["description"] = "停止游戏里的内置 AI（模组自带的另一个 AI，玩家按 F8 启动，会接管游戏并花玩家自己的 API 额度）。它在运行、挡住你的动作时，传 on=false 停掉它（剧情里 F8 没反应也能用）。不传参数只查看它是否在运行。你自己就在玩游戏，不要启动它：on=true 默认会被拒绝。",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["on"] = new JsonObject { ["type"] = "boolean", ["description"] = "false 停止；不传只查看状态；true 启动（默认不允许）" }
                        }
                    }
                },
                new JsonObject
                {
                    ["name"] = "list_saves",
                    ["description"] = "列出全部星露谷存档，标出 AI 玩过的存档和最近一次 AI 玩的存档。标题画面和进游戏后都能用。",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    }
                },
                new JsonObject
                {
                    ["name"] = "load_save",
                    ["description"] = "在标题画面读档。不传 save 优先读 AI 存档；传 host=true 以联机主机开档（不传按 HostCoopByDefault）。读档要十几秒，之后用 get_state 确认。",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["save"] = new JsonObject { ["type"] = "string", ["description"] = "存档名（农夫名或文件夹名），不传优先读 AI 存档" },
                            ["host"] = new JsonObject { ["type"] = "boolean", ["description"] = "true=联机主机开档，false=单人；不传按 HostCoopByDefault" }
                        }
                    }
                }
            };
            // Schema 是共用对象，复制一份再取用（JsonNode 只能有一个父节点）
            var schema = (JsonArray)JsonNode.Parse(mod.Tools.Schema.ToJsonString());
            foreach (var t in schema)
            {
                var fn = t["function"];
                string toolName = fn["name"].GetValue<string>();
                if (InfoTools.Contains(toolName) || ControlTools.Contains(toolName))
                    continue;
                list.Add(new JsonObject
                {
                    ["name"] = toolName,
                    ["description"] = fn["description"].GetValue<string>(),
                    ["inputSchema"] = JsonNode.Parse(fn["parameters"].ToJsonString())
                });
            }
            return list;
        }

        /// <summary>解析 get_state 的 section / full 参数（MCP 和内置 AI 共用）。</summary>
        internal static (bool ok, string error, string section, bool full) ParseGetStateArgs(JsonObject args)
        {
            Tools.ApplyInfoAliases("get_state", args);
            if (args?["full"] is JsonNode fullArg && Tools.ParseBool(fullArg) == null)
                return (false, $"失败：get_state 的参数 full 要 true/false，你给的是 {Tools.ShowValue(fullArg)}。要看全部段落传 true，平常不传", null, false);
            string section = args?["section"] switch
            {
                JsonValue sv when sv.TryGetValue(out string ss) && !string.IsNullOrWhiteSpace(ss) => ss,
                JsonArray sa when sa.Count > 0 => string.Join(",", sa.Select(e => e is JsonValue ev && ev.TryGetValue(out string es) ? es : e?.ToJsonString())),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(section) || SplitSectionTokens(section).Count == 0)
                section = null;
            bool full = IsTrue(args?["full"]);
            return (true, null, section, full);
        }

        private async Task<string> CallTool(string name, JsonObject args)
        {
            // 必须在检查玩家接管状态之前取版本，后续异步准备期间也可能按下 F7。
            int version = mod.MainThread.ActionVersion;
            if (ControlTools.Contains(name))
            {
                bool playerInControl = mod.PlayerInControl;
                string done;
                try
                {
                    done = await mod.MainThread.Invoke(() => name switch
                    {
                        "toggle_ai" when IsTrue(args?["on"]) && (playerInControl || version != mod.MainThread.ActionVersion)
                            => "失败：玩家已接管或控制权已变更，不能启动内置 AI",
                        "toggle_ai" => ToggleAi(args?["on"]),
                        "list_saves" => ListSaves(),
                        _ => LoadSave(args?["save"]?.ToString(), args?["host"])
                    }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    done = $"错误：{ex.GetType().Name}: {ex.Message}";
                }
                mod.WriteTranscript($"[{mod.CurrentStamp}] [MCP] {name}({Shorten(args?.ToJsonString() ?? "{}", 200)}) → {Shorten(done, 400)}");
                return done;
            }
            if (mod.Agent.Running && !InfoTools.Contains(name))
            {
                // 只查信息的工具不打断内置 AI，直接放行
                if (Tools.ReadOnlyTools.Contains(name))
                    return await mod.MainThread.Invoke(() => mod.Tools.Peek(name, args?.ToJsonString())).ConfigureAwait(false);
                return "失败：游戏里的内置 AI 正在运行，它运行时只能用 get_state、get_guide、gift_info、bundle_info、list_chests、list_machines、map_info、museum_info、storage_info。"
                       + "要自己操作就先用 toggle_ai 传 on=false 停掉它（或在游戏里按 " + mod.Config.ToggleKey + "）";
            }
            if (mod.PlayerInControl && !InfoTools.Contains(name) && name is not ("update_notes" or "reserve_items" or "play_for"))
                return $"失败：玩家按 {mod.Config.TakeOverKey} 接管了游戏，现在由玩家自己操作，你的动作都会被拒绝。"
                       + $"不要再尝试游戏动作：停下来向玩家汇报刚才在做什么、遇到了什么问题，等玩家在游戏里再按 {mod.Config.TakeOverKey} 交还、并告诉你继续";

            string argText = args?.ToJsonString() ?? "{}";
            string result;
            try
            {
                if (name == "get_state")
                {
                    var parsed = ParseGetStateArgs(args);
                    if (!parsed.ok)
                        return parsed.error;
                    string section = parsed.section;
                    bool full = parsed.full;
                    bool compact = !full && section == null;
                    var sectionFilter = BuildSectionFilter(section);
                    var explicitSectionFilter = BuildExplicitSectionFilter(section);
                    var (worldReady, builtText) = await mod.MainThread.Invoke(() =>
                    {
                        if (!Context.IsWorldReady)
                            return (false, mod.Coop?.TitleNote() ?? "游戏还没有进入存档（在标题画面或正在加载）。请玩家先读取存档。");
                        if (GameActions.IsClientDisconnected())
                            return (false, "【联机已断开】" + GameActions.ClientDisconnectedMessage);
                        mod.Agent?.SyncNotesMilestones();
                        return (true, mod.Observer.Build(full, includeRecentScreen: true, record: true, sectionFilter: sectionFilter, compact: compact, forceFullSection: explicitSectionFilter));
                    }).ConfigureAwait(false);
                    result = builtText;
                    if (section != null && worldReady)
                    {
                        string notesContent = Agent.FormatNotesForState(mod.Agent?.Notes, fullNotes: true, includeSectionHint: true);
                        result = FilterSectionsWithNotes(result, section, notesContent);
                    }
                    // 本次游玩进度和玩家的额外要求放最前面（它们可以在 DSH 设置里随时改，不在连接时的说明里）
                    var head = new List<string>();
                    if (mod.PlayerInControl)
                        head.Add($"【玩家接管中】玩家按 {mod.Config.TakeOverKey} 接管了游戏，你的游戏动作都会被拒绝。停下来向玩家汇报，等玩家交还");
                    if (mod.Session?.Status() is string session)
                        head.Add("【" + session + "】");
                    if (section == null && !string.IsNullOrWhiteSpace(mod.Config.ExtraInstructions))
                        head.Add("【玩家的额外要求】" + mod.Config.ExtraInstructions.Trim());
                    if (worldReady && GameActions.TakeExpiredReserveNote() is string expired)
                        head.Add("【留着的东西到日子了】" + expired);
                    if (section == null && worldReady && GameActions.ReservedSummary() is string keep)
                        head.Add("【玩家要留着的东西】" + keep);
                    // 笔记按存档保存（模组 data 文件夹），内置 AI 每步都能看到；MCP 客户端换了会话也要能接着上次的计划玩
                    if (section == null && worldReady)
                    {
                        head.Add("【你的长期笔记】" + Agent.FormatNotesForState(mod.Agent?.Notes, fullNotes: full, includeSectionHint: true));
                        if (mod.Agent != null && !mod.Agent.Running && mod.Agent.NotesReminder.TakeReminder() is string notesReminder)
                            head.Add(notesReminder);
                    }
                    if (mod.MainThread.TakeLateResult() is string late)
                        head.Insert(0, "【上一个动作的结果】" + late);
                    if (mod.MainThread.RunningSummary() is string running)
                        head.Insert(0, "【正在执行】" + running + "（做完前别的动作会被拒绝；做完的结果会出现在 get_state 最前面）");
                    if (head.Count > 0)
                        result = string.Join("\n", head) + "\n\n" + result;
                }
                else if (name == "get_guide")
                {
                    string topic = args?["topic"]?.GetValue<string>();
                    string text = Guide.Get(topic);
                    string list = Guide.Topics.Count > 0 ? $"可读的专题：{string.Join("、", Guide.Topics)}" : "";
                    result = text != null
                        ? text + (string.IsNullOrWhiteSpace(topic) && list != "" ? "\n\n" + list + "（get_guide 传 topic）" : "")
                        : string.IsNullOrWhiteSpace(topic)
                            ? "没有加载攻略文件（模组目录 guide/ 下的 .md，config.json 的 GuideFile 指定），按基本操作规则玩即可"
                            : $"没有叫“{topic}”的专题。{list}";
                }
                else
                {
                    if (!Tools.ReadOnlyTools.Contains(name))
                        mod.NoteAiPlayedCurrentSave();
                    mod.Hud.SetAction($"[MCP] {name} {argText}");
                    var exec = mod.Tools.ExecuteForVersion(name, argText, version);
                    // 不走 SSE 的客户端常见 60 秒就超时，超时后动作在游戏里接着跑、结果却丢了：
                    // 快到时先回一句“还在执行”和进度，做完的结果存起来，下次 get_state 放在最前面
                    if (!streamedCall.Value && await Task.WhenAny(exec, Task.Delay(EarlyReplyMs)).ConfigureAwait(false) != exec)
                    {
                        string toolName = name;
                        _ = exec.ContinueWith(t => mod.MainThread.StoreLateResult(toolName,
                            t.Status == TaskStatus.RanToCompletion ? t.Result : "出错：" + t.Exception?.GetBaseException().Message));
                        string running = mod.MainThread.RunningSummary();
                        result = $"成功：{name} 还在游戏里执行，先回你一句免得调用超时（{running ?? "快做完了"}）。"
                            + "它做完后的结果会出现在下一次 get_state 的最前面【上一个动作的结果】里。现在用 get_state 看进度；"
                            + "它结束前别的动作会被拒绝（改主意了用 cancel_action 让它停下）";
                    }
                    else
                        result = await exec.ConfigureAwait(false);
                    mod.Hud.SetAction($"[MCP] {name} → {Shorten(result, 80)}");
                }
            }
            catch (Exception ex)
            {
                result = $"错误：{ex.GetType().Name}: {ex.Message}";
            }
            if (!InfoTools.Contains(name))
                mod.WriteTranscript($"[{mod.CurrentStamp}] [MCP] {name}({Shorten(argText, 200)}) → {Shorten(result, 400)}");
            return result;
        }

        /// <summary>toggle_ai：和按 F8 一样，但不走按键（剧情、对话框开着时按键会被游戏吃掉）。在主线程上调用。</summary>
        private string ToggleAi(JsonNode on)
        {
            if (!Context.IsWorldReady)
                return "失败：游戏还没有进入存档，先用 load_save 读档";
            // 不传参数只报状态：以前是“切换”，模型随手调一次就会把内置 AI 打开
            if (on is not JsonValue v)
                return mod.Agent.Running
                    ? "成功：内置 AI 正在运行（它在玩游戏，你的动作会被拒绝）。要自己操作就传 on=false 停掉它"
                    : "成功：内置 AI 停着，你可以正常操作。不需要启动它";
            if (Tools.ParseBool(v) is not bool want)
                return $"失败：on 要 true/false，你给的是 {Tools.ShowValue(v)}。停掉内置 AI 传 false，只看状态就别传 on";
            if (want == mod.Agent.Running)
                return $"成功：内置 AI 本来就{(want ? "在运行" : "停着")}";
            // 内置 AI 会接管游戏、花玩家自己的 API 额度：MCP 默认只能停，启动要玩家自己按键或在配置里放行
            if (want && !mod.Config.McpCanStartAi)
                return $"失败：不能通过 MCP 启动内置 AI。它是另一个会接管游戏、消耗玩家 API 额度的 AI，你自己就在玩游戏，不需要它。"
                       + $"玩家想用它就在游戏里按 {mod.Config.ToggleKey}（要让 MCP 也能启动，把 config.json 的 McpCanStartAi 改成 true）";
            if (!want)
            {
                mod.Agent.Stop("MCP 的 toggle_ai");
                return "成功：内置 AI 已停止，现在可以通过 MCP 操作";
            }
            mod.Agent.Start();
            return mod.Agent.Running
                ? "成功：内置 AI 已启动。它运行时 MCP 只能查信息"
                : "失败：内置 AI 没启动起来（多半是没有配置 API Key：Mods/BlindWhaleFarmer/config.json 的 ApiKey）";
        }

        internal readonly record struct SaveEntry(string Slot, DateTime Played);

        /// <summary>扫描游戏存档目录，按最后修改时间倒序返回。</summary>
        private static List<SaveEntry> ScanSaves()
        {
            var saves = new List<SaveEntry>();
            if (Directory.Exists(Constants.SavesPath))
                foreach (string dir in Directory.GetDirectories(Constants.SavesPath))
                {
                    string slot = Path.GetFileName(dir);
                    string file = Path.Combine(dir, slot);
                    if (File.Exists(file))
                        saves.Add(new SaveEntry(slot, File.GetLastWriteTime(file)));
                }
            saves.Sort((a, b) => b.Played.CompareTo(a.Played));
            return saves;
        }

        /// <summary>格式化存档列表，标出 AI 玩过的存档、最近一次 AI 玩的存档与当前已加载存档。纯逻辑，便于单测。</summary>
        internal static string FormatSaveList(IReadOnlyList<SaveEntry> saves, string lastAiSave, IReadOnlyCollection<string> aiSaves, string currentSlot = null)
        {
            var aiSet = new HashSet<string>(aiSaves ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(lastAiSave))
                aiSet.Add(lastAiSave);
            return string.Join("、", saves.Select(s =>
            {
                var tags = new List<string>();
                if (!string.IsNullOrWhiteSpace(currentSlot) && s.Slot.Equals(currentSlot, StringComparison.OrdinalIgnoreCase))
                    tags.Add("当前");
                if (!string.IsNullOrWhiteSpace(lastAiSave) && s.Slot.Equals(lastAiSave, StringComparison.OrdinalIgnoreCase))
                    tags.Add("AI 的存档·最近游玩");
                else if (aiSet.Contains(s.Slot))
                    tags.Add("AI 的存档");
                string tag = tags.Count > 0 ? $"【{string.Join("，", tags)}】" : "";
                return $"{s.Slot}{tag}（{s.Played:MM-dd HH:mm}）";
            }));
        }

        /// <summary>
        /// 按规则选出要读的存档：明确传 want 时严格按名字匹配（不改变原有行为）；不传 want 时优先读 AI 最近游玩的存档，
        /// 其次读最近玩过的 AI 存档，都没有记录才回退到最近玩的存档。纯逻辑，便于单测。
        /// </summary>
        internal static (SaveEntry? Pick, string Reason, bool IsAiSave, string Error) SelectSaveSlot(
            IReadOnlyList<SaveEntry> saves, string want, string lastAiSave, IReadOnlyCollection<string> aiSaves)
        {
            if (saves == null || saves.Count == 0)
                return (null, null, false, "失败：没有找到任何存档，请玩家先在游戏里新建一个");

            var aiSet = new HashSet<string>(aiSaves ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(lastAiSave))
                aiSet.Add(lastAiSave);

            if (!string.IsNullOrWhiteSpace(want))
            {
                string trimmed = want.Trim();
                int idx = -1;
                for (int i = 0; i < saves.Count; i++)
                {
                    if (saves[i].Slot.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx < 0)
                    return (null, null, false, $"失败：没有名字里带“{want}”的存档。现有存档：{FormatSaveList(saves, lastAiSave, aiSet)}");
                var chosen = saves[idx];
                return (chosen, "指定存档", aiSet.Contains(chosen.Slot), null);
            }

            if (!string.IsNullOrWhiteSpace(lastAiSave))
            {
                for (int i = 0; i < saves.Count; i++)
                {
                    if (saves[i].Slot.Equals(lastAiSave, StringComparison.OrdinalIgnoreCase))
                        return (saves[i], "AI 最近游玩的存档", true, null);
                }
            }
            for (int i = 0; i < saves.Count; i++)
            {
                if (aiSet.Contains(saves[i].Slot))
                    return (saves[i], "AI 的存档", true, null);
            }
            return (saves[0], "尚无 AI 存档记录，已读最近玩的存档", false, null);
        }

        /// <summary>list_saves：列出全部存档并标出 AI 玩过的存档。标题画面和进游戏后都能用。</summary>
        private string ListSaves()
        {
            var saves = ScanSaves();
            if (saves.Count == 0)
                return "成功：没有找到任何存档，请玩家先在游戏里新建一个";
            var reg = mod.ReadAiSaves();
            string cur = Context.IsWorldReady ? Constants.SaveFolderName : null;
            string head = cur != null ? $"当前已在存档 {cur} 中。" : "当前在标题画面。";
            string list = FormatSaveList(saves, reg.LastAiSave, reg.AiSaves, cur);
            return $"成功：{head}共有 {saves.Count} 个存档：{list}。不传 save 调用 load_save 会优先读取 AI 的存档；要读指定存档请传 save 参数";
        }

        /// <summary>纯逻辑：统计存档 XML 文本里的联机小屋数量（&lt;buildingType&gt;Cabin&lt;/buildingType&gt;）。</summary>
        internal static int CountCabinsInSaveXml(string xml)
        {
            if (string.IsNullOrEmpty(xml))
                return 0;
            const string needle = "<buildingType>Cabin</buildingType>";
            int count = 0, idx = 0;
            while ((idx = xml.IndexOf(needle, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++;
                idx += needle.Length;
            }
            return count;
        }

        private static int CountCabinsInSaveSlot(string slot)
        {
            try
            {
                string saveFile = Path.Combine(Constants.SavesPath, slot, slot);
                if (!File.Exists(saveFile))
                    return -1;
                return CountCabinsInSaveXml(File.ReadAllText(saveFile));
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>load_save：在标题画面读档，支持单人（multiplayerMode=0）或联机主机（CoopMenu.HostFileSlot：multiplayerMode=2）。在主线程上调用。</summary>
        private string LoadSave(string want, JsonNode hostArg = null)
        {
            if (Context.IsWorldReady)
                return $"成功：已经在存档里了（{Game1.player.Name} 的{Game1.player.farmName.Value}农场，存档 {Constants.SaveFolderName}），不用读档";
            if (mod.Coop?.TitleNote() is string coopNote)
                return "失败：不用读档。" + coopNote;
            if (Game1.activeClickableMenu is not TitleMenu || Game1.gameMode != Game1.titleScreenGameMode)
                return "失败：现在不在标题画面（游戏正在启动或正在读档），等 10 秒再用 get_state 看看";
            // 标题菜单在 ticksUntilLanguageLoad 从 0 变为 -1 时才应用启动语言。
            if (TitleMenu.ticksUntilLanguageLoad >= 0)
                return "失败：游戏还在启动（正在加载语言设置），等 2 秒再读档，不然进去会是英文界面";
            bool host = mod.Config.HostCoopByDefault;
            if (hostArg != null)
            {
                if (Tools.ParseBool(hostArg) is not bool parsedHost)
                    return $"失败：load_save 的参数 host 要 true/false，你给的是 {Tools.ShowValue(hostArg)}";
                host = parsedHost;
            }
            var saves = ScanSaves();
            var reg = mod.ReadAiSaves();
            var (picked, reason, isAiSave, error) = SelectSaveSlot(saves, want, reg.LastAiSave, reg.AiSaves);
            if (error != null || picked is not SaveEntry pick)
                return error ?? "失败：没有找到可读取的存档";
            string cabinNote = "";
            if (host)
            {
                int cabins = CountCabinsInSaveSlot(pick.Slot);
                if (cabins == 0)
                    cabinNote = "。注意：这个存档里还没有联机小屋，其他玩家暂时进不来，进游戏后先找罗宾建一间小屋（build building=Cabin）";
            }
            Game1.multiplayerMode = (byte)(host ? 2 : 0);
            SaveGame.Load(pick.Slot);
            Game1.exitActiveMenu();
            if (!string.IsNullOrWhiteSpace(want) || isAiSave)
                mod.RecordAiSave(pick.Slot);
            string modeLabel = host ? "以联机主机方式读取存档" : "读取存档";
            return $"成功：正在{modeLabel} {pick.Slot}（{reason}，上次游玩 {pick.Played:MM-dd HH:mm}），要十几秒。等 15 秒后用 get_state 确认进了游戏{cabinNote}";
        }

        private static string Shorten(string s, int n)
        {
            s = (s ?? "").Replace("\r", " ").Replace("\n", " ");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }

        private static JsonObject Result(JsonNode id, JsonNode result) =>
            new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        private static JsonObject Error(JsonNode id, int code, string message) =>
            new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

        /// <summary>这次游戏启动的标识：DSH 插件看到它变了（游戏重开过），就把设置再推一遍。</summary>
        private readonly string instance = Guid.NewGuid().ToString("N");

        /// <summary>DSH 插件上次推来的设置版本号（插件自己算的），用来判断要不要重推。</summary>
        private string lastRevision = "";

        /// <summary>
        /// /settings：给 DSH 的 dsh-stardew-blind-whale-farmer 插件用。GET 返回当前设置和本次游玩进度；POST {revision, settings} 应用设置。
        /// 和 /mcp 一样只监听 127.0.0.1，并拒绝网页来源（Origin 检查在 Handle 里）。
        /// </summary>
        private async Task HandleSettings(HttpListenerRequest req, HttpListenerResponse resp)
        {
            if (req.HttpMethod == "POST")
            {
                string body;
                using (var rd = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = await rd.ReadToEndAsync();
                if (JsonNode.Parse(body) is not JsonObject msg || msg["settings"] is not JsonObject settings)
                {
                    await Write(resp, 400, new JsonObject { ["error"] = "需要 {revision, settings}" });
                    return;
                }
                string log = mod.ApplyRemoteSettings(settings);
                lastRevision = msg["revision"]?.GetValue<string>() ?? "";
                mod.Monitor?.Log(log, LogLevel.Info);
                await Write(resp, 200, SettingsSnapshot(log));
                return;
            }
            if (req.HttpMethod == "GET")
            {
                await Write(resp, 200, SettingsSnapshot(null));
                return;
            }
            resp.AddHeader("Allow", "GET, POST");
            await Write(resp, 405, null);
        }

        /// <summary>单条想法的最大长度（和内置 AI 记日志截断一致，HUD 最多画 4 行）。</summary>
        internal const int MaxThoughtLength = 200;

        /// <summary>把想法整理成单行：过滤控制字符、合并连续空白，超过上限截断并加省略号。</summary>
        internal static string SanitizeThought(string text, int maxLen = MaxThoughtLength)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            var sb = new StringBuilder(Math.Min(text.Length, Math.Max(maxLen, 16) + 8));
            bool prevSpace = true;
            foreach (char c in text)
            {
                if (c == '\r' || c == '\n' || c == '\t' || char.IsWhiteSpace(c))
                {
                    if (!prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                if (char.IsControl(c))
                    continue;
                sb.Append(c);
                prevSpace = false;
            }
            string s = sb.ToString().Trim();
            if (maxLen > 0 && s.Length > maxLen)
                s = maxLen == 1 ? "…" : s.Substring(0, maxLen - 1) + "…";
            return s;
        }

        /// <summary>
        /// /thought：给 DSH 插件实时推送 AI 的想法和说的话，显示在游戏左上角 HUD 的“想法：”一栏（受 ShowHud 控制）。
        /// 只监听 127.0.0.1，并拒绝外部网页来源（Origin 检查在 Handle 里）。
        /// </summary>
        private async Task HandleThought(HttpListenerRequest req, HttpListenerResponse resp)
        {
            if (req.HttpMethod != "POST")
            {
                resp.AddHeader("Allow", "POST");
                await Write(resp, 405, null);
                return;
            }
            string body;
            using (var rd = new StreamReader(req.InputStream, Encoding.UTF8))
                body = await rd.ReadToEndAsync();
            JsonNode parsed;
            try
            {
                parsed = JsonNode.Parse(body);
            }
            catch
            {
                await Write(resp, 400, new JsonObject { ["error"] = "无效的 JSON" });
                return;
            }
            if (parsed is not JsonObject msg || msg["text"] is not JsonValue textVal || !textVal.TryGetValue<string>(out string raw))
            {
                await Write(resp, 400, new JsonObject { ["error"] = "需要 {\"text\": \"...\"}" });
                return;
            }
            string thought = SanitizeThought(raw);
            mod.Hud?.SetThought(thought);
            await Write(resp, 200, new JsonObject { ["ok"] = true, ["thought"] = thought });
        }

        /// <summary>
        /// /coop：一键联机用。GET 返回这个窗口的状态（见 CoopLink.Status）；
        /// POST {action:"player", port} 把这个窗口改成玩家的窗口、换到新端口；POST {action:"join", peerPort, farmhand, newName} 让 AI 的窗口去加入。
        /// 只监听 127.0.0.1，并拒绝外部网页来源（Origin 检查在 Handle 里）。
        /// </summary>
        private async Task HandleCoop(HttpListenerRequest req, HttpListenerResponse resp)
        {
            if (req.HttpMethod == "GET")
            {
                await Write(resp, 200, JsonNode.Parse(mod.Coop.Status));
                return;
            }
            if (req.HttpMethod != "POST")
            {
                resp.AddHeader("Allow", "GET, POST");
                await Write(resp, 405, null);
                return;
            }
            string body;
            using (var rd = new StreamReader(req.InputStream, Encoding.UTF8))
                body = await rd.ReadToEndAsync();
            JsonObject msg = null;
            try
            {
                msg = JsonNode.Parse(body) as JsonObject;
            }
            catch
            {
                // 下面统一回 400
            }
            string Text(string key) => msg?[key] is JsonValue v && v.TryGetValue(out string s) ? s : "";
            int PortOf(string key) => msg?[key] is JsonValue v && v.TryGetValue(out int p) && p is > 0 and < 65536 ? p : 0;
            string error;
            switch (Text("action"))
            {
                case "player":
                    int port = PortOf("port") is > 0 and var given ? given : Port;
                    error = await mod.MainThread.Invoke(() => mod.BecomePlayerWindow(port)).ConfigureAwait(false);
                    break;
                case "join":
                    error = await mod.MainThread.Invoke(() =>
                    {
                        if (mod.Coop.Role != CoopRole.Ai)
                            return "这不是 AI 的窗口";
                        mod.Coop.Join(PortOf("peerPort"), Text("farmhand"), Text("newName"));
                        return null;
                    }).ConfigureAwait(false);
                    break;
                default:
                    await Write(resp, 400, new JsonObject { ["error"] = "需要 {\"action\": \"player\" 或 \"join\"}" });
                    return;
            }
            await Write(resp, 200, new JsonObject { ["ok"] = error == null, ["error"] = error, ["port"] = mod.EffectivePort });
            // 已经换到新端口：等回复发出去再关掉这一个，把端口让出来
            if (mod.Mcp != this)
            {
                await Task.Delay(300).ConfigureAwait(false);
                Dispose();
            }
        }

        private JsonObject SettingsSnapshot(string message)
        {
            var c = mod.Config;
            return new JsonObject
            {
                ["instance"] = instance,
                ["revision"] = lastRevision,
                ["message"] = message,
                ["settings"] = new JsonObject
                {
                    ["sessionDays"] = c.SessionDays,
                    ["sessionMinutes"] = c.SessionMinutes,
                    ["freezeTime"] = c.McpFreezeTime,
                    ["hostCoopByDefault"] = c.HostCoopByDefault,
                    ["idleSeconds"] = c.McpIdleSeconds,
                    ["hudOpacity"] = Math.Round(c.HudOpacity, 2),
                    ["hudBackgroundOpacity"] = Math.Round(c.HudBackgroundOpacity, 2),
                    ["hudX"] = c.HudX,
                    ["hudY"] = c.HudY,
                    ["allowChat"] = c.AllowChat,
                    ["allowSpendSharedMoney"] = c.AllowSpendSharedMoney,
                    ["aiHomeLocation"] = c.AiHomeLocation,
                    ["coSleepDefault"] = c.CoSleepDefault,
                    ["passbyEmoteEnabled"] = c.PassbyEmoteEnabled,
                    ["passbyEmoteChance"] = c.PassbyEmoteChance,
                    ["passbyEmoteCooldownMinutes"] = c.PassbyEmoteCooldownMinutes,
                    ["idleFollowEnabled"] = c.IdleFollowEnabled,
                    ["idleFollowIntervalSeconds"] = c.IdleFollowIntervalSeconds,
                    ["idleFollowDurationSeconds"] = c.IdleFollowDurationSeconds,
                    ["proactiveGiftEnabled"] = c.ProactiveGiftEnabled,
                    ["proactiveGiftChance"] = c.ProactiveGiftChance,
                    ["proactiveGiftCooldownDays"] = c.ProactiveGiftCooldownDays,
                    ["extraInstructions"] = c.ExtraInstructions,
                    ["reservedItems"] = c.ReservedItems,
                    ["guideFile"] = c.GuideFile
                },
                ["session"] = mod.Session?.Status() ?? "不限时长",
                ["sessionEnded"] = mod.Session?.LimitReached == true,
                ["playerInControl"] = mod.PlayerInControl,
                ["agentRunning"] = mod.Agent?.Running == true,
                // 玩家在聊天里要求的游玩时长：插件在 AI 提前停下时据此自动续玩
                ["goal"] = mod.Session?.Goal is { } g
                    ? new JsonObject { ["minutes"] = g.Minutes, ["played"] = Math.Round(g.Played, 1), ["days"] = g.Days, ["daysDone"] = g.DaysDone, ["pending"] = mod.Session.GoalPending && !mod.PlayerInControl && mod.Agent?.Running != true }
                    : null
            };
        }

        private static bool IsTrue(JsonNode n) => Tools.ParseBool(n) == true;

        private const int KeepAliveMs = 15000;

        /// <summary>不走 SSE 的工具调用最多等多久先回复（MCP 客户端默认 60 秒超时，留点余量）。</summary>
        private const int EarlyReplyMs = 45000;

        /// <summary>这次请求是 SSE（客户端能一直等，每 15 秒有 keep-alive），不用提前回复。</summary>
        private static readonly AsyncLocal<bool> streamedCall = new();

        /// <summary>
        /// 工具调用用 SSE 回复：先发响应头，动作执行期间每 15 秒发一行注释（": keep-alive"），结束时发结果事件。
        /// 客户端用 Node 自带的 fetch 时，响应头 5 分钟内不到、或者 5 分钟没收到数据就会报 “fetch failed”，
        /// 而下矿、钓鱼最长要 15 分钟。客户端中途断开（比如用户按了停止）时，游戏里的动作也停下，不在没人看的情况下继续跑。
        /// </summary>
        private async Task WriteStreamed(HttpListenerResponse resp, JsonObject call)
        {
            var deliveryAcks = new ConcurrentBag<Action>();
            using var disconnectCts = new CancellationTokenSource();
            MainThread.CallerDisconnectToken.Value = disconnectCts.Token;
            MainThread.CallerDeliveryRegistrar.Value = ack => { if (ack != null) deliveryAcks.Add(ack); };
            var work = Dispatch(call);

            resp.StatusCode = 200;
            resp.ContentType = "text/event-stream; charset=utf-8";
            resp.Headers["Cache-Control"] = "no-cache";
            resp.SendChunked = true;
            var output = resp.OutputStream;
            async Task Send(string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                await output.WriteAsync(bytes, 0, bytes.Length);
                await output.FlushAsync();
            }

            try
            {
                await Send(": start\n\n");
                while (await Task.WhenAny(work, Task.Delay(KeepAliveMs)) != work)
                {
                    await Send(": keep-alive\n\n");
                    Interlocked.Exchange(ref lastActivityTicks, DateTime.UtcNow.Ticks);
                }
                var result = await work;
                if (!deliveryAcks.IsEmpty)
                {
                    // Windows HttpListener 对已断连（CLOSE_WAIT）的客户端，第一次 WriteAsync 往往不会立刻抛异常，
                    // 等内核收到对端 RST 后第二次写才会抛 HttpListenerException。先发一条 SSE 注释探活再发正式结果，
                    // 确保只有对端真的在线时才确认送达（且在发送正式结果前探活，不会误判收到结果后立刻关流的客户端）。
                    await Send(": delivery-check\n\n");
                    await Task.Delay(50);
                }
                await Send("event: message\ndata: " + (result ?? Error(null, -32603, "no result")).ToJsonString() + "\n\n");
                resp.Close();
                foreach (var ack in deliveryAcks)
                    ack();
            }
            catch (Exception ex) when (ex is IOException or HttpListenerException or ObjectDisposedException)
            {
                if (!work.IsCompleted)
                {
                    disconnectCts.Cancel();
                    mod.Monitor?.Log("MCP 客户端在动作执行中断开了连接，已通知动作处理断连。", LogLevel.Info);
                }
                else
                {
                    mod.Monitor?.Log("MCP 客户端在返回结果前已断开连接，结果未送达。", LogLevel.Info);
                }
            }
            finally
            {
                MainThread.CallerDisconnectToken.Value = default;
                MainThread.CallerDeliveryRegistrar.Value = null;
                try
                {
                    resp.Close();
                }
                catch
                {
                    // 连接已经断了
                }
            }
        }

        private static async Task Write(HttpListenerResponse resp, int status, JsonNode body)
        {
            resp.StatusCode = status;
            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
                resp.ContentType = "application/json; charset=utf-8";
                resp.ContentLength64 = bytes.Length;
                await resp.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            }
            resp.Close();
        }
    }

    internal static class JsonNodeExtensions
    {
        /// <summary>复制 id（数字或字符串），net6 没有 DeepClone。</summary>
        public static JsonNode DeepCloneValue(this JsonNode node) => node == null ? null : JsonNode.Parse(node.ToJsonString());
    }
}
