using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Pathfinding;

namespace BlindWhaleFarmer
{
    /// <summary>
    /// 找村民：他现在在哪、怎么追上他。
    /// 联机时只有主机在跑村民的日程，农场工人这边只同步自己所在的地图和常驻地图（农场等），
    /// 别的地图上的村民停在旧位置（没去过的地图就是初始的家里），所以要按今天的日程推算。
    /// </summary>
    internal sealed partial class GameActions
    {
        /// <summary>村民的位置。Live=实时的；ArriveAt=还在路上，估计几点到；Known=false 表示联机时推算不出来，位置可能是旧的。</summary>
        internal readonly record struct VillagerSpot(string Location, Point Tile, bool Live, int? ArriveAt, bool Known);

        /// <summary>日程里的一站：几点出发、去哪、站哪格、路上走多少格。</summary>
        internal readonly record struct ScheduleStop(int Time, string Location, Point Tile, int Steps);

        /// <summary>村民每 10 分钟游戏时间大约走 13 格（420 帧，每帧 2 像素）。</summary>
        private const int NpcTilesPerTenMinutes = 13;

        /// <summary>农场工人推算出来的当天日程，按村民名缓存（算一次要寻路，不便宜）。没有日程的存空表。</summary>
        private static readonly Dictionary<string, List<ScheduleStop>> estimatedSchedules = new();
        private static readonly HashSet<string> failedSchedules = new();
        private static int estimatedDay = -1;

        /// <summary>纯逻辑：按日程推算 now 这一刻他在哪；还在路上时给出估计到达时间。日程为空返回 null。</summary>
        internal static (ScheduleStop stop, int? arriveAt)? EstimateStop(IReadOnlyList<ScheduleStop> stops, int now)
        {
            if (stops == null || stops.Count == 0)
                return null;
            var started = stops.Where(s => s.Time <= now).OrderByDescending(s => s.Time).ToList();
            if (started.Count == 0)
                return null;
            var cur = started[0];
            if (cur.Time <= 0 || cur.Steps <= 0)
                return (cur, null);
            int minutes = (cur.Steps + NpcTilesPerTenMinutes - 1) / NpcTilesPerTenMinutes * 10;
            int arrive = AddGameMinutes(cur.Time, minutes);
            return (cur, arrive > now ? arrive : null);
        }

        private static bool IsFarmhand => Context.IsMultiplayer && !Game1.IsMasterGame;

        /// <summary>这个村民对象的位置是不是实时的。</summary>
        private static bool IsLiveVillager(NPC n) => !IsFarmhand || n?.currentLocation?.IsActiveLocation() == true;

        /// <summary>农场工人这边同一个村民可能在几张地图里各留一份旧的：有实时的就用实时的。</summary>
        private static NPC PreferLive(NPC n)
        {
            if (n == null || IsLiveVillager(n))
                return n;
            NPC live = null;
            Utility.ForEachVillager(c =>
            {
                if (c.Name == n.Name && IsLiveVillager(c))
                    live = c;
                return live == null;
            });
            return live ?? n;
        }

        /// <summary>列村民名单时用：农场工人这边同名的旧影子跳过，每人只列一次。</summary>
        internal static bool IsShadowVillager(NPC n, HashSet<string> seen) =>
            IsFarmhand && (!ReferenceEquals(PreferLive(n), n) || !seen.Add(n.Name));

        private static List<ScheduleStop> ToStops(Dictionary<int, SchedulePathDescription> schedule) =>
            schedule?.Where(kv => !string.IsNullOrEmpty(kv.Value?.targetLocationName))
                .Select(kv => new ScheduleStop(kv.Key, kv.Value.targetLocationName, kv.Value.targetTile, kv.Value.route?.Count ?? 0))
                .OrderBy(s => s.Time).ToList() ?? new List<ScheduleStop>();

        /// <summary>
        /// 村民今天的日程。主机直接读；农场工人手里的日程可能是没有或者别的日子的，
        /// 借游戏自己的 TryLoadSchedule 按今天算一遍，读完把村民原来的日程放回去，不影响游戏。
        /// </summary>
        private static List<ScheduleStop> TodayStops(NPC n)
        {
            if (!IsFarmhand)
                return ToStops(n.Schedule);
            if (estimatedDay != Game1.Date.TotalDays)
            {
                estimatedSchedules.Clear();
                failedSchedules.Clear();
                estimatedDay = Game1.Date.TotalDays;
            }
            if (estimatedSchedules.TryGetValue(n.Name, out var cached))
                return cached;
            var stops = new List<ScheduleStop>();
            var reflection = sharedReflection;
            if (reflection != null)
            {
                var oldSchedule = n.Schedule;
                bool oldFollow = n.followSchedule;
                try
                {
                    if (n.TryLoadSchedule())
                        stops = ToStops(n.Schedule);
                }
                catch
                {
                    // 算不出来就当没有日程，但位置不能当真
                    failedSchedules.Add(n.Name);
                }
                finally
                {
                    reflection.GetProperty<Dictionary<int, SchedulePathDescription>>(n, "Schedule").SetValue(oldSchedule);
                    n.followSchedule = oldFollow;
                }
            }
            estimatedSchedules[n.Name] = stops;
            return stops;
        }

        /// <summary>农场工人：每次替一个村民把今天的日程算好，分摊到很多帧里，免得列名单时一下卡住。</summary>
        internal static void WarmVillagerSchedules()
        {
            if (!IsFarmhand || !Context.IsWorldReady)
                return;
            NPC next = null;
            Utility.ForEachVillager(n =>
            {
                if (n.CanSocialize && (estimatedDay != Game1.Date.TotalDays || !estimatedSchedules.ContainsKey(n.Name)))
                    next = n;
                return next == null;
            });
            if (next != null)
                TodayStops(next);
        }

        /// <summary>他现在在哪。estimate=false 时只用已经算好的日程（列名单用，不现算）。</summary>
        internal static VillagerSpot SpotOf(NPC n, bool estimate = true)
        {
            n = PreferLive(n);
            string here = n.currentLocation?.NameOrUniqueName;
            if (IsLiveVillager(n))
                return new VillagerSpot(here, n.TilePoint, true, null, true);
            if (!estimate && (estimatedDay != Game1.Date.TotalDays || !estimatedSchedules.ContainsKey(n.Name)))
                return new VillagerSpot(here, n.TilePoint, false, null, false);
            return EstimateStop(TodayStops(n), Game1.timeOfDay) is var (stop, arriveAt)
                ? new VillagerSpot(stop.Location, stop.Tile, false, arriveAt, true)
                // 没有日程又没结婚的（法师、矮人、科罗布斯）一直待在原处，旧位置就是对的
                : new VillagerSpot(here, n.TilePoint, false, null, !n.isMarried() && !failedSchedules.Contains(n.Name));
        }

        /// <summary>给 AI 看的位置文字：推算的、可能是旧的都标出来。</summary>
        internal static string WhereText(NPC n)
        {
            var spot = SpotOf(n);
            string loc = spot.Location ?? "未知";
            return spot.Live ? loc
                : !spot.Known ? $"{loc}（联机时位置可能是旧的，到了没人就去别处找）"
                : spot.ArriveAt is int t ? $"{loc}（联机，按今天日程推算：在路上，大约 {Util.TimeString(t)} 到）"
                : $"{loc}（联机，按今天日程推算）";
        }

        /// <summary>他这会儿就在我这张地图、而且走得到的那一片。</summary>
        private static NPC VillagerHere(string internalName)
        {
            var n = Loc?.characters.FirstOrDefault(c => c.Name == internalName);
            return n != null && Exits.IsSameArea(Loc, Player.TilePoint, n.TilePoint) ? n : null;
        }

        /// <summary>他在自己家里、整条路线却规划不出来：多半是在关着的房间里，别让 AI 以为去不了那栋房子。</summary>
        private static string OwnRoomNote(NPC n, VillagerSpot spot, string why) =>
            why?.StartsWith("找不到从") == true && spot.Location == n.DefaultMap
                ? $"（他在屋里的 ({spot.Tile.X},{spot.Tile.Y})，可能在自己房间：和他有 2 心好感才进得去，没到就等他出门）" : "";

        /// <summary>
        /// 走到这个村民所在的地图。每换一张地图就重新看一次他在哪：半路碰上了就停下，他走到别处了就改道，不走到空屋子才发现。
        /// 成功后他就在当前地图的 characters 里；失败时 o 里写明原因和今天的日程。
        /// </summary>
        private IEnumerable<object> ApproachVillager(NPC villager, Outcome o)
        {
            string name = villager.Name, display = villager.displayName;
            var emptyPlaces = new List<string>();
            int redirects = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                villager = FindVillager(name) ?? villager;
                if (VillagerHere(name) != null)
                {
                    o.Succeed();
                    yield break;
                }
                var spot = SpotOf(villager);
                if (spot.Location == null)
                    break;
                if (ModSupport.IsWarpRoom(spot.Location))
                {
                    o.Fail($"{display} 这会儿还没在镇上出场（在后台等待区 {spot.Location}，进不去）。{NpcScheduleHint(villager)}");
                    yield break;
                }
                // 刚去过、没人，推算还是同一个地方：别原地打转
                if (!spot.Live && emptyPlaces.Contains(spot.Location))
                    break;
                bool redirected = false;
                if (Loc.NameOrUniqueName != spot.Location || !Exits.IsSameArea(Loc, Player.TilePoint, spot.Tile))
                {
                    var go = new Outcome();
                    var lastLoc = Loc;
                    foreach (var s in TravelInner(spot.Location, go, targetTile: spot.Tile))
                    {
                        yield return s;
                        if (Loc == lastLoc || Loc == null || Game1.isWarping || Game1.fadeToBlack || Game1.locationRequest != null || !Player.CanMove)
                            continue;
                        lastLoc = Loc;
                        if (Loc.NameOrUniqueName == spot.Location)
                            continue;
                        if (VillagerHere(name) != null
                            || (redirects < 4 && SpotOf(FindVillager(name) ?? villager) is var now && now.Location != null
                                && now.Location != spot.Location && !ModSupport.IsWarpRoom(now.Location)))
                        {
                            redirected = true;
                            break;
                        }
                    }
                    if (redirected)
                    {
                        redirects++;
                        attempt--;
                        Player.Halt();
                        if (Player.isRidingHorse())
                            foreach (var s in Dismount())
                                yield return s;
                        // 碰上他之后他又马上走开的情况也要有个头
                        if (redirects > 8)
                            break;
                        continue;
                    }
                    if (!go.Ok)
                    {
                        o.Fail($"{display} 现在在 {WhereText(villager)}，走过去失败：{go.Message}{OwnRoomNote(villager, spot, go.Message)}。{NpcScheduleHint(villager)}");
                        yield break;
                    }
                }
                // 刚进新地图时村民列表还没刷新（联机时尤其慢）：先等几秒再找。
                // 按日程他正往这里走、半小时内能到，就在这里等他
                int deadline = spot.ArriveAt is int eta && GameMinutesBetween(Game1.timeOfDay, eta) <= DoorWaitMinutes ? AddGameMinutes(eta, 10) : 0;
                for (int wait = 0; wait < 5 * 60 || (Game1.timeOfDay < deadline && wait < 45 * 60); wait++)
                {
                    if (VillagerHere(name) != null)
                    {
                        o.Succeed();
                        yield break;
                    }
                    if (Game1.activeClickableMenu != null || Game1.eventUp)
                        break;
                    yield return null;
                }
                emptyPlaces.Add(Loc.NameOrUniqueName);
            }
            var last = FindVillager(name) ?? villager;
            string eta2 = SpotOf(last).ArriveAt is int at ? $"，按日程他还在路上，大约 {Util.TimeString(at)} 到" : "";
            string visited = emptyPlaces.Count > 0 ? $"去了 {string.Join("、", emptyPlaces.Distinct())}，没见到 {display}{eta2}" : $"没追上 {display}";
            o.Fail(IsFarmhand
                ? $"{visited}。联机时你这边看不到别的地图上村民的实时位置，只能按日程推算；雨天、节日前后和主机那边改过行程时会不准。{NpcScheduleHint(last)}"
                : $"{visited}，他又走到别处了（现在在 {last.currentLocation?.NameOrUniqueName ?? "路上"}）。{NpcScheduleHint(last)}");
        }
    }
}
