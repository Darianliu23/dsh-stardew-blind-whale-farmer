using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network;

namespace BlindWhaleFarmer
{
    /// <summary>一键联机时这个游戏窗口归谁：平时打开的窗口是 None。</summary>
    internal enum CoopRole
    {
        None,
        /// <summary>玩家自己的窗口：照平时读档，读完自动开成联机主机。</summary>
        Player,
        /// <summary>AI 的窗口：在标题画面等玩家的农场开好，自己加入。</summary>
        Ai
    }

    /// <summary>
    /// 一键联机（同一台电脑开两个窗口）。DSH 插件开窗口时用环境变量告诉模组归谁、听哪个端口（不写进 config.json）；
    /// AI 的窗口一直用插件设置里的端口，玩家的窗口挪到旁边的端口，所以 DSH 不用改设置、不用重启。
    /// 除了 <see cref="Status"/>，都只在主线程上用。
    /// </summary>
    internal sealed class CoopLink
    {
        internal const string PortVariable = "BWF_MCP_PORT";
        internal const string RoleVariable = "BWF_COOP_ROLE";
        internal const string PeerVariable = "BWF_COOP_PEER";

        /// <summary>AI 可以加入的一个角色（农场工人）。Locked：绑着别的 Steam/GOG 账号。</summary>
        internal readonly record struct Slot(long Id, string Name, bool Customized, bool Locked);

        /// <summary>选角色的结果：Index 小于 0 时 Problem 说明为什么选不了；NeedChoice 表示要玩家来定。</summary>
        internal readonly record struct SlotPick(int Index, string Problem, bool NeedChoice);

        private sealed class CoopData
        {
            /// <summary>AI 用过的农场工人（UniqueMultiplayerID），下次还用它。</summary>
            public List<long> AiFarmhands { get; set; } = new();
        }

        private static readonly string DataFile = Path.Combine("data", "coop.json");
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

        private readonly ModEntry mod;
        private readonly CoopData data;

        /// <summary>玩家窗口的端口（AI 窗口用它问农场开好没有）。</summary>
        private int peerPort;
        /// <summary>玩家点名要用的角色 / 新角色的名字，用过就清掉。</summary>
        private string wantedFarmhand = "", newName = "";

        private string state = "", message = "";
        private string[] choices = Array.Empty<string>();
        private FarmhandMenu menu;
        private int activations;
        private DateTime nextPoll = DateTime.MinValue, nextConnect = DateTime.MinValue;
        private Task<string> poll;
        private int joinedTicks, creatorTicks, creatorTries;
        private Options unpausedOptions;
        private bool hostChecked, cabinHintShown;
        private int hostTicks;

        internal CoopRole Role { get; private set; }

        /// <summary>给 /coop 看的状态（JSON 文字），主线程定时刷新，别的线程直接读。读档时主线程没空，读到的是上一次的。</summary>
        internal volatile string Status = "{}";

        internal CoopLink(ModEntry mod)
        {
            this.mod = mod;
            Role = ParseRole(Environment.GetEnvironmentVariable(RoleVariable));
            peerPort = ParsePort(Environment.GetEnvironmentVariable(PeerVariable)) ?? 0;
            try
            {
                data = mod.Helper.Data.ReadJsonFile<CoopData>(DataFile) ?? new CoopData();
            }
            catch
            {
                data = new CoopData();
            }
            data.AiFarmhands ??= new List<long>();
        }

        internal static CoopRole ParseRole(string s) => (s ?? "").Trim().ToLowerInvariant() switch
        {
            "player" => CoopRole.Player,
            "ai" => CoopRole.Ai,
            _ => CoopRole.None
        };

        internal static int? ParsePort(string s) => int.TryParse(s, out int p) && p is > 0 and < 65536 ? p : null;

        /// <summary>
        /// 纯逻辑：AI 用哪个角色。点名的优先；其次是她以前用过的；都没有时，只有空白角色就新建一个。
        /// 已经有别的角色、又不知道是谁的，不乱用，让玩家来定。
        /// </summary>
        internal static SlotPick PickSlot(IReadOnlyList<Slot> slots, ICollection<long> remembered, string farmhand, string newName)
        {
            var open = Enumerable.Range(0, slots.Count).Where(i => !slots[i].Locked).ToList();
            var named = open.Where(i => slots[i].Customized).ToList();
            int blank = open.Where(i => !slots[i].Customized).DefaultIfEmpty(-1).First();
            string names = string.Join("、", named.Select(i => slots[i].Name));
            if (open.Count == 0)
                return new SlotPick(-1, NoCabin, false);
            if (!string.IsNullOrWhiteSpace(newName))
            {
                // 同名的角色已经有了就用它：反复点名“新建”时别每次都占一间小屋
                int same = named.Where(i => slots[i].Name.Equals(newName.Trim(), StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(-1).First();
                if (same >= 0)
                    return new SlotPick(same, null, false);
                return blank >= 0
                    ? new SlotPick(blank, null, false)
                    : new SlotPick(-1, $"没有空的联机小屋可以新建角色“{newName.Trim()}”：先请罗宾再建一间，或者用已有的角色：{names}", true);
            }
            if (!string.IsNullOrWhiteSpace(farmhand))
            {
                string want = farmhand.Trim();
                var hits = named.Where(i => slots[i].Name.Equals(want, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 0)
                    hits = named.Where(i => slots[i].Name.Contains(want, StringComparison.OrdinalIgnoreCase)).ToList();
                if (hits.Count == 1)
                    return new SlotPick(hits[0], null, false);
                return new SlotPick(-1, hits.Count > 1
                    ? $"有好几个角色叫“{want}”：{string.Join("、", hits.Select(i => slots[i].Name))}，在 AI 的窗口里点一个"
                    : $"没有空闲的角色叫“{want}”。" + (named.Count > 0 ? "现在空闲的角色：" + names : "现在只有还没建角色的空小屋，可以新建一个"), true);
            }
            int known = named.Where(i => remembered.Contains(slots[i].Id)).DefaultIfEmpty(-1).First();
            if (known >= 0)
                return new SlotPick(known, null, false);
            if (named.Count == 0)
                return new SlotPick(blank, null, false);
            return new SlotPick(-1, $"农场上已经有角色：{names}，不知道哪个是给 AI 用的。在 AI 的窗口里点一个"
                + (blank >= 0 ? "（点“新的农场工人”就是新建）" : "") + "，选过一次以后就记住了", true);
        }

        internal const string CabinsBusy = "联机小屋都有人在用。AI 的窗口刚关过的话，等十几秒就空出来了；不是的话请罗宾再建一间";
        internal const string NoCabin = "农场上没有空的联机小屋：请罗宾建一间（木匠铺里的“小屋”），建好后 AI 会自己进来";

        /// <summary>新角色的名字：去掉控制字符和方括号（游戏会把 [编号] 当成物品彩蛋），最多 12 个字。</summary>
        internal static string CleanName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "")
                if (!char.IsControl(c) && c != '[' && c != ']')
                    sb.Append(c);
            string s = sb.ToString().Trim();
            return s.Length > 12 ? s.Substring(0, char.IsHighSurrogate(s[11]) ? 11 : 12).Trim() : s;
        }

        /// <summary>纯逻辑：AI 的窗口看玩家窗口的状态，能不能加入了。能就返回 null，不能返回在等什么。</summary>
        internal static string WhyNotJoin(JsonNode host)
        {
            if (host is not JsonObject)
                return "在等你的游戏窗口打开";
            if (host["screen"]?.GetValue<string>() != "world")
                return "在等你在自己的窗口里读档";
            if (host["main"]?.GetValue<bool>() != true)
                return "你的窗口现在是别人农场的客人，AI 只能加入你自己当主人的农场";
            if (host["hosting"]?.GetValue<bool>() != true)
                return "你的农场正在切换成联机";
            if (host["freeSlots"]?.GetValue<int>() > 0)
                return null;
            return host["online"]?.GetValue<int>() > 1 ? CabinsBusy : NoCabin;
        }

        /// <summary>把这个窗口变成玩家的窗口（一键联机前它已经开着）。</summary>
        internal void BecomePlayer()
        {
            Role = CoopRole.Player;
            hostChecked = false;
            hostTicks = 0;
            RefreshStatus();
        }

        /// <summary>插件告诉 AI 的窗口：玩家的窗口在哪个端口，想用哪个角色。</summary>
        internal void Join(int peer, string farmhand, string name)
        {
            if (peer > 0)
                peerPort = peer;
            wantedFarmhand = (farmhand ?? "").Trim();
            newName = CleanName(name);
            activations = 0;
            nextPoll = nextConnect = DateTime.MinValue;
            if (!Context.IsWorldReady)
                Say("waiting", "正在找你的农场");
            RefreshStatus();
        }

        /// <summary>在标题画面，而且启动语言已经应用好了（之前加入会是英文界面）。</summary>
        private static bool AtTitle =>
            Game1.activeClickableMenu is TitleMenu && TitleMenu.ticksUntilLanguageLoad < 0;

        private void Say(string newState, string text, string[] options = null)
        {
            if (state != newState || message != text)
                mod.Monitor.Log($"一键联机：{text}", LogLevel.Info);
            state = newState;
            message = text;
            choices = options ?? Array.Empty<string>();
        }

        internal void Tick(bool ready, uint ticks)
        {
            try
            {
                if (Role == CoopRole.Player)
                    TickPlayer(ready);
                else if (Role == CoopRole.Ai)
                    TickAi(ready);
            }
            catch (Exception ex)
            {
                mod.Monitor.LogOnce("一键联机出错：" + ex, LogLevel.Error);
                if (Role == CoopRole.Ai && !ready)
                {
                    Say("waiting", "加入时出错了，过几秒再试：" + ex.Message);
                    menu = null;
                    nextConnect = DateTime.UtcNow.AddSeconds(10);
                }
            }
            if (ticks % 20 == 0)
                RefreshStatus();
        }

        // ---------- 玩家的窗口 ----------

        private void TickPlayer(bool ready)
        {
            // 和“联机”菜单里选存档一样：读档一开始就改成主机，后面的加载按联机来
            if (!ready)
            {
                hostChecked = false;
                hostTicks = 0;
                if (Game1.multiplayerMode == 0 && Game1.gameMode == Game1.loadingMode && Game1.currentLoader != null)
                    Game1.multiplayerMode = Game1.multiplayerServer;
                return;
            }
            if (!Context.IsMainPlayer)
                return;
            if (!hostChecked)
            {
                hostChecked = true;
                cabinHintShown = false;
                // 已经按单人读好的存档：原版分屏加人时也是直接改这个值，服务器由游戏自己的更新开起来
                if (Game1.multiplayerMode == 0)
                    Game1.multiplayerMode = Game1.multiplayerServer;
                Game1.options.enableServer = true;
                Game1.options.ipConnectionsEnabled = true;
                mod.Monitor.Log("一键联机：你的农场已经开成联机，AI 会自己进来。", LogLevel.Info);
            }
            if (!cabinHintShown && ++hostTicks > 240 && Game1.activeClickableMenu == null && !Game1.eventUp)
            {
                cabinHintShown = true;
                if (!Game1.getOnlineFarmers().Any(f => !f.IsLocalPlayer) && FreeCabins() == 0)
                    Game1.addHUDMessage(new HUDMessage(CanShowChinese(Game1.smallFont) ? NoCabin : "No free cabin: ask Robin to build one, then the AI can join.", HUDMessage.error_type) { timeLeft = 12000f });
            }
        }

        /// <summary>主人不在线（或者还没有主人）的联机小屋有几间。</summary>
        private static int FreeCabins()
        {
            int n = 0;
            Utility.ForEachBuilding(b =>
            {
                if (b.GetIndoors() is Cabin c && (!c.HasOwner || !c.owner.isActive()))
                    n++;
                return true;
            });
            return n;
        }

        // ---------- AI 的窗口 ----------

        private void TickAi(bool ready)
        {
            // 这个窗口通常在后台，“失去焦点时暂停”会让标题画面停住、连不上；进了农场联机不受它影响，改回去
            if (!ready)
                KeepRunningInBackground();
            else if (unpausedOptions != null)
            {
                unpausedOptions.pauseWhenOutOfFocus = true;
                unpausedOptions = null;
            }

            if (Game1.activeClickableMenu is CharacterCustomization { source: CharacterCustomization.Source.NewFarmhand } creator)
            {
                CreateCharacter(creator);
                return;
            }
            if (ready)
            {
                menu = null;
                if (Context.IsMainPlayer)
                {
                    if (state != "own_save")
                        Say("own_save", "AI 的窗口自己读了存档，没有加入你的农场。要联机就让它回到标题画面");
                    return;
                }
                if (++joinedTicks == 60)
                    Joined();
                return;
            }
            joinedTicks = 0;
            creatorTicks = creatorTries = 0;
            if (!AtTitle)
                return;
            if (state is "" or "joined" or "own_save")
                Say("waiting", "正在找你的农场");

            if (menu != null)
            {
                TickMenu();
                return;
            }
            // 玩家的农场关了，原版会退回标题并弹“服务器已关闭连接”。没人来点它就一直占着，再也进不去，所以替它关掉
            if (TitleMenu.subMenu?.GetType() == typeof(ConfirmationDialog))
                TitleMenu.subMenu = null;
            if (Game1.gameMode != Game1.titleScreenGameMode || TitleMenu.subMenu != null)
                return;
            string wait = PollHost();
            if (wait != "")
            {
                if (wait != null)
                    Say(wait is NoCabin or CabinsBusy ? "no_cabin" : "waiting", wait);
                return;
            }
            if (DateTime.UtcNow < nextConnect)
                return;
            Say("connecting", "正在加入你的农场");
            var mp = mod.Helper.Reflection.GetField<Multiplayer>(typeof(Game1), "multiplayer").GetValue();
            menu = new FarmhandMenu(mp.InitClient(new LidgrenClient("127.0.0.1")));
            TitleMenu.subMenu = menu;
        }

        private void KeepRunningInBackground()
        {
            if (Game1.options is not { pauseWhenOutOfFocus: true } opts)
                return;
            opts.pauseWhenOutOfFocus = false;
            unpausedOptions = opts;
        }

        /// <summary>每 2 秒问一次玩家的窗口。空串：可以加入；null：还没有新消息；其他：在等什么。</summary>
        private string PollHost()
        {
            if (poll is { IsCompleted: true })
            {
                JsonNode host = null;
                try
                {
                    if (poll.Status == TaskStatus.RanToCompletion)
                        host = JsonNode.Parse(poll.Result);
                }
                catch
                {
                    // 回的不是 JSON：当成没开
                }
                poll = null;
                return WhyNotJoin(host) ?? "";
            }
            if (poll == null && DateTime.UtcNow >= nextPoll)
            {
                nextPoll = DateTime.UtcNow.AddSeconds(2);
                int port = peerPort;
                poll = port > 0 ? Http.GetStringAsync($"http://127.0.0.1:{port}/coop") : Task.FromResult("null");
            }
            return null;
        }

        private void Retry(string why, int seconds)
        {
            menu = null;
            if (TitleMenu.subMenu is FarmhandMenu)
                TitleMenu.subMenu = null;
            nextConnect = DateTime.UtcNow.AddSeconds(seconds);
            Say("waiting", why);
        }

        private void TickMenu()
        {
            if (TitleMenu.subMenu != menu)
            {
                // 玩家按了返回，或者连接断了游戏自己关的
                Retry("没连上，过几秒再试", 6);
                return;
            }
            if (menu.client == null || menu.client.timedOut)
            {
                Retry("没连上你的农场，过几秒再试", 4);
                return;
            }
            if (menu.approvingFarmhand || menu.gettingFarmhands)
            {
                if (!string.IsNullOrEmpty(menu.client.connectionMessage))
                    Say("connecting", "你的农场正忙（剧情、节日或者正在过夜），等一下就进去");
                else if (menu.approvingFarmhand)
                    Say("connecting", "正在进入你的农场");
                return;
            }
            var list = mod.Helper.Reflection.GetField<List<LoadGameMenu.MenuSlot>>(menu, "menuSlots").GetValue();
            var farmhands = list.OfType<FarmhandMenu.FarmhandSlot>().ToList();
            if (farmhands.Count == 0)
            {
                Retry(NoCabin, 10);
                return;
            }
            var slots = farmhands.Select(s => new Slot(s.Farmer.UniqueMultiplayerID, s.Farmer.Name ?? "", s.Farmer.isCustomized.Value, s.BelongsToAnotherPlayer())).ToList();
            var pick = PickSlot(slots, data.AiFarmhands, wantedFarmhand, newName);
            if (pick.Index < 0)
            {
                // 名单留在屏幕上，玩家直接点也行
                if (pick.NeedChoice)
                    Say("choose", pick.Problem, slots.Where(s => s.Customized && !s.Locked).Select(s => s.Name).ToArray());
                else
                    Retry(pick.Problem, 10);
                return;
            }
            if (++activations > 5)
            {
                Say("choose", "你的农场一直不让这个角色进来。看看联机设置里是不是关了“允许新建农场工人”，或者在 AI 的窗口里换一个角色点",
                    slots.Where(s => s.Customized && !s.Locked).Select(s => s.Name).ToArray());
                return;
            }
            Say("connecting", "正在进入你的农场" + (slots[pick.Index].Customized ? "，角色是 " + slots[pick.Index].Name : "，新建一个角色"));
            farmhands[pick.Index].Activate();
            // 选角色时游戏把设置重置成默认，“失去焦点时暂停”又开了；加载期间 SMAPI 不触发每帧事件，不马上改掉，后台的窗口就卡在加载里
            KeepRunningInBackground();
        }

        /// <summary>新的农场工人要先建角色：填上名字和最喜欢的东西，按确定。外观用默认的，以后可以在游戏里改。</summary>
        private void CreateCharacter(CharacterCustomization creator)
        {
            if (++creatorTicks % 60 != 0 || creatorTries >= 3)
                return;
            creatorTries++;
            bool zh = LocalizedContentManager.CurrentLanguageCode == LocalizedContentManager.LanguageCode.zh;
            string name = newName.Length > 0 ? newName : zh ? "大肥鱼" : "Whale";
            string favorite = zh ? "白饭" : "Rice";
            var reflection = mod.Helper.Reflection;
            reflection.GetField<TextBox>(creator, "nameBox").GetValue().Text = name;
            reflection.GetField<TextBox>(creator, "favThingBox").GetValue().Text = favorite;
            Game1.player.Name = name;
            Game1.player.favoriteThing.Value = favorite;
            if (string.IsNullOrEmpty(Game1.player.farmName.Value))
                Game1.player.farmName.Value = Game1.MasterPlayer.farmName.Value;
            reflection.GetMethod(creator, "optionButtonClick").Invoke("OK");
            if (Game1.activeClickableMenu == creator && creatorTries >= 3)
                Say("choose", "新角色没建成，请在 AI 的窗口里点一下确定");
        }

        private void Joined()
        {
            long id = Game1.player.UniqueMultiplayerID;
            if (!data.AiFarmhands.Contains(id))
            {
                data.AiFarmhands.Add(id);
                try
                {
                    mod.Helper.Data.WriteJsonFile(DataFile, data);
                }
                catch (Exception ex)
                {
                    mod.Monitor.Log("记不下 AI 用的角色：" + ex.Message, LogLevel.Warn);
                }
            }
            wantedFarmhand = newName = "";
            activations = 0;
            Say("joined", $"已经进入你的农场，角色是 {Game1.player.Name}");
        }

        // ---------- 状态和提示 ----------

        /// <summary>AI 在自己的联机窗口里、还没进农场时要知道的事；别的窗口返回 null。</summary>
        internal string TitleNote() => Role != CoopRole.Ai ? null
            : $"这是一键联机时你的窗口，会自己加入玩家的农场，不要自己读档。给玩家看的提示是：“{(message.Length > 0 ? message : "刚打开")}”。"
                + "把它告诉玩家，等玩家弄好再用 get_state 看。玩家不想联机了、要你自己玩，就请玩家关掉这个窗口再重新开游戏";

        internal void RefreshStatus()
        {
            bool ready = Context.IsWorldReady;
            bool main = ready && Context.IsMainPlayer;
            Status = new JsonObject
            {
                ["role"] = Role.ToString().ToLowerInvariant(),
                ["port"] = mod.EffectivePort,
                ["screen"] = ready ? "world" : AtTitle && Game1.gameMode == Game1.titleScreenGameMode ? "title" : "loading",
                ["main"] = main,
                ["hosting"] = main && Game1.multiplayerMode == Game1.multiplayerServer && Game1.server != null,
                ["freeSlots"] = main ? FreeCabins() : 0,
                ["online"] = ready ? Game1.getOnlineFarmers().Count : 0,
                ["player"] = ready ? Game1.player.Name : "",
                ["farm"] = ready ? Game1.MasterPlayer?.farmName.Value ?? "" : "",
                ["agentRunning"] = mod.Agent?.Running == true,
                ["state"] = state,
                ["message"] = message,
                ["choices"] = new JsonArray(choices.Select(c => (JsonNode)c).ToArray())
            }.ToJsonString();
        }

        private static bool CanShowChinese(SpriteFont font) => font?.Characters.Contains('的') == true;

        /// <summary>标题画面上的提示：两个窗口长得一样，说清楚哪个是谁的、接下来做什么。</summary>
        internal void DrawBanner(SpriteBatch b)
        {
            if (Role == CoopRole.None || Context.IsWorldReady || !AtTitle)
                return;
            bool zh = CanShowChinese(Game1.smallFont);
            var lines = Role == CoopRole.Player
                ? zh ? new[] { "【你的窗口】照平时那样读档就行，读好后大肥鱼会自己进来。" }
                     : new[] { "[Your window] Load your save as usual. The AI will join by itself." }
                : zh ? new[] { state == "choose" ? "【大肥鱼的窗口】" : "【大肥鱼的窗口】不用管它，放到后面就行，别关。", message }
                     : new[] { "[AI window] Leave it open in the background.", state == "choose" ? "Please click the farmhand the AI should use." : "" };
            mod.Hud.DrawBanner(b, lines);
        }
    }
}
