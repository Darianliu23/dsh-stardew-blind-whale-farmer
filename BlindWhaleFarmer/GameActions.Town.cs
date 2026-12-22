using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Extensions;
using StardewValley.GameData.Buildings;
using StardewValley.Menus;
using StardewValley.TerrainFeatures;
using StardewValley.TokenizableStrings;
using StardewValley.Tools;
using SObject = StardewValley.Object;
using xLocation = xTile.Dimensions.Location;

namespace BlindWhaleFarmer
{
    /// <summary>镇上的服务：工具升级（Clint）、告示板任务、买动物（Marnie）、建造和升级房子（Robin）。</summary>
    internal sealed partial class GameActions
    {
        /// <summary>店主在柜台的时间：开门、关门（游戏时间）和休息日（星期几的英文缩写）。</summary>
        private static readonly Dictionary<string, (int open, int close, string[] daysOff, string name)> ShopHours = new()
        {
            ["Clint"] = (900, 1600, Array.Empty<string>(), "Clint 的铁匠铺"),
            ["Marnie"] = (900, 1600, new[] { "Mon", "Tue" }, "Marnie 的牧场"),
            ["Robin"] = (900, 1700, new[] { "Tue" }, "Robin 的木匠铺"),
        };

        private static readonly Dictionary<string, string> DayNames = new()
        {
            ["Mon"] = "周一", ["Tue"] = "周二", ["Wed"] = "周三", ["Thu"] = "周四", ["Fri"] = "周五", ["Sat"] = "周六", ["Sun"] = "周日"
        };

        internal readonly record struct ShopkeeperScheduleOutcome(
            bool OutBeforeArrival,
            int? LeavingAt,
            string LeavingTo,
            int? ReturnAt,
            bool AlreadyHeadingBack);

        internal static int AddGameMinutes(int time, int minutes)
        {
            int total = (time / 100) * 60 + (time % 100) + minutes;
            if (total < 0)
                total = 0;
            return (total / 60) * 100 + (total % 60);
        }

        internal static int GameMinutesBetween(int from, int to) =>
            ((to / 100) * 60 + (to % 100)) - ((from / 100) * 60 + (from % 100));

        /// <summary>
        /// 按店主当前所在地图和今天日程判断：到店/营业时店主会不会在柜台、如果不在是几点离开/去哪/下班前几点回来。
        /// 纯函数，供 ShopkeeperOut（出发前/到店后）和 ToolUpgradeStatus 共用。
        /// </summary>
        internal static ShopkeeperScheduleOutcome EvaluateShopkeeperSchedule(
            string shop,
            string currentLocation,
            int now,
            int open,
            int close,
            int walkMinutes,
            IReadOnlyList<(int time, string targetLocation)> schedule)
        {
            bool inShopNow = !string.IsNullOrEmpty(currentLocation)
                && currentLocation.Equals(shop, StringComparison.OrdinalIgnoreCase);

            if (schedule == null || schedule.Count == 0)
                return new ShopkeeperScheduleOutcome(!inShopNow, null, null, null, false);

            int arrive = AddGameMinutes(now, Math.Max(0, walkMinutes));
            int serviceTime = Math.Max(arrive, open);

            (int time, string target)? latestAtNow = null;
            (int time, string target)? latestAtService = null;
            foreach (var entry in schedule)
            {
                if (entry.time <= now && (latestAtNow == null || entry.time >= latestAtNow.Value.time))
                    latestAtNow = entry;
                if (entry.time <= serviceTime && (latestAtService == null || entry.time >= latestAtService.Value.time))
                    latestAtService = entry;
            }

            if (inShopNow)
            {
                if (latestAtService == null || shop.Equals(latestAtService.Value.target, StringComparison.OrdinalIgnoreCase))
                    return new ShopkeeperScheduleOutcome(false, null, null, null, false);

                int leaveTime = latestAtService.Value.time;
                int? returnAt = null;
                foreach (var entry in schedule)
                {
                    if (entry.time > leaveTime && entry.time < close
                        && shop.Equals(entry.targetLocation, StringComparison.OrdinalIgnoreCase)
                        && (returnAt == null || entry.time < returnAt.Value))
                        returnAt = entry.time;
                }
                return new ShopkeeperScheduleOutcome(true, leaveTime, latestAtService.Value.target, returnAt, false);
            }
            else
            {
                bool headingBack = latestAtNow != null && shop.Equals(latestAtNow.Value.target, StringComparison.OrdinalIgnoreCase);
                int? returnAt = null;
                foreach (var entry in schedule)
                {
                    if (entry.time > now && entry.time < close
                        && shop.Equals(entry.targetLocation, StringComparison.OrdinalIgnoreCase)
                        && (returnAt == null || entry.time < returnAt.Value))
                        returnAt = entry.time;
                }
                return new ShopkeeperScheduleOutcome(true, null, latestAtNow?.target, returnAt, headingBack);
            }
        }

        /// <summary>
        /// 村民正往 place 走吗：日程里最近一条（时间 ≤ now）就是去 place、人还没到；或者下一条去 place、leadMinutes 分钟内出发。
        /// 是就返回那条日程的时间，不是返回 null。日程时间是“出发”时间，走到地方还要一阵（碎影：帕姆 10:00 去巴士站，10:20 才能坐车；
        /// 格斯 12:00 去吧台，12:30 才到）。
        /// </summary>
        internal static int? HeadingToward(List<(int time, string targetLocation)> schedule, int now, string place, bool arrived, int leadMinutes = DoorWaitMinutes)
        {
            if (schedule == null || schedule.Count == 0 || arrived || string.IsNullOrEmpty(place))
                return null;
            var last = schedule.Where(e => e.time <= now).OrderByDescending(e => e.time).FirstOrDefault();
            if (last.targetLocation != null && place.Equals(last.targetLocation, StringComparison.OrdinalIgnoreCase))
                return last.time;
            var next = schedule.Where(e => e.time > now).OrderBy(e => e.time).FirstOrDefault();
            if (next.targetLocation != null && place.Equals(next.targetLocation, StringComparison.OrdinalIgnoreCase)
                && GameMinutesBetween(now, next.time) <= leadMinutes)
                return next.time;
            return null;
        }

        /// <summary>今天晚些时候（now 之后）第一次出发去 place 的日程时间，没有返回 null。</summary>
        internal static int? NextTripTo(List<(int time, string targetLocation)> schedule, int now, string place) =>
            schedule?.Where(e => e.time > now && place.Equals(e.targetLocation, StringComparison.OrdinalIgnoreCase))
                .Select(e => (int?)e.time).OrderBy(t => t).FirstOrDefault();

        /// <summary>原地等某个村民走到位（arrived 变真），最多等到 deadline；路人搭话关掉接着等（最多 3 次），剧情和别的界面停下。</summary>
        private IEnumerable<object> WaitForNpc(Func<bool> arrived, int deadline, string what, Outcome o)
        {
            int closed = 0;
            for (int t = 0; t < 60 * 600 && Game1.timeOfDay < deadline && !arrived(); t++)
            {
                if (!Game1.eventUp && Game1.activeClickableMenu is DialogueBox { isQuestion: false } chat && closed < 3)
                {
                    chat.exitThisMenu(false);
                    closed++;
                    continue;
                }
                if ((Game1.eventUp && Game1.CurrentEvent != null) || Game1.activeClickableMenu != null)
                {
                    o.Fail($"等{what}时被打断了（现在 {Util.TimeString(Game1.timeOfDay)}）：出现了剧情或界面，先处理它");
                    yield break;
                }
                yield return null;
            }
            if (arrived())
                o.Succeed();
            else
                o.Fail($"等到 {Util.TimeString(Game1.timeOfDay)}，{what}还是没到");
        }

        /// <summary>Data/Shops 里这家店的店主（跳过 Any/None 这类占位），找不到返回 null。</summary>
        internal static NPC ShopOwnerNpc(string shopId)
        {
            try
            {
                var owner = DataLoader.Shops(Game1.content)[shopId].Owners?.FirstOrDefault(x => x.Name is not ("AnyOrNone" or "Any" or "None"));
                return owner == null ? null : Game1.getCharacterFromName(owner.Name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>帕姆站在巴士站 (21,10) 才能坐车（原版 BusStop.answerDialogue 的判断）。</summary>
        internal static bool PamAtBus(NPC pam) =>
            pam?.currentLocation is StardewValley.Locations.BusStop && pam.TilePoint.X == 21 && pam.TilePoint.Y == 10;

        /// <summary>
        /// 坐巴士去沙漠前：帕姆还没站到驾驶位时，按她今天的日程决定等还是走。
        /// 正往站台走（或半小时内出发）就原地等她到（最多等出发后 1 小时）；不是就说清楚几点再来。看不到日程就交给游戏自己判断。
        /// </summary>
        private IEnumerable<object> WaitForBusDriver(Outcome o)
        {
            o.Succeed();
            if (Game1.netWorldState.Value.canDriveYourselfToday.Value)
                yield break;
            var pam = Game1.getCharacterFromName("Pam");
            if (pam == null || PamAtBus(pam))
                yield break;
            var schedule = ReadNpcSchedule(pam);
            if (schedule == null || schedule.Count == 0)
                yield break;
            int now = Game1.timeOfDay;
            if (HeadingToward(schedule, now, "BusStop", false) is int departed)
            {
                int deadline = AddGameMinutes(Math.Max(now, departed), 60);
                foreach (var s in WaitForNpc(() => PamAtBus(pam), deadline, "帕姆到巴士站台", o))
                    yield return s;
                if (o.Ok)
                    doorWaitNote = $"（到站时帕姆还在路上，等了 {Utility.CalculateMinutesBetweenTimes(now, Game1.timeOfDay)} 分钟她才站到驾驶位）";
                yield break;
            }
            if (NextTripTo(schedule, now, "BusStop") is int later)
                o.Fail($"帕姆还没到巴士站，坐不了车：她按今天的日程 {Util.TimeString(later)} 才从家出发，走到站台还要二十来分钟，"
                    + $"{Util.TimeString(AddGameMinutes(later, 30))} 左右再来（先干别的，wait 可以写 until={Util.TimeString(AddGameMinutes(later, 20))}）");
            else
                o.Fail($"帕姆不在巴士站，按她今天的日程也不会再来了（现在 {Util.TimeString(now)}，她平时大约 10:30 到 17:00 在站台），坐不了去沙漠的巴士，明天再来");
        }

        private static List<(int time, string targetLocation)> ReadNpcSchedule(NPC who) =>
            who?.Schedule?.Select(kv => (kv.Key, kv.Value?.targetLocationName)).Where(x => !string.IsNullOrEmpty(x.targetLocationName)).ToList();

        private static string LocationLabel(string locName)
        {
            if (string.IsNullOrEmpty(locName))
                return "外面";
            string disp = Game1.getLocationFromName(locName)?.DisplayName;
            return !string.IsNullOrEmpty(disp) && !disp.Equals(locName, StringComparison.OrdinalIgnoreCase)
                ? $"{disp}（{locName}）" : locName;
        }

        /// <summary>
        /// 营业时间里店主也会出门（比如去社区中心、镇上办事、健身课）：按今天的日程说清楚现在在哪、几点离开或回店里。
        /// early=true 是出发前用：正在店里且到店/开门时不会离开、正往店里走、或者等回来不超过半小时，返回 null（照常出发）。
        /// 看不出来（没有日程）返回 null。
        /// </summary>
        private static string ShopkeeperOut(string npc, string shop, int walk, bool early)
        {
            var who = Game1.getCharacterFromName(npc);
            if (who == null)
                return null;
            string here = who.currentLocation?.NameOrUniqueName;
            var entries = ReadNpcSchedule(who);
            int now = Game1.timeOfDay;
            int open = ShopHours.TryGetValue(npc, out var hrs) ? hrs.open : 0;
            int close = ShopHours.TryGetValue(npc, out hrs) ? hrs.close : 2600;

            if (entries == null || entries.Count == 0)
            {
                if (early)
                    return null;
                string fallbackName = NpcName(npc);
                if (here != null && here.Equals(shop, StringComparison.OrdinalIgnoreCase))
                    return $"{fallbackName}在店里但不在柜台（{who.TilePoint.X},{who.TilePoint.Y}），可能刚回来还在走，过一会儿再试";
                return who.currentLocation == null ? null : $"{fallbackName}现在在{who.currentLocation.DisplayName}（{here} {who.TilePoint.X},{who.TilePoint.Y}）";
            }

            var eval = EvaluateShopkeeperSchedule(shop, here, now, early ? open : now, close, early ? walk : 0, entries);
            if (early && (!eval.OutBeforeArrival || eval.AlreadyHeadingBack))
                return null;
            if (early && eval.ReturnAt.HasValue && GameMinutesBetween(now, eval.ReturnAt.Value) - walk <= DoorWaitMinutes)
                return null;

            string name = NpcName(npc);
            string where;
            if (here != null && here.Equals(shop, StringComparison.OrdinalIgnoreCase))
            {
                where = eval.LeavingAt.HasValue
                    ? $"{name}现在虽然在店里，但按今天的日程 {Util.TimeString(eval.LeavingAt.Value)} 就要离开去{LocationLabel(eval.LeavingTo)}"
                    : $"{name}在店里但不在柜台（{who.TilePoint.X},{who.TilePoint.Y}），可能刚回来还在走，过一会儿再试";
            }
            else
            {
                where = who.currentLocation == null ? "" : $"{name}现在在{who.currentLocation.DisplayName}（{here} {who.TilePoint.X},{who.TilePoint.Y}）";
            }
            if (eval.ReturnAt.HasValue)
                return $"{where}，按{name}今天的日程 {Util.TimeString(eval.ReturnAt.Value)} 回店里。先干别的，到时候再来（wait 可以写 until={Util.TimeString(eval.ReturnAt.Value)}）";
            return $"{where}，按{name}今天的日程下班前不会再回柜台了，明天再来";
        }

        /// <summary>出发前判断店主今天、现在会不会在柜台：不在就返回原因（没把握的情况返回 null，到了再看）。</summary>
        private static string ShopkeeperAway(string npc, int walk = 0, string shop = null)
        {
            if (!ShopHours.TryGetValue(npc, out var h))
                return null;
            if (GameLocation.AreStoresClosedForFestival())
                return $"今天是节日，镇上的店铺都关门，{h.name}今天不营业。先干别的（或者去参加节日），明天再来";
            string day = Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth);
            if (h.daysOff.Contains(day))
                return $"{h.name}{string.Join("、", h.daysOff.Select(d => DayNames[d]))}休息，今天是{DayNames[day]}，去了也没人。明天再来";
            int now = Game1.timeOfDay;
            string hours = $"营业 {Util.TimeString(h.open)}-{Util.TimeString(h.close)}，现在 {Util.TimeString(now)}";
            if (now >= h.close)
                return $"{h.name}今天已经下班了（{hours}），明天再来";
            if (now < h.open)
            {
                // 还没开门时先看日程：如果店主今天根本不在店里（例如克林特周五 8:50 去社区中心），直接说今天不在，别让 AI 等开门
                if (shop != null && ShopkeeperOut(npc, shop, walk, true) is string outToday)
                    return outToday;
                if (Utility.CalculateMinutesBetweenTimes(now, h.open) - walk > DoorWaitMinutes)
                    return $"{h.name}还没开门（{hours}），走过去大约 {walk} 分钟，到了还得干等 {Utility.CalculateMinutesBetweenTimes(now, h.open) - walk} 分钟，没有出发。"
                        + $"先干别的，{Util.TimeString(Utility.ModifyTime(h.open, -(walk + 10)))} 左右再出发";
            }
            return null;
        }

        /// <summary>去某个店并确认店主在场。</summary>
        private IEnumerable<object> GoToShopkeeper(string location, string npc, string counterAction, Outcome o)
        {
            // 先看今天、现在店主在不在柜台，免得走过去才发现白跑
            var shopRoute = Loc.NameOrUniqueName.Equals(location, StringComparison.OrdinalIgnoreCase) ? null : Exits.PlanRoute(Loc, location);
            int walk = shopRoute is { Count: > 0 } ? RouteMinutes(shopRoute, shopRoute.Count - 1) : 0;
            if (!Loc.NameOrUniqueName.Equals(location, StringComparison.OrdinalIgnoreCase)
                && (ShopkeeperAway(npc, walk, location) ?? ShopkeeperOut(npc, location, walk, true)) is string away)
            {
                o.Fail(away);
                yield break;
            }
            if (!Loc.NameOrUniqueName.Equals(location, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in TravelInner(location, o))
                    yield return s;
                if (!o.Ok)
                    yield break;
            }
            // 提前到了：店主快上班了就在店里等一会儿（最多等到开门后半小时）
            if (!Loc.characters.Any(c => c.Name == npc) && ShopHours.TryGetValue(npc, out var hours)
                && Game1.timeOfDay < hours.open && Utility.CalculateMinutesBetweenTimes(Game1.timeOfDay, hours.open) <= DoorWaitMinutes)
            {
                int giveUp = Utility.ModifyTime(hours.open, 30);
                int closedDialogues = 0;
                for (int t = 0; t < 60 * 600 && Game1.timeOfDay < giveUp && !Loc.characters.Any(c => c.Name == npc); t++)
                {
                    // 普通对话框关掉接着等（最多 3 次），剧情和问题才停
                    if (!Game1.eventUp && Game1.activeClickableMenu is DialogueBox { isQuestion: false } chat && closedDialogues < 3)
                    {
                        chat.exitThisMenu(false);
                        closedDialogues++;
                        continue;
                    }
                    if ((Game1.eventUp && Game1.CurrentEvent != null) || Game1.activeClickableMenu != null)
                        break;
                    yield return null;
                }
            }
            if (!Loc.characters.Any(c => c.Name == npc))
            {
                o.Fail(ShopkeeperOut(npc, location, 0, false)
                    ?? $"{npc} 现在不在店里（看营业时间：Clint 9:00-16:00，Marnie 9:00-16:00 周一周二休息，Robin 9:00-17:00 周二休息）");
                yield break;
            }
            var counter = counterAction != null ? FindTileAction(Loc, counterAction) : null;
            if (counter.HasValue)
            {
                bool needSouth = counterAction == "Blacksmith";
                var stands = CounterStandTiles(counter.Value, needSouth);
                bool alreadyOk = NextTo(counter.Value) && (!needSouth || Player.TilePoint.Y > counter.Value.Y);
                if (!alreadyOk)
                {
                    if (stands.Count == 0)
                    {
                        o.Fail($"走不到柜台 ({counter.Value.X},{counter.Value.Y})：四周（含斜角）都没有能站的格子");
                        yield break;
                    }
                    foreach (var s in GoToAny(stands, o, $"柜台 ({counter.Value.X},{counter.Value.Y})"))
                        yield return s;
                    if (!o.Ok)
                        yield break;
                }
                Face(counter.Value);
            }
            o.Succeed();
        }

        private static List<Point> CounterStandTiles(Point counter, bool southOnly)
        {
            var orth = Pathfinder.AdjacentStandTiles(Loc, counter);
            var diag = new[] { (dx: 1, dy: 1), (dx: 1, dy: -1), (dx: -1, dy: 1), (dx: -1, dy: -1) }
                .Select(d => new Point(counter.X + d.dx, counter.Y + d.dy))
                .Where(p => Pathfinder.IsPassable(Loc, p.X, p.Y));
            return FilterCounterStands(counter, orth, diag, southOnly);
        }

        internal static List<Point> FilterCounterStands(Point counter, IEnumerable<Point> orth, IEnumerable<Point> diag, bool southOnly)
        {
            var o = (southOnly ? orth.Where(p => p.Y > counter.Y) : orth).ToList();
            if (o.Count > 0)
                return o;
            return (southOnly ? diag.Where(p => p.Y > counter.Y) : diag).ToList();
        }

        /// <summary>铁匠铺领完工具后等大约 3 秒的举起动画结束、再把提示对话框关掉。</summary>
        private IEnumerable<object> WaitBlacksmithPickup(Tool pending)
        {
            for (int t = 0; t < 120 && Player.toolBeingUpgraded.Value == pending && Player.toolBeingUpgraded.Value != null; t++)
                yield return null;
            if (Player.toolBeingUpgraded.Value != null)
                yield break;
            for (int t = 0; t < 240 && Game1.activeClickableMenu is not DialogueBox && (!Player.CanMove || Player.FarmerSprite.CurrentAnimation != null); t++)
                yield return null;
            foreach (var s in WaitTicks(10))
                yield return s;
            foreach (var s in CloseDialogues())
                yield return s;
            foreach (var s in WaitPlayerFree(180))
                yield return s;
        }

        private IEnumerable<object> CloseDialogues()
        {
            for (int i = 0; i < 10 && Game1.activeClickableMenu is DialogueBox; i++)
            {
                foreach (var s in Dialogue(null))
                    if (s is not ActionResult)
                        yield return s;
            }
        }

        // ───────────────────────── 砸晶球 ─────────────────────────

        /// <summary>
        /// 找 Clint 砸晶球：和玩家在 GeodeMenu 里拿起晶球、放到铁砧上一样（每个 25g，铁砧的动画结束后东西进背包）。
        /// </summary>
        public IEnumerable<object> CrackGeodes(string itemSpec, int? count)
        {
            var filter = ItemFilter(itemSpec);
            var geodes = Player.Items.Where(i => i != null && Utility.IsGeode(i) && filter(i)).ToList();
            if (geodes.Count == 0)
            {
                yield return ActionResult.Fail("背包里没有" + (string.IsNullOrWhiteSpace(itemSpec) ? "晶球" : $"符合“{itemSpec}”的晶球"));
                yield break;
            }

            var o = new Outcome();
            if (Game1.activeClickableMenu is not GeodeMenu)
            {
                if (Blocked(out string why))
                {
                    yield return ActionResult.Fail(why);
                    yield break;
                }
                foreach (var s in GoToShopkeeper("Blacksmith", "Clint", "Blacksmith", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail(o.Message);
                    yield break;
                }
                // 和玩家一样对着柜台按动作键，在“买东西 / 升级 / 砸晶球 / 离开”里选砸晶球（以前直接 new GeodeMenu()，隔空打开）
                var geodeCounter = FindTileAction(Loc, "Blacksmith");
                if (geodeCounter.HasValue)
                {
                    Loc.checkAction(new xLocation(geodeCounter.Value.X, geodeCounter.Value.Y), Game1.viewport, Player);
                    for (int t = 0; t < 60 && Game1.activeClickableMenu == null; t++)
                        yield return null;
                    if (Game1.activeClickableMenu is DialogueBox { isQuestion: true } ask && ask.responses != null)
                    {
                        int process = Array.FindIndex(ask.responses, r => r.responseKey == "Process");
                        if (process >= 0)
                        {
                            for (int t = 0; t < 60 && (ask.transitioning || ask.safetyTimer > 0); t++)
                                yield return null;
                            ask.selectedResponse = process;
                            ask.receiveLeftClick(0, 0);
                            for (int t = 0; t < 60 && Game1.activeClickableMenu is not GeodeMenu; t++)
                                yield return null;
                        }
                    }
                }
                if (Game1.activeClickableMenu is not GeodeMenu)
                {
                    string said = Game1.activeClickableMenu is DialogueBox d ? "：" + d.getCurrentString() : "";
                    Game1.activeClickableMenu?.exitThisMenu(false);
                    yield return ActionResult.Fail("Clint 没给砸晶球" + said);
                    yield break;
                }
            }
            var menu = (GeodeMenu)Game1.activeClickableMenu;

            int left = Math.Max(count ?? int.MaxValue, 1), cost = 0;
            var found = new List<string>();
            string stop = null;
            foreach (var geode in geodes)
            {
                while (left > 0 && stop == null && Player.Items.Contains(geode) && geode.Stack > 0)
                {
                    if (Player.Money < 25)
                    {
                        stop = "钱不够了（每个 25g）";
                        break;
                    }
                    // 拿起来放到铁砧上。剩下的马上放回原来的格子，开出来的东西才不会占了它
                    int slot = Player.Items.IndexOf(geode);
                    Player.Items[slot] = null;
                    menu.heldItem = geode;
                    var spot = menu.geodeSpot.bounds.Center;
                    menu.receiveLeftClick(spot.X, spot.Y);
                    // 第一颗金椰子（(O)791）要先向主机申请锁，砸开是在回调里才开始的（GeodeMenu.waitingForServerResponse）：
                    // 这期间 heldItem 必须留在手上，不然回调执行时手里是空的，一直卡在铁匠铺
                    for (int w = 0; w < 600 && menu.waitingForServerResponse; w++)
                        yield return null;
                    bool started = menu.geodeAnimationTimer > 0;
                    Player.Items[slot] = menu.heldItem;
                    menu.heldItem = null;
                    if (!started)
                    {
                        stop = menu.waitingForServerResponse ? "等主机回应（金椰子要先申请锁）等了 10 秒没等到，稍后再试"
                            : Player.freeSpotsInInventory() <= 0 ? "背包满了，开出来的东西没地方放，先空出一格"
                            : "晶球没能开始砸（游戏没响应），稍后再试";
                        break;
                    }
                    cost += 25;
                    left--;

                    Item treasure = null;
                    for (int t = 0; t < 400 && menu.geodeAnimationTimer > 0; t++)
                    {
                        treasure = menu.geodeTreasure ?? treasure;
                        yield return null;
                    }
                    if (treasure != null)
                        found.Add(treasure.Stack > 1 ? $"{treasure.DisplayName}x{treasure.Stack}" : treasure.DisplayName);
                }
            }

            if (Game1.activeClickableMenu == menu)
            {
                if (menu.readyToClose())
                    menu.exitThisMenu();
                else
                {
                    menu.emergencyShutDown();
                    Game1.exitActiveMenu();
                }
            }
            for (int i = 0; i < 120 && Game1.activeClickableMenu == menu; i++)
                yield return null;

            if (cost == 0)
            {
                yield return ActionResult.Fail(stop ?? "一个也没砸开");
                yield break;
            }
            string msg = $"砸开 {cost / 25} 个晶球，花了 {cost}g，现在有 {Player.Money}g，开出来：{(found.Count > 0 ? string.Join("、", found) : "（没看到结果，查一下背包）")}，都在背包里";
            int remaining = Player.Items.Where(i => i != null && Utility.IsGeode(i)).Sum(i => i.Stack);
            if (remaining > 0)
                msg += $"；背包里还有 {remaining} 个晶球";
            if (stop != null)
                msg += "；停下原因：" + stop;
            yield return ActionResult.Success(msg);
        }

        // ───────────────────────── 工具升级 ─────────────────────────

        internal static string FormatToolUpgradeStatus(string toolDisplayName, int daysLeft, ShopkeeperScheduleOutcome? clintEval, string clintPlaceLabel)
        {
            if (daysLeft > 0)
                return $"{toolDisplayName} 正在铁匠铺升级，还要 {daysLeft} 天";
            if (clintEval is { OutBeforeArrival: true, ReturnAt: null, AlreadyHeadingBack: false })
                return $"{toolDisplayName} 已经升级好了，但今天克林特不在店里（按日程在 {clintPlaceLabel}），明天再去领";
            return $"{toolDisplayName} 已经升级好了，去铁匠铺（Blacksmith）用 upgrade_tool 领取";
        }

        public static string ToolUpgradeStatus()
        {
            var t = Game1.player.toolBeingUpgraded.Value;
            if (t == null)
                return null;
            int days = Game1.player.daysLeftForToolUpgrade.Value;
            if (days > 0)
                return FormatToolUpgradeStatus(t.DisplayName, days, null, null);
            ShopkeeperScheduleOutcome? clintEval = null;
            string placeLabel = null;
            var clint = Game1.getCharacterFromName("Clint");
            var entries = ReadNpcSchedule(clint);
            if (clint != null && entries is { Count: > 0 })
            {
                var hrs = ShopHours["Clint"];
                string here = clint.currentLocation?.NameOrUniqueName;
                var eval = EvaluateShopkeeperSchedule("Blacksmith", here, Game1.timeOfDay, hrs.open, hrs.close, 0, entries);
                clintEval = eval;
                string locId = !string.IsNullOrEmpty(here) && !here.Equals("Blacksmith", StringComparison.OrdinalIgnoreCase)
                    ? here : eval.LeavingTo;
                placeLabel = LocationLabel(locId);
            }
            return FormatToolUpgradeStatus(t.DisplayName, days, clintEval, placeLabel);
        }

        public IEnumerable<object> UpgradeTool(string toolSpec)
        {
            if (Blocked(out string blocked))
            {
                yield return ActionResult.Fail(blocked);
                yield break;
            }
            var o = new Outcome();
            var pending = Player.toolBeingUpgraded.Value;
            if (pending != null && Player.daysLeftForToolUpgrade.Value > 0)
            {
                yield return ActionResult.Fail(ToolUpgradeStatus() + "，同一时间只能升级一件");
                yield break;
            }
            if (pending != null && Player.freeSpotsInInventory() == 0 && pending is not GenericTool)
            {
                yield return ActionResult.Fail($"背包满了，空出一格再来取回 {pending.DisplayName}");
                yield break;
            }
            // 不是来领工具的：出门前先查工具带没带、钱和锭够不够，免得走到铁匠铺才发现
            if (pending == null)
            {
                if (string.IsNullOrWhiteSpace(toolSpec))
                {
                    yield return ActionResult.Fail("现在没有升级完成待领取的工具；要升级请指定 tool（axe / pickaxe / hoe / watering_can）");
                    yield break;
                }
                if (UpgradePrecheck(toolSpec) is string notReady)
                {
                    yield return ActionResult.Fail(notReady + "（这次没有出门）");
                    yield break;
                }
            }

            foreach (var s in GoToShopkeeper("Blacksmith", "Clint", "Blacksmith", o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail(o.Message);
                yield break;
            }

            // 领取升级好的工具：和走到柜台跟 Clint 说话一样（站在柜台南侧 Y > counter.Y）
            if (pending != null)
            {
                var counter = FindTileAction(Loc, "Blacksmith");
                if (counter.HasValue)
                    Loc.checkAction(new xLocation(counter.Value.X, counter.Value.Y), Game1.viewport, Player);
                foreach (var s in WaitBlacksmithPickup(pending))
                    yield return s;
                yield return Player.toolBeingUpgraded.Value == null
                    ? ActionResult.Success($"已取回 {pending.DisplayName}")
                    : ActionResult.Fail($"没能取回 {pending.DisplayName}（Clint 可能不在柜台）");
                yield break;
            }

            int idx = Util.FindToolIndex(toolSpec);
            if (idx < 0 || Player.Items[idx] is not Tool current)
            {
                yield return ActionResult.Fail($"背包里没有“{toolSpec}”（可升级：axe、pickaxe、hoe、watering_can）");
                yield break;
            }
            // 和玩家一样对着柜台按动作键，再在“买东西 / 升级 / 离开”里选升级（以前直接调 TryOpenShopMenu，隔空开升级界面）
            var upgradeCounter = FindTileAction(Loc, "Blacksmith");
            if (upgradeCounter.HasValue)
            {
                Loc.checkAction(new xLocation(upgradeCounter.Value.X, upgradeCounter.Value.Y), Game1.viewport, Player);
                for (int t = 0; t < 60 && Game1.activeClickableMenu == null; t++)
                    yield return null;
                if (Game1.activeClickableMenu is DialogueBox { isQuestion: true } ask && ask.responses != null)
                {
                    int up = Array.FindIndex(ask.responses, r => r.responseKey == "Upgrade");
                    if (up >= 0)
                    {
                        for (int t = 0; t < 60 && (ask.transitioning || ask.safetyTimer > 0); t++)
                            yield return null;
                        ask.selectedResponse = up;
                        ask.receiveLeftClick(0, 0);
                        for (int t = 0; t < 60 && Game1.activeClickableMenu is not ShopMenu; t++)
                            yield return null;
                    }
                }
            }
            if (Game1.activeClickableMenu is not ShopMenu shop)
            {
                string said = Game1.activeClickableMenu is DialogueBox said0 ? "：" + said0.getCurrentString() : "";
                Game1.activeClickableMenu?.exitThisMenu(false);
                yield return ActionResult.Fail("Clint 的升级服务没开" + said);
                yield break;
            }
            yield return null;
            var offer = shop.forSale.OfType<Tool>()
                .FirstOrDefault(t => t.GetType() == current.GetType() && t.UpgradeLevel == current.UpgradeLevel + 1 && shop.itemPriceAndStock.ContainsKey(t));
            if (offer == null)
            {
                string list = string.Join("、", shop.forSale.Where(s => shop.itemPriceAndStock.ContainsKey(s)).Select(s =>
                {
                    var info = shop.itemPriceAndStock[s];
                    return $"{s.DisplayName} {info.Price}g + {info.TradeItemCount ?? 1}个{Util.ObjectName(info.TradeItem)}";
                }));
                shop.exitThisMenu(false);
                yield return ActionResult.Fail($"{current.DisplayName} 现在不能升级（已是最高级或者没解锁）。可升级项目：{list}");
                yield break;
            }
            var stock = shop.itemPriceAndStock[offer];
            string cost = $"{stock.Price}g + {stock.TradeItemCount ?? 1}个{Util.ObjectName(stock.TradeItem)}";
            // 钱或矿锭不够：直接算出差多少，别让 AI 自己去猜
            var gaps = new List<string>();
            if (Player.Money < stock.Price)
                gaps.Add($"钱差 {stock.Price - Player.Money}g（要 {stock.Price}g，你身上 {Player.Money}g）");
            if (stock.TradeItem != null)
            {
                string q = ItemRegistry.QualifyItemId(stock.TradeItem) ?? stock.TradeItem;
                int need = stock.TradeItemCount ?? 1;
                int have = Player.Items.Where(i => i != null && i.QualifiedItemId == q).Sum(i => i.Stack);
                if (have < need)
                {
                    string bar = Util.ObjectName(stock.TradeItem);
                    gaps.Add($"材料差 {need - have} 个{bar}（要 {need} 个，背包里有 {have} 个；可以先 list_chests item={bar} 看看箱子里有没有，矿石放进熔炉加煤炭能炼成锭）");
                }
            }
            if (gaps.Count > 0)
            {
                shop.exitThisMenu(false);
                yield return ActionResult.Fail($"升级 {current.DisplayName} → {offer.DisplayName} 需要 {cost}，现在还不够：{string.Join("；", gaps)}");
                yield break;
            }
            ActionResult buy = null;
            foreach (var s in Buy(shop.forSale.Where(x => shop.itemPriceAndStock.ContainsKey(x)).ToList().IndexOf(offer).ToString(), 1))
            {
                if (s is ActionResult r)
                {
                    buy = r;
                    break;
                }
                yield return s;
            }
            bool started = Player.toolBeingUpgraded.Value != null;
            foreach (var s in CloseDialogues())
                yield return s;
            if (Game1.activeClickableMenu is ShopMenu stillOpen)
                stillOpen.exitThisMenu(false);
            yield return started
                ? ActionResult.Success($"把 {current.DisplayName} 交给 Clint 升级成 {offer.DisplayName}（花费 {cost}），2 天后来铁匠铺用 upgrade_tool 领取。升级期间这件工具不能用！")
                : ActionResult.Fail($"升级失败（需要 {cost}）：{buy?.Message}");
        }

        /// <summary>升级工具出门前的检查：工具在不在背包（不在就说在哪个箱子）、钱和锭够不够。都齐了返回 null。</summary>
        private static string UpgradePrecheck(string toolSpec)
        {
            int idx = Util.FindToolIndex(toolSpec);
            if (idx < 0 || Player.Items[idx] is not Tool current)
            {
                var match = Util.ToolMatcher(toolSpec);
                foreach (var (loc, tile, chest) in AllChests())
                {
                    var found = chest.GetItemsForPlayer().FirstOrDefault(i => i != null && match(i));
                    if (found != null)
                        return $"要升级的“{found.DisplayName}”不在背包里，在 {loc.NameOrUniqueName} ({tile.X},{tile.Y}) 的箱子里。先 take_items items={found.DisplayName} x={tile.X} y={tile.Y} 拿上（在别的地图要先 travel_to {loc.NameOrUniqueName}）";
                }
                return $"背包里没有“{toolSpec}”，箱子里也没找到（可升级：axe、pickaxe、hoe、watering_can）";
            }
            Dictionary<ISalable, ItemStockInformation> stock;
            try
            {
                stock = StardewValley.Internal.ShopBuilder.GetShopStock("ClintUpgrade");
            }
            catch
            {
                return null; // 读不到价目表就到了再看
            }
            var offer = stock.FirstOrDefault(p => p.Key is Tool t && t.GetType() == current.GetType() && t.UpgradeLevel == current.UpgradeLevel + 1);
            if (offer.Key == null)
                return null; // 已是最高级之类：到店里会说清楚
            var info = offer.Value;
            var gaps = new List<string>();
            if (Player.Money < info.Price)
                gaps.Add($"钱差 {info.Price - Player.Money}g（要 {info.Price}g，你身上 {Player.Money}g）");
            if (info.TradeItem != null)
            {
                string q = ItemRegistry.QualifyItemId(info.TradeItem) ?? info.TradeItem;
                int need = info.TradeItemCount ?? 1;
                int have = Player.Items.CountId(q);
                if (have < need)
                {
                    string bar = Util.ObjectName(info.TradeItem);
                    gaps.Add($"材料差 {need - have} 个{bar}（要 {need} 个，背包里有 {have} 个；可以先 list_chests item={bar} 看看箱子里有没有，矿石放进熔炉加煤炭能炼成锭）");
                }
            }
            return gaps.Count > 0
                ? $"升级 {current.DisplayName} → {offer.Key.DisplayName} 还不够：{string.Join("；", gaps)}"
                : null;
        }

        /// <summary>
        /// 书商（Marcello）：每季只来镇上两天（Utility.getDaysOfBooksellerThisSeason），摊子在镇子东边、博物馆南边的路上，
        /// 地图上带 Action "Bookseller" 的那格。来的当天和前一天提醒一句。
        /// </summary>
        public static string BooksellerHint()
        {
            var days = Utility.getDaysOfBooksellerThisSeason();
            if (days == null || days.Count == 0)
                return null;
            string when = string.Join("、", days.OrderBy(d => d).Select(d => $"{d} 日"));
            if (days.Contains(Game1.dayOfMonth))
            {
                var town = Game1.getLocationFromName("Town");
                var stall = town != null ? FindTileAction(town, "Bookseller") : null;
                return $"📚 书商今天在镇上（这季来 {when}）：摊子在 Town {(stall is Point p ? $"({p.X},{p.Y})" : "东边博物馆南面的路上")}，"
                    + $"travel_to Town 后 interact {(stall is Point q ? $"x={q.X} y={q.Y}" : "那个摊子")} 打开书店（读过书以后会先问买书还是换书，选买书）。技能书、能力书只有他卖，钱够就买";
            }
            if (days.Contains(Game1.dayOfMonth + 1))
                return $"📚 明天书商来镇上（这季来 {when}），卖技能书和能力书";
            return null;
        }

        // ───────────────────────── 告示板任务 ─────────────────────────

        public static string DailyQuestHint()
        {
            var q = Game1.questOfTheDay;
            if (q == null || q.accepted.Value || !Game1.CanAcceptDailyQuest())
                return null;
            return $"镇上告示板（Town，皮埃尔杂货店门口）今天有委托任务：{q.GetName()}{QuestLabels(timed: false, daysLeft: 0, repeatable: true)}（用 quest_board 查看/接受）";
        }

        /// <summary>农场山洞（果蝠掉的水果 / 蘑菇箱）有东西可收时的提示。没有返回 null。</summary>
        public static string FarmCaveHint()
        {
            if (Game1.getLocationFromName("FarmCave") is not GameLocation cave || Game1.MasterPlayer.caveChoice.Value <= 0)
                return null;
            int fruit = cave.objects.Values.Count(o => o.IsSpawnedObject);
            int boxes = cave.objects.Values.Count(o => o.QualifiedItemId == "(BC)128" && GetMachineState(o) == MachineState.Ready);
            if (fruit == 0 && boxes == 0)
                return null;
            var todo = new List<string>();
            if (fruit > 0)
                todo.Add($"地上有 {fruit} 个果蝠带来的水果，进洞后用 forage 捡");
            if (boxes > 0)
                todo.Add($"{boxes} 个蘑菇箱长好了，用 collect_machines mushrooms=true location=FarmCave 一次收完");
            return "农场山洞（FarmCave，农舍北边的洞口）有东西可收：" + string.Join("；", todo) + "。只在看到这条提示时才去收，没这条提示就说明还没长好，别白跑";
        }

        public IEnumerable<object> QuestBoard(bool accept)
        {
            var o = new Outcome();
            if (!Loc.Name.Equals("Town", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var s in TravelInner("Town", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail(o.Message);
                    yield break;
                }
            }
            // 每日任务的告示板动作是 "Billboard 3"（另一个 Billboard 是日历）
            Point? board = null;
            int w = Pathfinder.MapWidth(Loc), h = Pathfinder.MapHeight(Loc);
            for (int x = 0; x < w && board == null; x++)
                for (int y = 0; y < h && board == null; y++)
                    if (Loc.doesTileHaveProperty(x, y, "Action", "Buildings") is string a && a.Trim() == "Billboard 3")
                        board = new Point(x, y);
            if (board.HasValue)
            {
                foreach (var s in GoAdjacent(board.Value, o))
                    yield return s;
            }

            var q = Game1.questOfTheDay;
            if (q == null)
            {
                yield return ActionResult.Success("告示板今天没有委托任务");
                yield break;
            }
            string name = q.GetName();
            string details = $"\n{q.GetDescription()}\n目标：{string.Join("；", q.GetObjectiveDescriptions() ?? new List<string>())}" +
                (q.GetMoneyReward() > 0 ? $"\n报酬：{q.GetMoneyReward()}g" : "");
            string DescribeQuest()
            {
                string labels = QuestLabels(q.accepted.Value && !q.completed.Value && q.IsTimedQuest(), q.GetDaysLeft(), repeatable: true);
                return $"委托：{name}{labels}{details}";
            }
            if (q.accepted.Value || !Game1.CanAcceptDailyQuest())
            {
                yield return ActionResult.Success("今天的委托已经接过了。\n" + DescribeQuest());
                yield break;
            }
            if (!accept)
            {
                yield return ActionResult.Success(DescribeQuest() + "\n（要接受就用 quest_board accept=true）");
                yield break;
            }
            // 与告示板界面点“接受任务”按钮的逻辑一致
            q.dailyQuest.Value = true;
            q.dayQuestAccepted.Value = Game1.Date.TotalDays;
            q.accepted.Value = true;
            q.canBeCancelled.Value = true;
            q.daysLeft.Value = 2;
            Player.questLog.Add(q);
            Player.acceptedDailyQuest.Set(newValue: true);
            Game1.playSound("newArtifact");
            bool miningQuest = q is StardewValley.Quests.SlayMonsterQuest or StardewValley.Quests.ResourceCollectionQuest;
            yield return ActionResult.Success("接受了委托（2 天内完成）。\n" + DescribeQuest()
                + MineQuestPackReminder(Player.freeSpotsInInventory(), miningQuest));
        }

        // ───────────────────────── 买动物 ─────────────────────────

        private long NewMultiplayerId()
        {
            try
            {
                var mp = reflection.GetField<Multiplayer>(typeof(Game1), "multiplayer").GetValue();
                return mp.getNewID();
            }
            catch
            {
                return Utility.RandomLong();
            }
        }

        private static string AnimalDisplayName(string key)
        {
            if (Game1.farmAnimalData.TryGetValue(key, out var data) && data.DisplayName != null)
                return TokenParser.ParseText(data.DisplayName);
            return key;
        }

        /// <summary>符合肥鱼设定的可爱食物动物名字库（buy_animal 未传 name 时随机挑不重名的）。</summary>
        internal static readonly string[] CuteAnimalNames =
        {
            "饭团", "米饭", "包子", "馒头", "大白饭", "汤圆", "年糕", "布丁",
            "饺子", "烧卖", "花卷", "豆包", "麻薯", "泡芙", "蛋挞", "吐司",
            "奶黄包", "糯米滋", "小笼包", "肉松卷", "红豆沙", "芋圆", "丸子", "团子",
            "糍粑", "糖葫芦", "曲奇", "松饼", "铜锣烧", "可颂", "卷饼", "锅贴"
        };

        /// <summary>
        /// 挑选一个不重名的动物名字：传了 preferred 且不重名直接用，重名则加数字后缀；
        /// 没传时从 CuteAnimalNames 随机挑不重名的，全用完则加数字后缀。
        /// </summary>
        internal static string PickAnimalName(string preferred, Func<string, bool> isNameTaken, Random rng = null)
        {
            rng ??= Game1.random ?? Random.Shared;
            string trimmed = preferred?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                if (!isNameTaken(trimmed))
                    return trimmed;
                for (int suffix = 2; suffix <= 99; suffix++)
                {
                    string withSuffix = $"{trimmed}{suffix}";
                    if (!isNameTaken(withSuffix))
                        return withSuffix;
                }
            }

            var pool = CuteAnimalNames.ToList();
            for (int i = pool.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }
            foreach (string candidate in pool)
                if (!isNameTaken(candidate))
                    return candidate;

            for (int suffix = 2; suffix <= 999; suffix++)
            {
                foreach (string candidate in pool)
                {
                    string withSuffix = $"{candidate}{suffix}";
                    if (!isNameTaken(withSuffix))
                        return withSuffix;
                }
            }
            return $"饭团{rng.Next(1000, 9999)}";
        }

        internal static bool IsChildBirthNaming() =>
            Game1.farmEvent is StardewValley.Events.BirthingEvent or StardewValley.Events.PlayerCoupleBirthingEvent;

        internal static string FormatNamingMenuPrompt(bool isChildBirth) =>
            isChildBirth
                ? "要给新出生的孩子起名字：用 set_name 传一个名字"
                : "有刚出生的动物要起名字：请自己想一个可爱的名字（比如饭团、米饭、包子、馒头、大白饭、汤圆这类食物名），用 set_name 传进来";

        public IEnumerable<object> BuyAnimal(string typeSpec, string name, int count)
        {
            var o = new Outcome();
            foreach (var s in GoToShopkeeper("AnimalShop", "Marnie", "AnimalShop", o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail(o.Message);
                yield break;
            }

            var farm = Util.TryGetFarm();
            if (farm == null)
            {
                yield return ActionResult.Fail("当前找不到农场场景（可能正在切换窗口、切图或世界尚未完全加载），请稍候再试");
                yield break;
            }
            var stock = Utility.getPurchaseAnimalStock(farm);
            string Label(SObject s) => $"{AnimalDisplayName(s.Name)}({s.Name}) {s.salePrice()}g" + (s.Type != null ? $"【{(s.Type.Length > 0 ? s.Type : "缺少需要的建筑")}】" : "");
            var pick = string.IsNullOrWhiteSpace(typeSpec) ? null :
                stock.FirstOrDefault(s => s.Name.Equals(typeSpec, StringComparison.OrdinalIgnoreCase) || AnimalDisplayName(s.Name).Equals(typeSpec, StringComparison.OrdinalIgnoreCase))
                ?? stock.FirstOrDefault(s => s.Name.Contains(typeSpec, StringComparison.OrdinalIgnoreCase) || AnimalDisplayName(s.Name).Contains(typeSpec, StringComparison.OrdinalIgnoreCase));
            if (pick == null)
            {
                yield return ActionResult.Fail("Marnie 这里能买的动物：" + string.Join("、", stock.Select(Label)));
                yield break;
            }
            if (pick.Type != null)
            {
                yield return ActionResult.Fail($"还不能买 {AnimalDisplayName(pick.Name)}：{(pick.Type.Length > 0 ? pick.Type : "需要先建对应的建筑")}（用 build 找 Robin 建）");
                yield break;
            }

            int price = pick.salePrice();
            var bought = new List<string>();
            string stop = null;
            for (int n = 0; n < Math.Clamp(count, 1, 12); n++)
            {
                if (Player.Money < price)
                {
                    stop = $"钱不够（{price}g 一只）";
                    break;
                }
                // 与 PurchaseAnimalsMenu 一致：有的动物会随机变成另一种颜色（比如白鸡/褐鸡）
                string type = pick.Name;
                if (Game1.farmAnimalData.TryGetValue(type, out var data) && data.AlternatePurchaseTypes != null)
                {
                    foreach (var alt in data.AlternatePurchaseTypes)
                    {
                        if (GameStateQuery.CheckConditions(alt.Condition))
                        {
                            type = Game1.random.ChooseFrom(alt.AnimalIds);
                            break;
                        }
                    }
                }
                var animal = new FarmAnimal(type, NewMultiplayerId(), Player.UniqueMultiplayerID);
                var home = farm.buildings.FirstOrDefault(b => !b.isUnderConstruction() && b.GetIndoors() is AnimalHouse h && !h.isFull() && animal.CanLiveIn(b));
                if (home == null)
                {
                    stop = $"没有能住 {animal.displayType} 的空位（鸡舍/畜棚满了或者没建）";
                    break;
                }
                string animalName = PickAnimalName(n == 0 ? name : null, Utility.areThereAnyOtherAnimalsWithThisName, Game1.random);
                animal.Name = animalName;
                animal.displayName = animalName;
                ((AnimalHouse)home.GetIndoors()).adoptAnimal(animal);
                Player.Money -= price;
                bought.Add($"{animal.displayType}“{animalName}”→{home.buildingType.Value}");
                Game1.playSound("purchaseClick");
                foreach (var s in WaitTicks(10))
                    yield return s;
            }
            string msg = bought.Count > 0 ? $"买了 {bought.Count} 只：{string.Join("、", bought)}，花了 {bought.Count * price}g，剩 {Player.Money}g" : "一只也没买成";
            if (stop != null)
                msg += "（" + stop + "）";
            yield return bought.Count > 0 ? ActionResult.Success(msg) : ActionResult.Fail(msg);
        }

        // ───────────────────────── 建造（Robin） ─────────────────────────

        private static string BlueprintCost(CarpenterMenu.BlueprintEntry bp) =>
            $"{bp.BuildCost}g" + (bp.BuildMaterials != null && bp.BuildMaterials.Count > 0
                ? " + " + string.Join(" + ", bp.BuildMaterials.Select(m => $"{m.Amount}个{Util.ObjectName(m.ItemId)}"))
                : "") + (bp.BuildDays > 0 ? $"，工期 {bp.BuildDays} 天" : bp.MagicalConstruction ? "，当场建好" : "，当天建好");

        /// <summary>建这个还差什么：钱差多少、每样材料身上有几个、差几个。</summary>
        private static string BlueprintMissing(CarpenterMenu.BlueprintEntry bp)
        {
            var miss = new List<string>();
            if (bp.BuildCost > Player.Money)
                miss.Add($"钱差 {bp.BuildCost - Player.Money}g（身上 {Player.Money}/{bp.BuildCost}）");
            foreach (var m in bp.BuildMaterials ?? new List<BuildingMaterial>())
            {
                int have = Player.Items.CountId(ItemRegistry.QualifyItemId(m.ItemId) ?? m.ItemId);
                if (have < m.Amount)
                    miss.Add($"{Util.ObjectName(m.ItemId)}差 {m.Amount - have}（身上 {have}/{m.Amount}{Util.InChestsNote(m.ItemId)}）");
            }
            return miss.Count > 0 ? string.Join("、", miss) : "材料或钱";
        }

        /// <summary>这块地能不能放下这个建筑（和 buildStructure 的检查一致，必须在农场上调用）。</summary>
        private static bool CanPlace(GameLocation farm, BuildingData data, Point tile)
        {
            for (int dy = 0; dy < data.Size.Y; dy++)
                for (int dx = 0; dx < data.Size.X; dx++)
                {
                    var v = new Vector2(tile.X + dx, tile.Y + dy);
                    // 不压耕地、树等地形（游戏允许压草，但耕地和作物会被毁掉，这里保守一点）
                    if (farm.terrainFeatures.TryGetValue(v, out var tf) && tf is not Grass)
                        return false;
                    if (!farm.isBuildable(v))
                        return false;
                    if (Player.GetBoundingBox().Intersects(new Rectangle((int)v.X * 64, (int)v.Y * 64, 64, 64)))
                        return false;
                }
            if (data.AdditionalPlacementTiles != null)
                foreach (var extra in data.AdditionalPlacementTiles)
                    foreach (var p in extra.TileArea.GetPoints())
                        if (!farm.isBuildable(new Vector2(tile.X + p.X, tile.Y + p.Y), extra.OnlyNeedsToBePassable))
                            return false;
            return true;
        }

        public IEnumerable<object> Build(string buildingSpec, int? x, int? y, bool force = false, string action = null)
        {
            string act = (action ?? "build").Trim().ToLowerInvariant();
            if (act is "move" or "移动" or "搬" or "搬迁")
            {
                foreach (var s in MoveBuilding(buildingSpec, x, y))
                    yield return s;
                yield break;
            }
            if (act is not ("build" or "建造" or "upgrade" or "升级" or ""))
            {
                yield return ActionResult.Fail($"build 不认识 action “{action}”，请传 build（默认，建造/升级）或 move（移动已有建筑）");
                yield break;
            }
            var o = new Outcome();
            var farm = Util.TryGetFarm();
            if (farm == null)
            {
                yield return ActionResult.Fail("当前找不到农场场景（可能正在切换窗口、切图或世界尚未完全加载），请稍候再试");
                yield break;
            }
            // 用木匠界面对象拿到可建列表、价格和扣材料的逻辑（不显示界面）。
            // 法师（拿回魔法墨水以后）建方尖碑、黄金时钟、祝尼魔小屋这些，用法师塔里那本书，和 Robin 是两份图纸
            bool hasWizard = Player.mailReceived.Contains("hasPickedUpMagicInk") || Player.hasMagicInk;
            var menus = new List<(string builder, CarpenterMenu menu)> { ("Robin", new CarpenterMenu("Robin", farm)) };
            if (hasWizard)
                menus.Add(("Wizard", new CarpenterMenu("Wizard", farm)));
            string builder = null;
            CarpenterMenu menu = null;
            CarpenterMenu.BlueprintEntry bp = null;
            if (!string.IsNullOrWhiteSpace(buildingSpec))
            {
                foreach (bool exact in new[] { true, false })
                {
                    foreach (var (who, m) in menus)
                    {
                        bp = m.Blueprints.FirstOrDefault(b => exact
                            ? b.Id.Equals(buildingSpec, StringComparison.OrdinalIgnoreCase) || b.DisplayName.Equals(buildingSpec, StringComparison.OrdinalIgnoreCase)
                            : b.Id.Contains(buildingSpec, StringComparison.OrdinalIgnoreCase) || b.DisplayName.Contains(buildingSpec, StringComparison.OrdinalIgnoreCase));
                        if (bp != null)
                        {
                            (builder, menu) = (who, m);
                            break;
                        }
                    }
                    if (bp != null)
                        break;
                }
            }
            if (bp == null)
            {
                var sections = menus.Select(pair => (pair.builder == "Robin" ? "Robin 可以建：\n" : "法师可以建（魔法建筑，当场建好）：\n") + string.Join("\n", pair.menu.Blueprints.Select(b =>
                {
                    pair.menu.SetNewActiveBlueprint(b);
                    string ok = pair.menu.DoesFarmerHaveEnoughResourcesToBuild() ? "【材料够】" : "";
                    string up = b.IsUpgrade ? $"（由 {b.UpgradeFrom} 升级）" : "";
                    return $"{b.DisplayName}({b.Id}){up}{ok}：{BlueprintCost(b)}";
                })));
                string wizardNote = hasWizard ? "" : "\n（方尖碑、黄金时钟要找法师建：先做完法师给的魔法墨水任务，从女巫沼泽拿回墨水）";
                yield return ActionResult.Fail((string.IsNullOrWhiteSpace(buildingSpec) ? "" : $"没有叫“{buildingSpec}”的图纸。") + string.Join("\n", sections) + "\n（升级农舍用 upgrade_house）" + wizardNote);
                yield break;
            }
            bool wizard = builder == "Wizard";
            string builderName = wizard ? "法师" : "Robin";
            // 出门前先查：在施工、没这个图纸、材料或钱不够，都不用跑这一趟
            if (Game1.IsThereABuildingUnderConstruction(builder) || (!wizard && Player.daysUntilHouseUpgrade.Value > 0))
            {
                yield return ActionResult.Fail($"{builderName} 正在施工，同一时间只能建一个，等完工再来");
                yield break;
            }
            menu.SetNewActiveBlueprint(bp);
            if (!menu.DoesFarmerHaveEnoughResourcesToBuild())
            {
                yield return ActionResult.Fail($"{bp.DisplayName} 还缺：{BlueprintMissing(bp)}（需要 {BlueprintCost(bp)}）。这次没有出门；材料在箱子里就先 take_items 拿上");
                yield break;
            }

            if (wizard)
            {
                // 法师塔里那本建筑书，法师在不在都能用
                if (Loc.Name != "WizardHouse")
                    foreach (var s in TravelInner("WizardHouse", o))
                        yield return s;
                if (Loc.Name != "WizardHouse")
                {
                    yield return ActionResult.Fail("去法师塔失败：" + o.Message);
                    yield break;
                }
            }
            else
            {
                foreach (var s in GoToShopkeeper("ScienceHouse", "Robin", "Carpenter", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail(o.Message);
                    yield break;
                }
            }
            // 路上可能花了钱、用掉了材料：到了再核对一次
            menu.SetNewActiveBlueprint(bp);
            if (!menu.DoesFarmerHaveEnoughResourcesToBuild())
            {
                yield return ActionResult.Fail($"{bp.DisplayName} 还缺：{BlueprintMissing(bp)}（需要 {BlueprintCost(bp)}）");
                yield break;
            }

            // 和游戏一样：确认之后到农场上选位置
            if (Loc != farm)
            {
                foreach (var s in TravelInner("Farm", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail("去农场失败：" + o.Message);
                    yield break;
                }
            }

            if (bp.IsUpgrade)
            {
                var target = farm.buildings.FirstOrDefault(b => b.buildingType.Value == bp.UpgradeFrom && !b.isUnderConstruction() && b.daysUntilUpgrade.Value <= 0);
                if (target == null)
                {
                    yield return ActionResult.Fail($"农场上没有可以升级的 {bp.UpgradeFrom}");
                    yield break;
                }
                // 与木匠界面“升级”操作一致
                menu.ConsumeResources();
                target.upgradeName.Value = bp.Id;
                target.daysUntilUpgrade.Value = Math.Max(bp.BuildDays, 1);
                target.showUpgradeAnimation(farm);
                Game1.playSound("axe");
                if (bp.BuildDays < 1)
                    target.FinishConstruction();
                else
                    Game1.netWorldState.Value.MarkUnderConstruction(builder, target);
                yield return ActionResult.Success($"{builderName} 开始把 ({target.tileX.Value},{target.tileY.Value}) 的 {bp.UpgradeFrom} 升级成 {bp.DisplayName}，{bp.BuildDays} 天后完工，花费 {BlueprintCost(bp)}");
                yield break;
            }

            var data = bp.Data;
            Point? spot = null;
            if (x.HasValue && y.HasValue)
            {
                if (!CanPlace(farm, data, new Point(x.Value, y.Value)))
                {
                    yield return ActionResult.Fail($"({x},{y}) 放不下 {bp.DisplayName}（{data.Size.X}x{data.Size.Y}，坐标是左上角；不能压到建筑、石头树木、耕地，必须在可建造区域）。不传坐标我会自动找位置");
                    yield break;
                }
                // 放得下但规划不好（贴着别的建筑、堵门、压田边）：说清楚，给出自动规划的位置
                if (!force && BuildingLayoutProblem(farm, new Point(x.Value, y.Value), data.Size) is string layout)
                {
                    var planned = PlanBuildingSpot(farm, data, bp.Id);
                    yield return ActionResult.Fail($"({x},{y}) 放 {bp.DisplayName} 不合适：{layout}。"
                        + (planned is Point p ? $"建议放在 ({p.X},{p.Y})（不传坐标就用这里）" : "不传坐标我会自动找位置")
                        + $"。{ForceHint}");
                    yield break;
                }
                spot = new Point(x.Value, y.Value);
            }
            else
            {
                // 自动规划：同类建筑排成一排、四周留路、门口空出来、不贴着田；实在没有这种位置再退回“放得下就行”
                spot = PlanBuildingSpot(farm, data, bp.Id);
                if (spot == null)
                {
                    var house = farm.GetMainFarmHouseEntry();
                    int w = Pathfinder.MapWidth(farm), h = Pathfinder.MapHeight(farm);
                    var candidates = new List<Point>();
                    for (int cx = 1; cx < w - data.Size.X; cx++)
                        for (int cy = 1; cy < h - data.Size.Y; cy++)
                            candidates.Add(new Point(cx, cy));
                    spot = candidates.Where(c => Util.Manhattan(c, house) >= 6).OrderBy(c => Util.Manhattan(c, house))
                        .Select(c => (Point?)c).FirstOrDefault(c => CanPlace(farm, data, c.Value));
                }
                if (spot == null)
                {
                    yield return ActionResult.Fail($"农场上找不到能放下 {bp.DisplayName}（{data.Size.X}x{data.Size.Y}）的空地，先 clear_area 清出一块");
                    yield break;
                }
            }

            if (!farm.buildStructure(bp.Id, new Vector2(spot.Value.X, spot.Value.Y), Player, out var constructed, bp.MagicalConstruction))
            {
                yield return ActionResult.Fail($"在 ({spot.Value.X},{spot.Value.Y}) 建造失败");
                yield break;
            }
            // 与木匠界面 tryToBuild 成功后的处理一致
            if (constructed.isUnderConstruction())
                Game1.netWorldState.Value.MarkUnderConstruction(builder, constructed);
            menu.ConsumeResources();
            Game1.playSound(wizard ? "wand" : "axe");
            yield return ActionResult.Success(constructed.isUnderConstruction()
                ? $"{builderName} 开始在农场 ({spot.Value.X},{spot.Value.Y}) 建 {bp.DisplayName}（{data.Size.X}x{data.Size.Y}），{bp.BuildDays} 天后完工，花费 {BlueprintCost(bp)}"
                : $"{builderName} 在农场 ({spot.Value.X},{spot.Value.Y}) 建好了 {bp.DisplayName}（{data.Size.X}x{data.Size.Y}），花费 {BlueprintCost(bp)}"
                  + (bp.Id.Contains("Obelisk") ? "。方尖碑 interact 一下就传送（会告诉你传到哪一格），在农场出发时 travel_to 也会自动优先走方尖碑" : ""));
        }

        // ───────────────────────── 移动建筑（Robin） ─────────────────────────

        private static readonly Regex BuildingCoordPattern = new(@"^(.*?)\s*[@(（\s]*(-?\d+)\s*[,，\s]\s*(-?\d+)\s*[)）]?\s*$", RegexOptions.Compiled);

        /// <summary>解析建筑参数里的坐标（如 "50,15"、"(50,15)"、"50，15"、"Coop@50,15"、"鸡舍(50,15)"）。</summary>
        internal static bool TryParseBuildingCoord(string spec, out Point coord, out string namePrefix)
        {
            coord = Point.Zero;
            namePrefix = "";
            if (string.IsNullOrWhiteSpace(spec))
                return false;
            var m = BuildingCoordPattern.Match(spec.Trim());
            if (!m.Success)
                return false;
            if (!int.TryParse(m.Groups[2].Value, out int cx) || !int.TryParse(m.Groups[3].Value, out int cy))
                return false;
            coord = new Point(cx, cy);
            namePrefix = m.Groups[1].Value.Trim();
            return true;
        }

        private static string BuildingDisplayName(Building b)
        {
            string display = TokenParser.ParseText(b.GetData()?.Name);
            return string.IsNullOrWhiteSpace(display) ? b.buildingType.Value : display;
        }

        private static string BuildingLabel(Building b)
        {
            string display = BuildingDisplayName(b);
            string type = b.buildingType.Value;
            return display.Equals(type, StringComparison.OrdinalIgnoreCase) ? type : $"{display}({type})";
        }

        /// <summary>照 CarpenterMenu 的规则判断建筑能不能搬；能搬返回 null，不能搬返回原因。</summary>
        private static string BuildingMoveBlockedStatus(Farm farm, CarpenterMenu menu, Building b)
        {
            if (b.daysOfConstructionLeft.Value > 0)
                return $"施工中（还剩 {b.daysOfConstructionLeft.Value} 天）不可搬";
            if (!menu.hasPermissionsToMove(b))
            {
                if (!farm.greenhouseUnlocked.Value && b is GreenhouseBuilding)
                    return "温室未修复解锁，不可搬";
                return "无权限搬（联机需要主机在设置里开启农夫移动建筑权限）";
            }
            return null;
        }

        private static string FormatFarmBuildings(Farm farm, CarpenterMenu menu, IEnumerable<Building> buildings) =>
            string.Join("\n", buildings.Select(b =>
            {
                string blocked = BuildingMoveBlockedStatus(farm, menu, b);
                return $"- {BuildingLabel(b)} 在 ({b.tileX.Value},{b.tileY.Value})（{b.tilesWide.Value}x{b.tilesHigh.Value}）"
                    + (blocked != null ? $"【{blocked}】" : "");
            }));

        /// <summary>
        /// 和 GameLocation.isBuildable 一致的农场格子检查，但不依赖 Game1.currentLocation == farm，
        /// 并且忽略正在移动的建筑自身原来占的格子（与 buildStructure 一致）。
        /// </summary>
        private static bool IsFarmTileBuildable(Farm farm, Vector2 v, Building moving, bool onlyNeedsToBePassable = false, bool checkPlayers = true)
        {
            if (farm.buildings.Contains(moving) && moving.occupiesTile(v))
                return true;
            Rectangle buildableRect = farm.GetBuildableRectangle();
            if (buildableRect != Rectangle.Empty && !buildableRect.Contains((int)v.X, (int)v.Y))
                return false;
            if (!farm.isTileOnMap(v))
                return false;
            if (onlyNeedsToBePassable)
                return farm.isTilePassable(v) && !farm.IsTileOccupiedBy(v, CollisionMask.All, CollisionMask.All);
            Building buildingAt = farm.getBuildingAt(v);
            if (buildingAt != null && buildingAt != moving && !buildingAt.isMoving)
                return false;
            bool canPlace = farm.CanItemBePlacedHere(v, itemIsPassable: false, CollisionMask.All, ~CollisionMask.Objects, useFarmerTile: checkPlayers)
                || farm.getObjectAtTile((int)v.X, (int)v.Y)?.QualifiedItemId == "(O)590";
            if (!canPlace)
                return false;
            string prop = farm.doesTileHavePropertyNoNull((int)v.X, (int)v.Y, "Buildable", "Back");
            if (farm.HasMapPropertyWithValue("LooserBuildRestrictions"))
                return !prop.Equals("f", StringComparison.OrdinalIgnoreCase);
            if (prop.Equals("t", StringComparison.OrdinalIgnoreCase) || prop.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;
            if (farm.doesTileHaveProperty((int)v.X, (int)v.Y, "Diggable", "Back") != null && !prop.Equals("f", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static string ExplainTileBlock(Farm farm, Vector2 v, Building moving, bool checkPlayers)
        {
            int tx = (int)v.X, ty = (int)v.Y;
            Rectangle buildableRect = farm.GetBuildableRectangle();
            if (!farm.isTileOnMap(v) || (buildableRect != Rectangle.Empty && !buildableRect.Contains(tx, ty)))
                return $"({tx},{ty}) 超出农场可建造区域";
            Building other = farm.getBuildingAt(v);
            if (other != null && other != moving && !other.isMoving)
                return $"({tx},{ty}) 压到已有建筑 {BuildingLabel(other)} ({other.tileX.Value},{other.tileY.Value})";
            if (checkPlayers && farm.farmers.Any(f => f.Tile == v))
                return $"({tx},{ty}) 有玩家站着，先走开一点";
            if (farm.animals.Values.Any(a => a.Tile == v))
                return $"({tx},{ty}) 有动物站着挡路";
            if (farm.objects.TryGetValue(v, out var obj) && obj.QualifiedItemId != "(O)590")
                return $"({tx},{ty}) 有物体挡路（{obj.DisplayName}）";
            if (farm.terrainFeatures.TryGetValue(v, out var tf) && tf is not Grass)
                return $"({tx},{ty}) 有树/耕地/地形挡路";
            var tileRect = new Rectangle(tx * 64 + 1, ty * 64 + 1, 62, 62);
            if (farm.resourceClumps.Any(rc => rc.getBoundingBox().Intersects(tileRect)))
                return $"({tx},{ty}) 有大树桩或大石头挡路";
            if (farm.largeTerrainFeatures.Any(ltf => ltf.getBoundingBox().Intersects(tileRect)))
                return $"({tx},{ty}) 有灌木挡路";
            return $"({tx},{ty}) 不是可建造地面（如水、悬崖、边缘或不可建区域）";
        }

        /// <summary>按游戏 buildStructure + ConfirmBuildingAccessibility 规则检查能否搬到 dest；能放返回 null，不能放返回具体原因。</summary>
        private string ExplainMoveBlockReason(Farm farm, Building b, Point dest, CarpenterMenu menu, bool checkPlayers)
        {
            // 先记住“动物站着”这种临时阻挡，继续把全部静态障碍与农舍可达性查完，避免临时动物掩盖真正的硬阻挡导致白跑一趟 Robin
            string animalBlock = null;
            for (int dy = 0; dy < b.tilesHigh.Value; dy++)
                for (int dx = 0; dx < b.tilesWide.Value; dx++)
                {
                    var v = new Vector2(dest.X + dx, dest.Y + dy);
                    if (!IsFarmTileBuildable(farm, v, b, false, checkPlayers))
                    {
                        string why = ExplainTileBlock(farm, v, b, checkPlayers);
                        if (why.Contains("动物站着"))
                        {
                            animalBlock ??= why;
                            continue;
                        }
                        return why;
                    }
                }
            foreach (var extra in b.GetAdditionalPlacementTiles())
                foreach (var p in extra.TileArea.GetPoints())
                {
                    var v = new Vector2(dest.X + p.X, dest.Y + p.Y);
                    if (!IsFarmTileBuildable(farm, v, b, extra.OnlyNeedsToBePassable, checkPlayers))
                    {
                        string why = $"附加占地/台阶格 {ExplainTileBlock(farm, v, b, checkPlayers)}";
                        if (why.Contains("动物站着"))
                        {
                            animalBlock ??= why;
                            continue;
                        }
                        return why;
                    }
                }
            if (b.humanDoor.Value != new Point(-1, -1))
            {
                var doorFront = new Vector2(dest.X + b.humanDoor.X, dest.Y + b.humanDoor.Y + 1);
                if (!(farm.buildings.Contains(b) && b.occupiesTile(doorFront))
                    && !IsFarmTileBuildable(farm, doorFront, b, false, checkPlayers)
                    && !farm.isPath(doorFront))
                {
                    string why = ExplainTileBlock(farm, doorFront, b, checkPlayers);
                    if (why.Contains("动物站着"))
                        animalBlock ??= $"门口前 {why}";
                    else
                        return $"门口前 ({(int)doorFront.X},{(int)doorFront.Y}) 被挡住（必须是空地或小路）";
                }
            }
            string prevent = b.isThereAnythingtoPreventConstruction(farm, new Vector2(dest.X, dest.Y));
            if (prevent != null)
                return prevent;
            if (b.buildingType.Value == "Farmhouse")
            {
                var movingField = reflection.GetField<bool>(b, "_isMoving");
                bool prevMoving = movingField.GetValue();
                Building prevTarget = menu.buildingToMove;
                try
                {
                    movingField.SetValue(true);
                    menu.buildingToMove = b;
                    if (!menu.ConfirmBuildingAccessibility(new Vector2(dest.X, dest.Y)))
                        return $"农舍放在 ({dest.X},{dest.Y}) 后门口走不到农场出口，游戏不允许这样放";
                }
                finally
                {
                    movingField.SetValue(prevMoving);
                    menu.buildingToMove = prevTarget;
                }
            }
            return animalBlock;
        }

        /// <summary>找出几个农场地图上可放下该建筑且分散开的合法空位供 AI 参考（不强制靠近同类，也不替 AI 决定）。</summary>
        private List<Point> SuggestMoveSpots(Farm farm, Building target, CarpenterMenu menu, int maxCount = 5)
        {
            int w = Pathfinder.MapWidth(farm), h = Pathfinder.MapHeight(farm);
            int bw = target.tilesWide.Value, bh = target.tilesHigh.Value;
            var house = farm.GetMainFarmHouseEntry();
            bool checkPlayers = Loc == farm;
            var valid = new List<(Point p, int priority, int dist)>();
            for (int cy = 1; cy < h - bh; cy++)
                for (int cx = 1; cx < w - bw; cx++)
                {
                    if (cx == target.tileX.Value && cy == target.tileY.Value)
                        continue;
                    var p = new Point(cx, cy);
                    if (ExplainMoveBlockReason(farm, target, p, menu, checkPlayers) != null)
                        continue;
                    // 优先把门口前方不是水、不挡其他建筑门口的位置排前面，但不做硬性限制
                    bool doorClear = true;
                    for (int dx = 0; dx < bw && doorClear; dx++)
                        if (farm.isWaterTile(cx + dx, cy + bh))
                            doorClear = false;
                    var fp = new Rectangle(cx, cy, bw, bh);
                    bool blocksOtherDoor = farm.buildings.Any(other => other != target
                        && new Rectangle(other.tileX.Value, other.tileY.Value + other.tilesHigh.Value, other.tilesWide.Value, 2).Intersects(fp));
                    int prio = (doorClear ? 0 : 2) + (blocksOtherDoor ? 1 : 0);
                    valid.Add((p, prio, Util.Manhattan(p, house)));
                }
            int minSpread = Math.Max(8, bw + bh);
            var picked = new List<Point>();
            foreach (var (p, _, _) in valid.OrderBy(v => v.priority).ThenBy(v => v.dist))
            {
                if (picked.All(q => Util.Manhattan(p, q) >= minSpread))
                {
                    picked.Add(p);
                    if (picked.Count >= maxCount)
                        break;
                }
            }
            if (picked.Count < maxCount)
            {
                foreach (var (p, _, _) in valid.OrderBy(v => v.priority).ThenBy(v => v.dist))
                {
                    if (!picked.Contains(p))
                    {
                        picked.Add(p);
                        if (picked.Count >= maxCount)
                            break;
                    }
                }
            }
            return picked;
        }

        public IEnumerable<object> MoveBuilding(string buildingSpec, int? x, int? y)
        {
            var o = new Outcome();
            var farm = Util.TryGetFarm();
            if (farm == null)
            {
                yield return ActionResult.Fail("当前找不到农场场景（可能正在切换窗口、切图或世界尚未完全加载），请稍候再试");
                yield break;
            }
            var menu = new CarpenterMenu("Robin", farm);
            if (farm.buildings.Count == 0)
            {
                yield return ActionResult.Fail("农场上没有任何建筑");
                yield break;
            }
            if (string.IsNullOrWhiteSpace(buildingSpec))
            {
                yield return ActionResult.Fail("请指定要移动的建筑（传类型名或坐标，如 \"Coop\" 或 \"50,15\"）和目标坐标 x,y。当前农场上的建筑：\n"
                    + FormatFarmBuildings(farm, menu, farm.buildings));
                yield break;
            }

            // 1. 查找目标建筑（支持坐标或中英文名；同类多个时要求用坐标区分）
            Building target = null;
            if (TryParseBuildingCoord(buildingSpec, out var coord, out _))
            {
                target = farm.buildings.FirstOrDefault(b => b.tileX.Value == coord.X && b.tileY.Value == coord.Y)
                    ?? farm.buildings.FirstOrDefault(b => b.occupiesTile(new Vector2(coord.X, coord.Y)));
                if (target == null)
                {
                    yield return ActionResult.Fail($"农场 ({coord.X},{coord.Y}) 处没有建筑。当前农场上的建筑：\n"
                        + FormatFarmBuildings(farm, menu, farm.buildings));
                    yield break;
                }
            }
            else
            {
                string spec = buildingSpec.Trim();
                var matches = farm.buildings.Where(b =>
                    b.buildingType.Value.Equals(spec, StringComparison.OrdinalIgnoreCase)
                    || BuildingDisplayName(b).Equals(spec, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count == 0)
                {
                    matches = farm.buildings.Where(b =>
                        b.buildingType.Value.Contains(spec, StringComparison.OrdinalIgnoreCase)
                        || BuildingDisplayName(b).Contains(spec, StringComparison.OrdinalIgnoreCase)).ToList();
                }
                if (matches.Count == 0)
                {
                    yield return ActionResult.Fail($"农场上没有叫“{spec}”的建筑。当前农场上的建筑：\n"
                        + FormatFarmBuildings(farm, menu, farm.buildings));
                    yield break;
                }
                if (matches.Count > 1)
                {
                    yield return ActionResult.Fail($"农场上有多栋匹配“{spec}”的建筑，请用坐标区分（例如 building=\"{matches[0].tileX.Value},{matches[0].tileY.Value}\"）：\n"
                        + FormatFarmBuildings(farm, menu, matches));
                    yield break;
                }
                target = matches[0];
            }

            string label = BuildingLabel(target);
            // 2. 出门前先检查游戏规则是否允许搬动
            if (BuildingMoveBlockedStatus(farm, menu, target) is string blocked)
            {
                yield return ActionResult.Fail($"{label}（在 ({target.tileX.Value},{target.tileY.Value})）{blocked}。这次没有出门");
                yield break;
            }

            // 3. 没传新位置：给出几个合法空位供 AI 自己选（不替 AI 决定、不强制靠近同类）
            if (!x.HasValue || !y.HasValue)
            {
                var spots = SuggestMoveSpots(farm, target, menu, 5);
                string spotHint = spots.Count > 0
                    ? $"农场上有几个可放的空位供参考：{string.Join("、", spots.Select(p => $"({p.X},{p.Y})"))}（你也可以自己选农场地图上任意合规的空位）。"
                    : "目前农场上找不到能放下它的空位，可能需要先 clear_area 清出一块。";
                yield return ActionResult.Fail($"要移动 {label}（当前在 ({target.tileX.Value},{target.tileY.Value})，占地 {target.tilesWide.Value}x{target.tilesHigh.Value}），请传目标左上角坐标 x,y。{spotHint}这次没有出门");
                yield break;
            }

            var dest = new Point(x.Value, y.Value);
            if (dest.X == target.tileX.Value && dest.Y == target.tileY.Value)
            {
                yield return ActionResult.Fail($"{label} 已经在 ({dest.X},{dest.Y}) 了，不用搬。这次没有出门");
                yield break;
            }

            // 出门前先检查目标位置静态条件，明显放不下就不用白跑一趟 Robin
            string preBlock = ExplainMoveBlockReason(farm, target, dest, menu, checkPlayers: Loc == farm);
            if (preBlock != null && !preBlock.Contains("动物站着"))
            {
                yield return ActionResult.Fail($"({dest.X},{dest.Y}) 放不下 {label}（{target.tilesWide.Value}x{target.tilesHigh.Value}，坐标是左上角）：{preBlock}。这次没有出门");
                yield break;
            }

            // 4. 像玩家一样走去找 Robin（她在木匠铺柜台时才能搬）
            foreach (var s in GoToShopkeeper("ScienceHouse", "Robin", "Carpenter", o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail(o.Message);
                yield break;
            }

            // 路上可能发生状态变化（如联机权限或建筑变更），再核对一次
            if (!farm.buildings.Contains(target))
            {
                yield return ActionResult.Fail($"{label} 已经不在农场上了");
                yield break;
            }
            if (BuildingMoveBlockedStatus(farm, menu, target) is string blockedNow)
            {
                yield return ActionResult.Fail($"{label} {blockedNow}");
                yield break;
            }

            // 5. 和游戏一样：确认之后回到农场地图执行放置（GameLocation.isBuildable 依赖 Game1.currentLocation == farm）
            if (Loc != farm)
            {
                foreach (var s in TravelInner("Farm", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail("去农场失败：" + o.Message);
                    yield break;
                }
            }

            // 6. 照 CarpenterMenu.receiveLeftClick(CarpentryAction.Move) 的流程执行移动
            var oldPos = new Point(target.tileX.Value, target.tileY.Value);
            var destVec = new Vector2(dest.X, dest.Y);
            bool moved = false;
            string failReason = null;
            menu.buildingToMove = target;
            target.isMoving = true;
            try
            {
                if (!menu.ConfirmBuildingAccessibility(destVec))
                    failReason = $"农舍放在 ({dest.X},{dest.Y}) 后门口走不到农场出口，游戏不允许这样放";
                else if (farm.buildStructure(target, destVec, Player))
                    moved = true;
                else
                    failReason = ExplainMoveBlockReason(farm, target, dest, menu, checkPlayers: true)
                        ?? $"({dest.X},{dest.Y}) 放不下 {label}（{target.tilesWide.Value}x{target.tilesHigh.Value}，坐标是左上角）";
            }
            finally
            {
                if (moved)
                {
                    // 触发 Building.OnEndMove() -> SendBuildingMovedEvent -> Farm.OnBuildingMoved（含农舍/温室/鱼塘/出货箱/联机同步）
                    target.isMoving = false;
                }
                else
                {
                    // 失败时不触发 OnEndMove()，避免误标 greenhouseMoved 等副作用
                    reflection.GetField<bool>(target, "_isMoving").SetValue(false);
                }
                menu.buildingToMove = null;
            }

            if (!moved)
            {
                yield return ActionResult.Fail($"没能把 {label} 搬到 ({dest.X},{dest.Y})：{failReason}");
                yield break;
            }

            Game1.playSound("axchop");
            DelayedAction.playSoundAfterDelay("dirtyHit", 50);
            DelayedAction.playSoundAfterDelay("dirtyHit", 150);
            yield return ActionResult.Success($"Robin 把 {label} 从 ({oldPos.X},{oldPos.Y}) 搬到了 ({dest.X},{dest.Y})（免费，当场完成）");
        }

        public IEnumerable<object> UpgradeHouse()
        {
            if (Player.daysUntilHouseUpgrade.Value > 0)
            {
                yield return ActionResult.Fail($"房子正在升级，还要 {Player.daysUntilHouseUpgrade.Value} 天");
                yield break;
            }
            var o = new Outcome();
            foreach (var s in GoToShopkeeper("ScienceHouse", "Robin", "Carpenter", o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail(o.Message);
                yield break;
            }
            if (Game1.IsThereABuildingUnderConstruction("Robin"))
            {
                yield return ActionResult.Fail("Robin 正在施工别的建筑，等完工再来");
                yield break;
            }
            int level = Player.houseUpgradeLevel.Value;
            string need = level switch
            {
                0 => "10000g + 450 木材（第一次升级：有厨房）",
                1 => "65000g + 100 硬木（第二次：育婴室）",
                2 => "100000g（第三次：地窖）",
                _ => null
            };
            if (need == null)
            {
                yield return ActionResult.Fail("房子已经升到最高级了");
                yield break;
            }
            int moneyBefore = Player.Money;
            // 游戏自己的“升级房子”确认逻辑：检查钱和材料、扣除、Robin 说话
            reflection.GetMethod(Loc, "houseUpgradeAccept").Invoke();
            foreach (var s in WaitTicks(20))
                yield return s;
            string said = Game1.activeClickableMenu is DialogueBox db ? db.getCurrentString() : "";
            foreach (var s in CloseDialogues())
                yield return s;
            yield return Player.daysUntilHouseUpgrade.Value > 0
                ? ActionResult.Success($"Robin 开始升级房子（花费 {moneyBefore - Player.Money}g 和材料），{Player.daysUntilHouseUpgrade.Value} 天后完工")
                : ActionResult.Fail($"没能升级（需要 {need}）：{said}");
        }
    }
}
