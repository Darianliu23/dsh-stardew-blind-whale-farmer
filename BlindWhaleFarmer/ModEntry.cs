using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Menus;

namespace BlindWhaleFarmer
{
    public class ModEntry : Mod
    {
        internal ModConfig Config;
        internal MainThread MainThread;
        internal Observer Observer;
        internal GameActions Actions;
        internal Tools Tools;
        internal PlaySession Session;
        internal Agent Agent;
        internal McpServer Mcp;
        internal CoopLink Coop;
        /// <summary>MCP 服务器实际用的端口：一键联机开的窗口由环境变量指定，不写进 config.json。</summary>
        internal int EffectivePort;
        internal readonly Hud Hud = new();

        /// <summary>主线程每帧更新的游戏时间字符串，供后台线程写日志。</summary>
        internal volatile string CurrentStamp = "";

        /// <summary>Game1.isTimePaused 是不是我们打开的（玩家用调试命令自己暂停的不去动）。</summary>
        private bool timeFrozenByUs;
        /// <summary>Game1.paused 是不是我们打开的：MCP 客户端停下后整个游戏暂停，等玩家按键或 AI 回来。</summary>
        private bool pausedByUs;
        private bool mcpPauseArmed;
        private bool agentWasRunning;
        private bool agentPausePending;

        /// <summary>玩家按了接管键：AI 的游戏动作一律拒绝，不冻结时间、不自动暂停。再按一次交还。</summary>
        internal volatile bool PlayerInControl;
        /// <summary>AI 在玩时临时关掉的“失去焦点时暂停”原值；null 表示没有改动。</summary>
        private bool? savedPauseWhenOutOfFocus;
        private string transcriptPath;
        private readonly object transcriptLock = new();

        private sealed class SaveData
        {
            public string Notes { get; set; } = "";
            /// <summary>reserve_items 记下的要留着的东西（逗号分隔）。</summary>
            public List<GameActions.SavedReserve> Reserved { get; set; } = new();
        }

        public override void Entry(IModHelper helper)
        {
            Config = helper.ReadConfig<ModConfig>();
            ModSupport.Detect(helper.ModRegistry);
            Monitor.Log(Guide.Load(helper.DirectoryPath, Config.GuideFile), LogLevel.Info);
            Guide.SetOverrides(Config.GuideOverrides);
            GameActions.PersistSaveReserved = SaveNotes;
            GameActions.ForageRadius = Math.Clamp(Config.ForageRadius, 0, 10);
            GameActions.ReservedItems = Config.ReservedItems ?? "";
            MainThread = new MainThread(Monitor);
            Observer = new Observer(Config, helper.Reflection, MainThread);
            Actions = new GameActions(helper.Reflection, Observer);
            Actions.WriteFieldBook = book => Helper.Data.WriteJsonFile(FieldBookFile, book);
            Observer.FieldSummary = Actions.FieldSummary;
            Agent = new Agent(this);
            Session = new PlaySession(Config);
            Tools = new Tools(MainThread, Actions, notes => Agent.UpdateNotes(notes))
            {
                Session = Session,
                GetStateHandler = args => Agent.QueryState(args)
            };

            Directory.CreateDirectory(Path.Combine(helper.DirectoryPath, "logs"));
            transcriptPath = Path.Combine(helper.DirectoryPath, "logs", $"transcript-{DateTime.Now:yyyyMMdd-HHmmss}.log");

            LogStartup("准备打聊天补丁");
            PatchChat();
            LogStartup("聊天补丁处理完");
            chatInput = new ChatInput(Monitor);
            GameActions.Mode = GameActions.NormalizeMode(Config.CompanionMode);
            GameActions.AllowChat = Config.AllowChat;
            GameActions.AllowSpendSharedMoney = Config.AllowSpendSharedMoney;
            GameActions.AiHomeLocation = Config.AiHomeLocation;
            GameActions.CoSleepDefault = Config.CoSleepDefault;
            GameActions.PassbyEmoteEnabled = Config.PassbyEmoteEnabled;
            GameActions.PassbyEmoteChance = Math.Clamp(Config.PassbyEmoteChance, 0f, 1f);
            GameActions.PassbyEmoteCooldownMinutes = Math.Clamp(Config.PassbyEmoteCooldownMinutes, 1, 120);
            GameActions.ProactiveGiftEnabled = Config.ProactiveGiftEnabled;
            GameActions.ProactiveGiftChance = Math.Clamp(Config.ProactiveGiftChance, 0f, 1f);
            GameActions.ProactiveGiftCooldownDays = Math.Clamp(Config.ProactiveGiftCooldownDays, 1, 28);
            GameActions.ModeChanged = mode =>
            {
                Config.CompanionMode = mode;
                Helper.WriteConfig(Config);
            };
            GameActions.IsPlayerInControl = () => PlayerInControl;

            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            if (SmapiMutesShippingMenu(typeof(Context).Assembly.GetName().Version))
                helper.Events.Specialized.UnvalidatedUpdateTicked += (_, _) => ConfirmShippingOnOldSmapi();
            helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            helper.Events.Display.MenuChanged += (_, e) =>
            {
                if (Context.ScreenId == 0 && e.OldMenu != null)
                {
                    GameActions.SyncManualEquipState();
                    GameActions.RecordOpenQuests();
                }
                // 有人反馈任务日志自己弹出来：记下当时按着什么，好查是键盘、鼠标还是手柄
                if (Context.ScreenId == 0 && e.NewMenu is StardewValley.Menus.QuestLog)
                    Monitor.Log("任务日志打开了，当时按着：" + DescribeHeldInput(), LogLevel.Trace);
            };
            helper.Events.GameLoop.DayStarted += (_, _) =>
            {
                if (Context.ScreenId != 0)
                    return;
                Exits.ClearCache();
                GameActions.ClearShopTileCache();
                GameActions.RecordOpenQuests();
                GameActions.RecordMailboxSnapshot(isNewDay: true);
                Session.OnDayStarted();
                Agent.SyncNotesMilestones();
                if (Stardrop.RepairLost() is string repaired)
                    Monitor.Log(repaired, LogLevel.Info);
            };
            helper.Events.Content.AssetsInvalidated += (_, e) =>
            {
                if (Context.ScreenId != 0)
                    return;
                foreach (var name in e.NamesWithoutLocale)
                {
                    if (name.StartsWith("Maps/", allowSubfolder: true) || name.IsEquivalentTo("Data/Minecarts"))
                        Exits.ClearCache();
                    if (name.StartsWith("Maps/", allowSubfolder: true) || name.IsEquivalentTo("Data/Shops"))
                        GameActions.ClearShopTileCache();
                }
            };
            helper.Events.GameLoop.ReturnedToTitle += (_, _) =>
            {
                if (Context.ScreenId != 0)
                    return;
                ResetIdlePauseTracking();
                GameActions.ResetNightWatch();
                MainThread.CancelIdle(haltPlayer: false);
                MainThread.ResetInventory();
                Observer.ResetScreenHistory();
                Observer.ResetSeen();
                GameActions.ResetSocialState();
            GameActions.InitOnlinePlayersSnapshot();
                GameActions.ResetMailTracking();
                GameActions.ResetSleepTracking();
                GameActions.ResetGearTracking();
                Actions.LoadFields(null);
                Agent.NotesReminder.Reset();
                Agent.Stop("回到了标题画面");
            };
            helper.Events.GameLoop.GameLaunched += (_, _) =>
            {
                LogStartup("GameLaunched 开始");
                RestorePauseOptionIfNeeded();
                LogStartup("GameLaunched 结束");
            };
            helper.Events.GameLoop.Saved += (_, _) => OnSavedPauseOption();
            helper.Events.Input.ButtonPressed += OnButtonPressed;
            helper.Events.Display.RenderedHud += (_, e) => DrawHud(e.SpriteBatch);
            helper.Events.Display.RenderedActiveMenu += (_, e) =>
            {
                DrawHud(e.SpriteBatch);
                if (Context.ScreenId == 0)
                    Coop?.DrawBanner(e.SpriteBatch);
            };

            helper.ConsoleCommands.Add("dsai_start", "启动 DeepSeek AI。", (_, _) => Agent.Start());
            helper.ConsoleCommands.Add("dsai_stop", "停止 DeepSeek AI。", (_, _) => Agent.Stop("手动停止"));
            helper.ConsoleCommands.Add("dsai_state", "打印当前发送给 AI 的文字状态。", (_, _) =>
            {
                if (!Context.IsWorldReady)
                {
                    Monitor.Log("请先进入存档。", LogLevel.Info);
                    return;
                }
                Monitor.Log("\n" + Observer.Build(record: false, noCollapse: true), LogLevel.Info);
            });
            helper.ConsoleCommands.Add("dsai_do", "手动执行一个 AI 工具，例如：dsai_do move_to {\"x\":64,\"y\":15}", OnDoCommand);
            helper.ConsoleCommands.Add("dsai_notes", "查看或设置 AI 笔记：dsai_notes [新内容]", (_, args) =>
            {
                if (args.Length > 0)
                    Agent.UpdateNotes(string.Join(" ", args));
                Monitor.Log("AI 笔记：" + Agent.Notes, LogLevel.Info);
            });
            helper.ConsoleCommands.Add("dsai_tokens", "查看本次运行消耗的 token。", (_, _) =>
                Monitor.Log($"输入 {Agent.TotalPromptTokens} tokens（其中命中缓存 {Agent.TotalCacheHitTokens}，"
                    + $"{(Agent.TotalPromptTokens > 0 ? Agent.TotalCacheHitTokens * 100 / Agent.TotalPromptTokens : 0)}%），输出 {Agent.TotalCompletionTokens} tokens", LogLevel.Info));
            helper.ConsoleCommands.Add("dsai_audit_world", "体检当前世界（扩展模组状态、地图分区、可达性与商店柜台，供排查 SVE 等模组适配）。", (_, _) => OnAuditWorldCommand());

            Monitor.Log($"大肥鱼种白饭 Blind Whale Farmer 已加载。进入存档后按 {Config.ToggleKey} 启动/停止 AI。", LogLevel.Info);

            Coop = new CoopLink(this);
            EffectivePort = CoopLink.ParsePort(Environment.GetEnvironmentVariable(CoopLink.PortVariable)) ?? Config.McpPort;
            if (Config.EnableMcp || Coop.Role != CoopRole.None)
            {
                try
                {
                    Mcp = new McpServer(this, EffectivePort);
                    Mcp.Start();
                    Monitor.Log($"MCP 服务器已启动：http://127.0.0.1:{EffectivePort}/mcp （WorkBuddy 等 MCP 客户端可以连这个地址来玩）", LogLevel.Info);
                }
                catch (Exception ex)
                {
                    Mcp = null;
                    Monitor.Log($"MCP 服务器启动失败（端口 {EffectivePort} 可能被占用，可在 config.json 改 McpPort）：{ex.Message}", LogLevel.Warn);
                }
            }
        }

        /// <summary>
        /// 一键联机：这个窗口原来由 AI 在用，改成玩家的窗口。换到新端口听，把原来的端口让给 AI 的窗口；AI 留下的暂停、冻结都解开。
        /// 在主线程上调用。返回错误说明，成功返回 null。原来的服务器由调用方在回复发完后关掉。
        /// </summary>
        internal string BecomePlayerWindow(int port)
        {
            if (Coop.Role == CoopRole.Ai)
                return "这是 AI 的窗口，不能改成你的窗口";
            if (Context.IsWorldReady && !Context.IsMainPlayer)
                return "这个窗口在别人的农场里做客";
            if (Agent.Running)
                return $"内置 AI 正在这个窗口里玩，先按 {Config.ToggleKey} 停下它";
            if (port != EffectivePort)
            {
                try
                {
                    var next = new McpServer(this, port);
                    next.Start();
                    Mcp = next;
                }
                catch (Exception ex)
                {
                    return $"端口 {port} 用不了：{ex.Message}";
                }
                EffectivePort = port;
                Monitor.Log($"一键联机：这个窗口归你玩，MCP 服务器换到端口 {port}。", LogLevel.Info);
            }
            MainThread.CancelIdle(haltPlayer: true);
            MainThread.CancelCurrent("开始联机：AI 要换到另一个窗口，这里还给玩家");
            PlayerInControl = false;
            ResetIdlePauseTracking();
            if (pausedByUs)
                SetIdlePaused(false);
            SetTimeFrozen(false);
            Hud.SetThought("");
            Coop.BecomePlayer();
            return null;
        }

        /// <summary>MCP 客户端最近在调用工具，视为“正在玩”。</summary>
        private bool McpPlaying => Mcp != null && Mcp.IsActive(Config.McpIdleSeconds);

        private void OnDoCommand(string cmd, string[] args)
        {
            if (args.Length == 0)
            {
                Monitor.Log("用法：dsai_do <工具名> [JSON参数]", LogLevel.Info);
                return;
            }
            string name = args[0];
            string json = args.Length > 1 ? string.Join(" ", args.Skip(1)) : "{}";
            Monitor.Log($"执行 {name} {json} …", LogLevel.Info);
            Tools.Execute(name, json).ContinueWith(t =>
                Monitor.Log("结果：" + (t.IsFaulted ? t.Exception?.GetBaseException().Message : t.Result), LogLevel.Info));
        }

        private void OnAuditWorldCommand()
        {
            if (!Context.IsWorldReady)
            {
                Monitor.Log("请先进入存档。", LogLevel.Info);
                return;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"=== 世界体检（地图 {Game1.locations.Count} 张，SVE={ModSupport.HasSve}）===");
            sb.AppendLine($"农场类型：{Observer.FarmTypeName()}；专题列表：{string.Join("、", Guide.Topics)}");
            var farm = Game1.getLocationFromName("Farm");
            int reachable = 0, unreachable = 0, deep = 0;
            var deepExamples = new List<string>();
            var multiArea = new List<string>();
            foreach (var loc in Game1.locations)
            {
                if (loc?.Map == null || ModSupport.IsWarpRoom(loc.NameOrUniqueName))
                    continue;
                var exits = Exits.Get(loc);
                var areas = exits.Select(e => Exits.Area(loc.NameOrUniqueName, e.Tile)).Where(a => a > 0).Distinct().ToList();
                if (areas.Count > 1)
                    multiArea.Add($"{loc.NameOrUniqueName}({areas.Count}区)");
                if (farm != null && loc != farm)
                {
                    var route = Exits.PlanRoute(farm, loc.NameOrUniqueName);
                    if (route == null)
                        unreachable++;
                    else
                    {
                        reachable++;
                        if (route.Count > 12)
                        {
                            deep++;
                            if (deepExamples.Count < 6)
                                deepExamples.Add($"{loc.NameOrUniqueName}({route.Count}跳)");
                        }
                    }
                }
            }
            sb.AppendLine($"从 Farm 可达：{reachable} 张（超过 12 跳：{deep} 张{(deepExamples.Count > 0 ? "，如 " + string.Join("、", deepExamples) : "")}），当前不可达：{unreachable} 张");
            sb.AppendLine($"多分区地图（{multiArea.Count} 张）：{string.Join("、", multiArea.Take(15))}");
            int shopLocs = Game1.locations.Count(l => l?.Map != null && GameActions.ShopsHere(l).Count > 0);
            sb.AppendLine($"含商店柜台的地图：{shopLocs} 张；博物馆藏品总数：{Knowledge.MuseumCollection()?.Count ?? 0}");
            Monitor.Log("\n" + sb.ToString().TrimEnd(), LogLevel.Info);
        }

        private void OnSaveLoaded(object sender, SaveLoadedEventArgs e)
        {
            if (Context.ScreenId != 0)
                return;
            ResetIdlePauseTracking();
            GameActions.ResetNightWatch();
            MainThread.CancelIdle(haltPlayer: false);
            MainThread.ResetInventory(worldReady: true);
            Observer.ResetScreenHistory();
            Observer.ResetSeen();
            GameActions.ResetSocialState();
            GameActions.InitOnlinePlayersSnapshot();
            GameActions.ResetMailTracking();
            GameActions.ResetSleepTracking();
            GameActions.OnGearSaveLoaded();
            GameActions.RecordMailboxSnapshot(isNewDay: false);
            GameActions.RecordOpenQuests();
            var data = Helper.Data.ReadJsonFile<SaveData>(NotesFile) ?? new SaveData();
            Agent.Notes = data.Notes ?? "";
            GameActions.LoadSaveReserved(data.Reserved);
            Actions.LoadFields(null);
            try
            {
                Actions.LoadFields(Helper.Data.ReadJsonFile<GameActions.FieldBook>(FieldBookFile) ?? new GameActions.FieldBook());
            }
            catch (Exception ex)
            {
                Monitor.Log("开田待办读取失败：" + ex.Message, LogLevel.Error);
            }
            Agent.ClearLog();
            Agent.NotesReminder.Reset();
            Agent.SyncNotesMilestones();
            Exits.ClearCache();
            GameActions.ClearShopTileCache();
            // 每次读档算新的一次游玩，时长重新计
            Session.Reset();
            Session.OnSaveLoaded();
            // 读档会用存档里的选项覆盖 Game1.options
            RestorePauseOptionIfNeeded();
        }

        /// <summary>
        /// 应用从 DSH（dsh-stardew-blind-whale-farmer 插件）推过来的设置，并写回 config.json 让下次启动也生效。
        /// 时长上限变了就重新开始计时（“从现在起玩 60 分钟”）。返回给日志看的说明。
        /// </summary>
        internal string ApplyRemoteSettings(System.Text.Json.Nodes.JsonObject s)
        {
            int oldDays = Config.SessionDays, oldMinutes = Config.SessionMinutes;
            if (s["sessionDays"] is { } d)
                Config.SessionDays = Math.Max(0, d.GetValue<int>());
            if (s["sessionMinutes"] is { } m)
                Config.SessionMinutes = Math.Max(0, m.GetValue<int>());
            if (s["freezeTime"] is { } f)
                Config.McpFreezeTime = f.GetValue<bool>();
            if (s["hostCoopByDefault"] is { } hcd)
                Config.HostCoopByDefault = hcd.GetValue<bool>();
            if (s["idleSeconds"] is { } idle)
                Config.McpIdleSeconds = Math.Clamp(idle.GetValue<int>(), 10, 3600);
            if (s["forageRadius"] is { } fr)
                GameActions.ForageRadius = Config.ForageRadius = Math.Clamp(fr.GetValue<int>(), 0, 10);
            if (s["hudOpacity"] is { } hudText)
                Config.HudOpacity = Math.Clamp((float)hudText.GetValue<double>(), 0f, 1f);
            if (s["hudBackgroundOpacity"] is { } hudBack)
                Config.HudBackgroundOpacity = Math.Clamp((float)hudBack.GetValue<double>(), 0f, 1f);
            if (s["hudX"] is { } hudX)
                Config.HudX = Math.Clamp(hudX.GetValue<int>(), 0, 100);
            if (s["hudY"] is { } hudY)
                Config.HudY = Math.Clamp(hudY.GetValue<int>(), 0, 100);
            if (s["allowChat"] is { } chat)
                GameActions.AllowChat = Config.AllowChat = chat.GetValue<bool>();
            if (s["allowSpendSharedMoney"] is { } sharedMoney)
                GameActions.AllowSpendSharedMoney = Config.AllowSpendSharedMoney = sharedMoney.GetValue<bool>();
            if (s["aiHomeLocation"] is { } home)
                GameActions.AiHomeLocation = Config.AiHomeLocation = home.GetValue<string>().Trim();
            if (s["coSleepDefault"] is { } coSleep)
                GameActions.CoSleepDefault = Config.CoSleepDefault = coSleep.GetValue<string>().Trim();
            if (s["passbyEmoteEnabled"] is { } passbyEn)
                GameActions.PassbyEmoteEnabled = Config.PassbyEmoteEnabled = passbyEn.GetValue<bool>();
            if (s["passbyEmoteChance"] is { } passbyChance)
                GameActions.PassbyEmoteChance = Config.PassbyEmoteChance = Math.Clamp((float)passbyChance.GetValue<double>(), 0f, 1f);
            if (s["passbyEmoteCooldownMinutes"] is { } passbyCd)
                GameActions.PassbyEmoteCooldownMinutes = Config.PassbyEmoteCooldownMinutes = Math.Clamp(passbyCd.GetValue<int>(), 1, 120);
            if (s["idleFollowEnabled"] is { } idleFollowEn)
                Config.IdleFollowEnabled = idleFollowEn.GetValue<bool>();
            if (s["idleFollowIntervalSeconds"] is { } idleFollowInt)
                Config.IdleFollowIntervalSeconds = Math.Clamp(idleFollowInt.GetValue<int>(), 30, 3600);
            if (s["idleFollowDurationSeconds"] is { } idleFollowDur)
                Config.IdleFollowDurationSeconds = Math.Clamp(idleFollowDur.GetValue<int>(), 10, 180);
            if (s["proactiveGiftEnabled"] is { } giftEn)
                GameActions.ProactiveGiftEnabled = Config.ProactiveGiftEnabled = giftEn.GetValue<bool>();
            if (s["proactiveGiftChance"] is { } giftChance)
                GameActions.ProactiveGiftChance = Config.ProactiveGiftChance = Math.Clamp((float)giftChance.GetValue<double>(), 0f, 1f);
            if (s["proactiveGiftCooldownDays"] is { } giftCd)
                GameActions.ProactiveGiftCooldownDays = Config.ProactiveGiftCooldownDays = Math.Clamp(giftCd.GetValue<int>(), 1, 28);
            if (s["companionMode"] is { } mode)
            {
                string newMode = GameActions.NormalizeMode(mode.GetValue<string>());
                // 这里不在主线程，等下一帧再说（还没进存档就等进了再说）
                modeAnnouncePending |= newMode != GameActions.Mode;
                GameActions.Mode = Config.CompanionMode = newMode;
            }
            if (s["extraInstructions"] is { } extra)
                Config.ExtraInstructions = extra.GetValue<string>() ?? "";
            if (s["reservedItems"] is { } keepItems)
                GameActions.ReservedItems = Config.ReservedItems = keepItems.GetValue<string>() ?? "";
            string guideLog = null;
            if (s["guideFile"] is { } g && (g.GetValue<string>() ?? "") is var guide && guide != Config.GuideFile)
            {
                Config.GuideFile = string.IsNullOrWhiteSpace(guide) ? Guide.DefaultFile : guide;
                guideLog = Guide.Load(Helper?.DirectoryPath ?? "", Config.GuideFile);
            }
            // 玩家在 DSH 设置页改过的攻略（只发改过的篇目；空对象表示全部用文件里的）
            if (s["guides"] is System.Text.Json.Nodes.JsonObject guides)
            {
                Config.GuideOverrides = guides
                    .Where(kv => kv.Value != null && !string.IsNullOrWhiteSpace(kv.Value.GetValue<string>()))
                    .ToDictionary(kv => kv.Key, kv => kv.Value.GetValue<string>());
                Guide.SetOverrides(Config.GuideOverrides);
                if (Config.GuideOverrides.Count > 0)
                    guideLog = (guideLog != null ? guideLog + "；" : "") + $"使用 DSH 里改过的攻略：{string.Join("、", Config.GuideOverrides.Keys)}";
                var (_, instrTruncated, instrOrigBytes) = McpServer.BuildSafeInstructions();
                if (instrTruncated)
                {
                    string warn = $"自定义攻略过长（{instrOrigBytes} 字节超过 MCP 安全上限 {McpServer.MaxInstructionsBytes - McpServer.InstructionsHeaderReserveBytes}，总限 {McpServer.MaxInstructionsBytes}），MCP 连接时将自动省略攻略，请精简";
                    Monitor?.Log(warn, LogLevel.Warn);
                    guideLog = (guideLog != null ? guideLog + "；" : "") + warn;
                }
            }
            if (oldDays != Config.SessionDays || oldMinutes != Config.SessionMinutes)
                Session.Reset();
            Helper?.WriteConfig(Config);
            return $"已应用 DSH 设置：每次 {(Config.SessionDays > 0 ? Config.SessionDays + " 个游戏日" : "不限天数")}、"
                + $"{(Config.SessionMinutes > 0 ? Config.SessionMinutes + " 分钟" : "不限时长")}，思考时冻结时间={Config.McpFreezeTime}"
                + (guideLog != null ? "；" + guideLog : "");
        }

        private string FieldBookFile => Path.Combine("data", "field-plans", Constants.SaveFolderName + "-" + Game1.uniqueIDForThisGame + ".json");

        private string NotesFile => Path.Combine("data", Constants.SaveFolderName + ".json");

        private static readonly string AiSavesFile = Path.Combine("data", "ai-saves.json");
        private readonly object aiSavesLock = new();
        private string recordedActionSave;

        internal sealed class AiSaveRegistry
        {
            public string LastAiSave { get; set; }
            public List<string> AiSaves { get; set; } = new();
        }

        internal AiSaveRegistry ReadAiSaves()
        {
            AiSaveRegistry reg;
            lock (aiSavesLock)
            {
                try
                {
                    reg = Helper.Data.ReadJsonFile<AiSaveRegistry>(AiSavesFile) ?? new AiSaveRegistry();
                }
                catch
                {
                    reg = new AiSaveRegistry();
                }
            }
            reg.AiSaves ??= new List<string>();
            var merged = new HashSet<string>(reg.AiSaves.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(reg.LastAiSave))
                merged.Add(reg.LastAiSave);
            // 兼容已有存档：以前 AI 写过笔记/留着清单的 data/<存档名>.json 也算 AI 玩过的存档
            try
            {
                string dataDir = Path.Combine(Helper.DirectoryPath, "data");
                if (Directory.Exists(dataDir))
                    foreach (string file in Directory.GetFiles(dataDir, "*.json"))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (!string.IsNullOrWhiteSpace(name) && !name.Equals("ai-saves", StringComparison.OrdinalIgnoreCase))
                            merged.Add(name);
                    }
            }
            catch { /* 忽略扫描错误 */ }
            return new AiSaveRegistry { LastAiSave = reg.LastAiSave, AiSaves = merged.ToList() };
        }

        internal void RecordAiSave(string slot)
        {
            if (string.IsNullOrWhiteSpace(slot))
                return;
            slot = slot.Trim();
            lock (aiSavesLock)
            {
                try
                {
                    var reg = Helper.Data.ReadJsonFile<AiSaveRegistry>(AiSavesFile) ?? new AiSaveRegistry();
                    reg.AiSaves ??= new List<string>();
                    if (!reg.AiSaves.Any(s => s.Equals(slot, StringComparison.OrdinalIgnoreCase)))
                        reg.AiSaves.Add(slot);
                    reg.LastAiSave = slot;
                    Helper.Data.WriteJsonFile(AiSavesFile, reg);
                }
                catch (Exception ex)
                {
                    Monitor.Log("记录 AI 存档失败：" + ex.Message, LogLevel.Warn);
                }
            }
        }

        internal void NoteAiPlayedCurrentSave()
        {
            // 在别人农场当工人时没有自己的存档：记了也读不出来，还会盖掉“AI 最近玩的存档”
            if (!Context.IsWorldReady || !Context.IsMainPlayer || string.IsNullOrWhiteSpace(Constants.SaveFolderName))
                return;
            string slot = Constants.SaveFolderName;
            if (string.Equals(recordedActionSave, slot, StringComparison.OrdinalIgnoreCase))
                return;
            recordedActionSave = slot;
            RecordAiSave(slot);
        }

        internal void SaveNotes()
        {
            string notes = Agent.Notes;
            // 后台线程也可能调用，写文件本身是线程安全的
            try
            {
                Helper.Data.WriteJsonFile(NotesFile, new SaveData { Notes = notes, Reserved = GameActions.SaveReservedSnapshot() });
                NoteAiPlayedCurrentSave();
            }
            catch (Exception ex)
            {
                Monitor.Log("保存笔记失败：" + ex.Message, LogLevel.Warn);
            }
        }

        internal void WriteTranscript(string line)
        {
            try
            {
                lock (transcriptLock)
                    File.AppendAllText(transcriptPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 日志写不进去不影响游戏
            }
        }

        private void OnButtonPressed(object sender, ButtonPressedEventArgs e)
        {
            if (Context.ScreenId != 0)
                return;
            if (MainThread.IsIdleRunning)
                MainThread.CancelIdle(haltPlayer: false);
            // AI 停下后暂停的游戏：玩家按任意键接手
            if (pausedByUs)
                SetIdlePaused(false);
            if (e.Button == Config.ChatInputKey && Context.IsWorldReady && Context.IsMultiplayer)
            {
                chatInput.Open();
                return;
            }
            if (e.Button == Config.TakeOverKey && Context.IsWorldReady)
            {
                SetPlayerInControl(!PlayerInControl);
                return;
            }
            if (e.Button != Config.ToggleKey || !Context.IsWorldReady)
                return;
            if (Agent.Running)
                Agent.Stop("按下了 " + Config.ToggleKey);
            else
                Agent.Start();
        }

        private sealed class PauseOptionData
        {
            public bool RestorePauseWhenOutOfFocus { get; set; }
        }

        private const string PauseOptionKey = "pause-option";

        /// <summary>当前按着的键盘键、鼠标键、手柄键，以及鼠标是不是停在时钟下面的任务图标上。</summary>
        private static string DescribeHeldInput()
        {
            var mouse = Game1.input.GetMouseState();
            var pad = Game1.input.GetGamePadState();
            var held = Game1.input.GetKeyboardState().GetPressedKeys().Select(k => k.ToString()).ToList();
            if (mouse.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed)
                held.Add("鼠标左键");
            if (mouse.RightButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed)
                held.Add("鼠标右键");
            if (pad.IsConnected)
                held.Add("手柄 " + pad.Buttons);
            bool onIcon = Game1.dayTimeMoneyBox?.questButton?.containsPoint(Game1.getMouseX(true), Game1.getMouseY(true)) == true;
            return (held.Count > 0 ? string.Join("、", held) : "没有") + (onIcon ? "；鼠标停在任务图标上" : "")
                + $"；窗口{(Game1.game1.IsActive ? "在" : "不在")}前台；日志快捷键 {string.Join("/", Game1.options.journalButton.Select(b => b.ToString()))}";
        }

        private void KeepRunningInBackground(bool playing)
        {
            if (Game1.options == null)
                return;
            if (playing && savedPauseWhenOutOfFocus == null && Game1.options.pauseWhenOutOfFocus)
            {
                savedPauseWhenOutOfFocus = true;
                Game1.options.pauseWhenOutOfFocus = false;
                // 选项会跟着存档写盘；先记下来，万一带着 false 存了档或退出，下次启动/读档时改回去
                Helper.Data.WriteGlobalData(PauseOptionKey, new PauseOptionData { RestorePauseWhenOutOfFocus = true });
            }
            else if (!playing && savedPauseWhenOutOfFocus != null)
            {
                Game1.options.pauseWhenOutOfFocus = savedPauseWhenOutOfFocus.Value;
                savedPauseWhenOutOfFocus = null;
            }
        }

        /// <summary>上次改过“失去焦点时暂停”却没能以原值存盘时，把它改回开启。</summary>
        private void RestorePauseOptionIfNeeded()
        {
            if (savedPauseWhenOutOfFocus == null && Game1.options != null
                && Helper.Data.ReadGlobalData<PauseOptionData>(PauseOptionKey)?.RestorePauseWhenOutOfFocus == true)
                Game1.options.pauseWhenOutOfFocus = true;
        }

        private void OnSavedPauseOption()
        {
            // 这次存档写进去的已经是原值，标记可以清掉了
            if (savedPauseWhenOutOfFocus == null)
                Helper.Data.WriteGlobalData<PauseOptionData>(PauseOptionKey, null);
        }

        /// <summary>联机时把别人说的话记下来，告诉 AI。打不上补丁只是听不到聊天，不影响别的。</summary>
        private ChatInput chatInput;
        private volatile bool modeAnnouncePending;

        private void PatchChat()
        {
            try
            {
                new Harmony("Darian.BlindWhaleFarmer").Patch(
                    AccessTools.Method(typeof(ChatBox), nameof(ChatBox.receiveChatMessage)),
                    postfix: new HarmonyMethod(typeof(ModEntry), nameof(AfterChatMessage)));
            }
            catch (Exception ex)
            {
                Monitor.Log("聊天补丁失败，AI 听不到游戏里的聊天：" + ex, LogLevel.Warn);
            }
        }

        private static void AfterChatMessage(long sourceFarmer, int chatKind, string message) =>
            GameActions.OnChatMessage(sourceFarmer, chatKind, message);

        /// <summary>启动阶段的步骤只写进 SMAPI 日志文件：卡在黑屏时，看最后一行就知道停在哪一步。</summary>
        private void LogStartup(string step) => Monitor.Log("启动步骤：" + step, LogLevel.Trace);

        /// <summary>标题画面前几帧的计数，记满 60 帧后不再写。</summary>
        private int startupTicks;

        /// <summary>
        /// SMAPI 4.2.0 之前，出货结算界面从打开到关掉都算“正在存档”，不发 UpdateTicked（4.2.0 起只在真正写存档时不发）：
        /// 自动确认跑不到，AI 的请求也全排着队，画面一直停到有人手动点 OK。这种版本要改用 UnvalidatedUpdateTicked。
        /// </summary>
        internal static bool SmapiMutesShippingMenu(Version smapi) => smapi < new Version(4, 2);

        /// <summary>旧版 SMAPI 上每帧调用，只点结算界面的 OK，存档过程中别的都不碰。</summary>
        private void ConfirmShippingOnOldSmapi()
        {
            if (Context.ScreenId == 0 && Config.AutoConfirmNightMenus && Game1.activeClickableMenu is StardewValley.Menus.ShippingMenu
                && (Agent.Running || (McpPlaying && !PlayerInControl) || MainThread.IsBusy))
                Actions.AutoConfirmNightMenus();
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            if (startupTicks >= 60)
            {
                UpdateMain(e);
                return;
            }
            startupTicks++;
            if (startupTicks == 1)
                LogStartup("第 1 帧开始");
            UpdateMain(e);
            if (startupTicks is 1 or 2 or 60)
                LogStartup($"第 {startupTicks} 帧结束");
        }

        private void UpdateMain(UpdateTickedEventArgs e)
        {
            // 本地分屏时 SMAPI 会为每个分屏触发 UpdateTicked，模组只驱动主屏幕（ScreenId == 0），避免与副屏玩家状态串帧。
            if (Context.ScreenId != 0)
                return;
            bool ready = Context.IsWorldReady;
            if (ready)
                CurrentStamp = Util.Stamp();
            GameActions.WatchNightEvent();
            Coop?.Tick(ready, e.Ticks);

            // 玩家接管时 AI 可能还在发（会被拒绝的）请求，不算在玩：不冻结时间、不后台运行
            bool mcpPlaying = McpPlaying && !PlayerInControl;
            UpdateIdlePause(ready, mcpPlaying);

            if (chatInput.TakeLine() is string said && ready && Context.IsMultiplayer)
                Game1.chatBox?.textBoxEnter(said);
            if (modeAnnouncePending && ready)
            {
                modeAnnouncePending = false;
                if (Context.IsMultiplayer)
                    GameActions.AnnounceMode("玩家在 DSH 设置里");
            }

            if (ready)
            {
                GameActions.PollOnlinePlayers();
                Observer.SampleScreen();
                if (e.IsMultipleOf(15))
                    GameActions.WarmVillagerSchedules();
            }
            if (MainThread.IsIdleRunning && (!ready || PlayerInControl || Agent.IsThinking || mcpPlaying || GameActions.ChatWantsAttention() || !GameActions.IsSafeForSocialBehavior(Game1.currentLocation, allowWarping: true)))
                MainThread.CancelIdle(haltPlayer: ready);
            MainThread.Tick(ready);
            DateTime lastActivityUtc = MainThread.LastActivityEndedUtc;
            if (Mcp != null && Mcp.LastActivityUtc > lastActivityUtc)
                lastActivityUtc = Mcp.LastActivityUtc;
            if (ready && e.IsMultipleOf(60) && GameActions.ShouldStartIdleFollow(
                Config.IdleFollowEnabled,
                GameActions.HasOtherOnlinePlayers(),
                PlayerInControl,
                Agent.Running || (Mcp != null && Mcp.EverActive),
                MainThread.IsBusy,
                MainThread.IsIdleRunning,
                Agent.IsThinking || mcpPlaying,
                GameActions.ChatWantsAttention(),
                GameActions.IsSafeForSocialBehavior(Game1.currentLocation),
                Config.IdleFollowIntervalSeconds,
                DateTime.UtcNow,
                lastActivityUtc))
            {
                MainThread.StartIdle(() => Actions.IdleFollow(Config.IdleFollowDurationSeconds));
            }
            if (ready)
            {
                FishingAssist.ChaseTreasure = Config.FishTreasure;
                FishingAssist.Tick(MainThread.IsBusy);
            }

            // 内置 AI 玩到本次时长上限就自己停下（MCP 客户端那边靠工具的拒绝信息收尾）
            if (ready && Agent.Running && !MainThread.IsBusy && e.IsMultipleOf(60) && Session.Ended)
                Agent.Stop("本次游玩时间到了", onItsOwn: true);

            // 用 MCP 客户端玩时游戏窗口通常在后台；默认的“失去焦点时暂停”会让 Game1.Update 直接返回，人物走不动
            KeepRunningInBackground(ready && (Agent.Running || mcpPlaying || MainThread.IsBusy || MainThread.IsIdleRunning));
            // 剧情标记卡住（eventUp 还开着、却没有剧情/界面/切场景）时自己解开；只在 AI 玩的时候管，不碰玩家自己玩
            if (ready && (Agent.Running || mcpPlaying || MainThread.IsBusy))
            {
                Actions.RecoverStuckEvent(Monitor);
                // 剧情结束后人留在地图外面（坐标是负的、四周全空）时送回地图里
                Actions.RecoverOffMap(Monitor);
            }
            if (!ready || (!Agent.Running && !mcpPlaying))
            {
                SetTimeFrozen(false);
                return;
            }

            if (Config.AutoConfirmNightMenus)
                Actions.AutoConfirmNightMenus();

            // 模型思考时冻结时钟：内置 AI 在等回复，或者 MCP 客户端在两次调用之间思考；
            // AI 当联机主机且没有其他玩家在线时，原版 Game1.IsMultiplayer == false，isTimePaused 同样生效；有人加入时自动解除。
            bool thinking = Agent.Running ? Config.FreezeTimeWhileThinking && Agent.IsThinking
                                          : Config.McpFreezeTime && mcpPlaying;
            bool canFreeze = CanFreezeTimeWhenThinking(Context.IsMultiplayer, Game1.IsMasterGame, GameActions.HasOtherOnlinePlayers());
            // 美人鱼表演、深海潜艇的动画按游戏时钟走（shouldTimePass），冻住了表演永远不开、潜艇不下潜
            bool showRunning = Game1.currentLocation is StardewValley.Locations.MermaidHouse or StardewValley.Locations.Submarine;
            SetTimeFrozen(canFreeze && thinking && !MainThread.IsBusy && !showRunning);
        }

        /// <summary>纯逻辑：思考时是否允许冻结时钟（单人，或 AI 当联机主机且当前无其他玩家在线；对照 Game1.cs:1799,9291）。</summary>
        internal static bool CanFreezeTimeWhenThinking(bool isMultiplayer, bool isMasterGame, bool hasOtherOnlinePlayers) =>
            !isMultiplayer || (isMasterGame && !hasOtherOnlinePlayers);

        /// <summary>纯逻辑：AI 闲置停止时是否允许暂停游戏（单人用 Game1.paused，AI 当主机且无其他玩家在线时用 netWorldState.IsPaused）。</summary>
        internal static bool CanIdlePause(bool isMultiplayer, bool isMasterGame, bool hasOtherOnlinePlayers) =>
            !hasOtherOnlinePlayers && (!isMultiplayer || isMasterGame);

        private void ResetIdlePauseTracking()
        {
            mcpPauseArmed = agentWasRunning = agentPausePending = false;
        }

        // 普通 HTTP 请求可能先回复、动作继续跑。超时那一帧若还忙，保留暂停请求到动作完成。
        // 重新收到请求就继续等；切换控制权、换档或有其他玩家时作废，不能事后补暂停。
        internal static (bool armed, bool pause) NextMcpIdlePause(bool armed, bool playing, bool eligible, bool busy)
        {
            if (!eligible)
                return (false, false);
            if (playing || busy)
                return (playing || armed, false);
            return (false, armed);
        }

        /// <summary>
        /// MCP 客户端停下（超过 McpIdleSeconds 没有调用：模型出错结束了回合、断开、或者想太久）时暂停游戏。
        /// 单人用 Game1.paused；AI 当联机主机且无其他玩家在线时用 netWorldState.IsPaused（同原版 /pause，保持联机监听以便玩家随时加入）。
        /// AI 再次调用、有其他玩家加入、或玩家按任意键时自动继续。
        /// </summary>
        private void UpdateIdlePause(bool ready, bool mcpPlaying)
        {
            // 内置 AI 自己停下（连续请求失败、出错、玩够时间）也算“AI 停了”；玩家按键让它停的不算，人就在电脑前
            // 停下的那一帧手上的动作可能还在收尾（MainThread.IsBusy），所以先记着，等能暂停时再暂停
            bool running = Agent.Running;
            if (agentWasRunning && !running && Agent.StoppedOnItsOwn)
                agentPausePending = true;
            agentWasRunning = running;
            bool hasOthers = ready && GameActions.HasOtherOnlinePlayers();
            if (pausedByUs && (!ready || mcpPlaying || running || PlayerInControl || hasOthers))
                SetIdlePaused(false);
            bool eligible = ready && Config.PauseWhenAiStops && !PlayerInControl && !running
                && CanIdlePause(Context.IsMultiplayer, Game1.IsMasterGame, hasOthers)
                && !Game1.paused && !Game1.HostPaused;
            if (!eligible || mcpPlaying)
                agentPausePending = false;
            bool busy = MainThread.IsBusy;
            (mcpPauseArmed, bool pauseMcp) = NextMcpIdlePause(mcpPauseArmed, mcpPlaying, eligible, busy);
            if (pauseMcp || (agentPausePending && !busy))
            {
                SetIdlePaused(true, agentPausePending ? "内置 AI 停下了" : $"MCP 客户端 {Config.McpIdleSeconds} 秒没有动作");
                agentPausePending = false;
            }
        }

        /// <summary>
        /// 接管：中止 AI 正在执行的动作（比如卡住的下矿），停下内置 AI，之后 AI 的游戏动作都会被拒绝，玩家自己操作。
        /// 交还：AI 下次调用就能继续玩。
        /// </summary>
        private void SetPlayerInControl(bool inControl)
        {
            PlayerInControl = inControl;
            ResetIdlePauseTracking();
            if (inControl)
            {
                MainThread.CancelIdle(haltPlayer: true);
                MainThread.CancelCurrent($"玩家按 {Config.TakeOverKey} 接管了游戏，动作已中止");
                if (Agent.Running)
                    Agent.Stop($"玩家按 {Config.TakeOverKey} 接管了游戏");
                SetTimeFrozen(false);
                Game1.player.CanMove = true;
                Hud.SetStatus($"你接管了游戏，AI 的动作会被拒绝。再按 {Config.TakeOverKey} 交还给 AI");
                Monitor.Log($"玩家按 {Config.TakeOverKey} 接管了游戏，已中止 AI 的动作。", LogLevel.Info);
            }
            else
            {
                Hud.SetStatus("");
                Monitor.Log($"玩家按 {Config.TakeOverKey} 把游戏交还给 AI。", LogLevel.Info);
            }
        }

        private void SetIdlePaused(bool paused, string why = null)
        {
            if (Context.IsMultiplayer)
            {
                if (Game1.IsMasterGame && Game1.netWorldState?.Value != null)
                    Game1.netWorldState.Value.IsPaused = paused;
            }
            else
            {
                Game1.paused = paused;
            }
            pausedByUs = paused;
            Hud.SetStatus(paused ? "AI 停下了，游戏已暂停。按任意键接手，或让 AI 继续" : "");
            if (paused)
                Monitor.Log($"{why}，已暂停游戏（按任意键继续）。", LogLevel.Info);
        }

        /// <summary>
        /// 用游戏自己的 Game1.isTimePaused 暂停时钟（shouldTimePass 会返回 false，时钟计数不再累加）。
        /// 单人模式以及 AI 当联机主机且无其他玩家在线时有效；有其他玩家在线时自动解除。
        /// </summary>
        private void SetTimeFrozen(bool frozen)
        {
            if (frozen == timeFrozenByUs)
                return;
            if (frozen && (!CanFreezeTimeWhenThinking(Context.IsMultiplayer, Game1.IsMasterGame, GameActions.HasOtherOnlinePlayers()) || Game1.isTimePaused))
                return;
            Game1.isTimePaused = frozen;
            timeFrozenByUs = frozen;
        }

        private void DrawHud(SpriteBatch b)
        {
            if (Context.ScreenId != 0 || !Config.ShowHud || !Context.IsWorldReady)
                return;
            try
            {
                bool mcp = !Agent.Running && McpPlaying && !PlayerInControl;
                // 联机时 SetTimeFrozen 什么都不做，时间照走：HUD 只在真冻住了的时候说“时间已冻结”
                Hud.Draw(b, Agent.Running || mcp, Agent.IsThinking || (mcp && !MainThread.IsBusy), mcp, timeFrozenByUs, Config);
            }
            catch (Exception ex)
            {
                Monitor.LogOnce("HUD 绘制失败：" + ex.Message, LogLevel.Warn);
            }
        }
    }

    /// <summary>屏幕上的小面板（默认在左上角）：显示 AI 状态、想法和当前动作。</summary>
    internal sealed class Hud
    {
        private readonly object sync = new();
        private string status = "";
        private string thought = "";
        private string action = "";
        private string lastAction = "";
        private HashSet<char> glyphs;
        private SpriteFont glyphsFont;

        public void SetStatus(string s)
        {
            lock (sync)
                status = s;
        }

        public void SetThought(string s)
        {
            lock (sync)
                thought = s;
        }

        public void SetAction(string s)
        {
            lock (sync)
            {
                action = s ?? "";
                if (!string.IsNullOrWhiteSpace(action))
                    lastAction = action;
            }
        }

        /// <summary>HUD 动作行：动作结束到下一动作之间的空窗期保留上次动作名并显示“思考中…”，避免空白。</summary>
        internal static string FormatActionLine(string currentAction, string previousAction, bool thinking)
        {
            if (!string.IsNullOrWhiteSpace(currentAction))
                return currentAction;
            if (!string.IsNullOrWhiteSpace(previousAction))
                return thinking ? $"上次：{previousAction}（思考中…）" : $"上次：{previousAction}（等待下一步…）";
            return thinking ? "思考中…" : "空闲";
        }

        /// <summary>HUD 第一行：MCP 思考时只有真的冻住了时间才说“时间已冻结”（联机时冻不了，以前照样这么写）。</summary>
        internal static string McpStatusLine(bool thinking, bool timeFrozen) =>
            !thinking ? "[MCP 客户端操作中]"
            : timeFrozen ? "[MCP 客户端思考中，时间已冻结]"
            : "[MCP 客户端思考中，时间照常走]";

        /// <summary>面板左上角的坐标：百分比 0 贴左/上边，100 贴右/下边，都留 8 像素；放不下就贴左/上边。</summary>
        internal static Point PanelPosition(int viewWidth, int viewHeight, int width, int height, int percentX, int percentY)
        {
            const int margin = 8;
            static int At(int view, int size, int percent) =>
                margin + Math.Max(0, view - size - margin * 2) * Math.Clamp(percent, 0, 100) / 100;
            return new Point(At(viewWidth, width, percentX), At(viewHeight, height, percentY));
        }

        public void Draw(SpriteBatch b, bool running, bool thinking, bool viaMcp, bool timeFrozen, ModConfig config)
        {
            string s, t, a, prev;
            lock (sync)
            {
                s = status;
                t = thought;
                a = action;
                prev = lastAction;
            }
            if (!running && string.IsNullOrEmpty(s))
                return;

            var font = Game1.smallFont;
            LoadGlyphs(font);
            const int width = 520;
            var lines = new List<string>();
            if (viaMcp)
                lines.Add(McpStatusLine(thinking, timeFrozen));
            else
                lines.Add((running ? (thinking ? "[AI 思考中] " : "[AI 运行中] ") : "[AI 已停止] ") + s);
            if (running)
            {
                lines.AddRange(Wrap(font, "想法：" + t, width - 24, 4));
                lines.AddRange(Wrap(font, "动作：" + FormatActionLine(a, prev, thinking), width - 24, 2));
            }

            float lineH = font.LineSpacing;
            int height = (int)(lines.Count * lineH) + 20;
            var (x, y) = PanelPosition(Game1.uiViewport.Width, Game1.uiViewport.Height, width, height, config.HudX, config.HudY);
            // 矿洞/火山地牢的层数画在左上角（titleSafeArea.Left+16, Top+16，字高 SpriteText.getHeightOfString），HUD 往下让开，别盖住它
            try
            {
                if (Game1.currentLocation is StardewValley.Locations.MineShaft || Game1.currentLocation is StardewValley.Locations.VolcanoDungeon)
                {
                    var safe = StardewValley.Extensions.FrameworkExtensions.GetTitleSafeArea(Game1.game1.GraphicsDevice.Viewport);
                    // 面板挪到右边就不会盖住层数，不用让
                    if (x < safe.Left + 16 + StardewValley.BellsAndWhistles.SpriteText.getWidthOfString("0000"))
                        y = Math.Max(y, safe.Top + 16 + StardewValley.BellsAndWhistles.SpriteText.getHeightOfString("0") + 12);
                }
            }
            catch
            {
                // 取不到就保持原位
            }
            IClickableMenu.drawTextureBox(b, Game1.menuTexture, new Rectangle(0, 256, 60, 60), x, y, width, height, Color.White * Math.Clamp(config.HudBackgroundOpacity, 0f, 1f), 1f, false);
            float cy = y + 10;
            foreach (var line in lines)
            {
                b.DrawString(font, Sanitize(line), new Vector2(x + 12, cy), Game1.textColor * Math.Clamp(config.HudOpacity, 0f, 1f));
                cy += lineH;
            }
        }

        /// <summary>标题画面顶上的提示框（一键联机用）：居中，最多几行。</summary>
        internal void DrawBanner(SpriteBatch b, IEnumerable<string> texts)
        {
            var font = Game1.smallFont;
            LoadGlyphs(font);
            // 标题画面不跟着界面缩放放大，大屏幕上按宽度放大一点，不然字太小看不见
            float scale = Math.Clamp(Game1.uiViewport.Width / 1280f, 1f, 2f);
            int max = (int)(Math.Min(900 * scale, Game1.uiViewport.Width - 80) / scale);
            var lines = texts.Where(t => !string.IsNullOrWhiteSpace(t)).SelectMany(t => Wrap(font, t, max, 3)).ToList();
            if (lines.Count == 0)
                return;
            float lineH = font.LineSpacing * scale;
            int width = (int)(lines.Max(l => font.MeasureString(l).X) * scale) + 48;
            int height = (int)(lines.Count * lineH) + 32;
            int x = (Game1.uiViewport.Width - width) / 2, y = 12;
            IClickableMenu.drawTextureBox(b, Game1.menuTexture, new Rectangle(0, 256, 60, 60), x, y, width, height, Color.White, 1f, false);
            for (int i = 0; i < lines.Count; i++)
                b.DrawString(font, lines[i], new Vector2(x + 24, y + 16 + i * lineH), Game1.textColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 1f);
        }

        /// <summary>切换语言会换字体，字符表跟着重读。</summary>
        private void LoadGlyphs(SpriteFont font)
        {
            if (glyphsFont == font)
                return;
            glyphs = new HashSet<char>(font.Characters);
            glyphsFont = font;
        }

        /// <summary>去掉当前字体里没有的字符（英文版游戏字体不含中文，会崩溃）。</summary>
        private string Sanitize(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
                sb.Append(glyphs.Contains(c) ? c : (c < 128 ? ' ' : '?'));
            return sb.ToString();
        }

        private IEnumerable<string> Wrap(SpriteFont font, string text, int maxWidth, int maxLines)
        {
            text = Sanitize((text ?? "").Replace("\r", "").Replace("\n", " "));
            var result = new List<string>();
            var cur = new StringBuilder();
            foreach (char c in text)
            {
                cur.Append(c);
                if (font.MeasureString(cur).X > maxWidth)
                {
                    cur.Length--;
                    result.Add(cur.ToString());
                    cur.Clear();
                    cur.Append(c);
                    if (result.Count >= maxLines)
                        break;
                }
            }
            if (result.Count < maxLines && cur.Length > 0)
                result.Add(cur.ToString());
            else if (result.Count >= maxLines)
                result[maxLines - 1] = result[maxLines - 1].TrimEnd() + "…";
            return result;
        }
    }
}
