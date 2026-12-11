using System;
using System.Collections.Generic;
using System.Linq;
using StardewValley;

namespace BlindWhaleFarmer
{
    /// <summary>
    /// 从游戏数据 Data/Events/* 解析村民心事件前置条件，供 gift_info 查询“好感已够但未看”的心事件与群体 10 心事件状态。
    /// 纯解析与筛选逻辑独立于 Game1，便于离线单测。
    /// </summary>
    internal static class HeartEvents
    {
        internal sealed record HeartEventSpec(
            string EventId,
            string Location,
            IReadOnlyList<(string Npc, int MinPoints)> FriendshipReqs,
            int? StartTime,
            int? EndTime,
            string Weather,
            IReadOnlyList<string> RequiredSeasons,
            IReadOnlyList<string> ExcludedSeasons,
            IReadOnlyList<string> RequiredDaysOfWeek,
            IReadOnlyList<string> ExcludedDaysOfWeek,
            IReadOnlyList<string> RequiredEvents,
            IReadOnlyList<string> ExcludedEvents,
            IReadOnlyList<string> RequiredMail,
            IReadOnlyList<string> ExcludedMail,
            IReadOnlyList<string> DatingNpcs,
            IReadOnlyList<string> SpouseNpcs,
            IReadOnlyList<string> NotSpouseNpcs,
            IReadOnlyList<string> RoommateNpcs,
            IReadOnlyList<string> RequiredItems,
            IReadOnlyList<string> PresentNpcs,
            int? MinYear,
            int? RequiredDayOfMonth,
            string RequiredGender,
            bool NeedsUpgradedHouse);

        internal sealed record PlayerEventContext(
            string NpcName,
            int FriendshipPoints,
            bool IsDating,
            string Spouse,
            bool IsMale,
            int Year,
            IReadOnlySet<string> EventsSeen,
            IReadOnlySet<string> MailReceived,
            IReadOnlyDictionary<string, int> AllFriendships,
            bool HasRabbitsFoot);

        private static readonly HashSet<string> GroupTenHeartEventIds = new(StringComparer.Ordinal)
        {
            "195099", "195013", // 男生群体 10 心（Saloon：带/不带兔子的脚）
            "195019", "195012", // 女生群体 10 心（HaleyHouse：带/不带兔子的脚）
        };

        // 对照原版 Data/Events/Saloon（195099/195013）与 Data/Events/HaleyHouse（195019/195012）
        private static readonly string[] Bachelors = { "Shane", "Sebastian", "Sam", "Harvey", "Alex", "Elliott" };
        private static readonly string[] BachelorTenHeartEvents = { "911526", "528052", "9581348", "43", "384882", "233104" };
        private static readonly string[] Bachelorettes = { "Haley", "Emily", "Penny", "Abigail", "Leah", "Maru" };
        private static readonly string[] BacheloretteTenHeartEvents = { "38", "2123343", "10", "901756", "54", "15" };

        private static List<HeartEventSpec> cachedEvents;

        internal static void ClearCache() => cachedEvents = null;

        internal static bool IsGroupTenHeartEvent(string eventId) =>
            !string.IsNullOrEmpty(eventId) && GroupTenHeartEventIds.Contains(eventId);

        /// <summary>解析一条 Data/Events/&lt;Location&gt; 键；不含好感条件（f / Friendship）时返回 null。</summary>
        internal static HeartEventSpec ParseEventKey(string location, string key)
        {
            if (string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(key))
                return null;
            var parts = key.Split('/');
            if (parts.Length < 2)
                return null;
            string eventId = parts[0].Trim();
            if (string.IsNullOrEmpty(eventId) || eventId.Equals("none", StringComparison.OrdinalIgnoreCase)
                || eventId.StartsWith("fork", StringComparison.OrdinalIgnoreCase) || eventId.Contains(' '))
                return null;

            var friendshipReqs = new List<(string Npc, int MinPoints)>();
            int? startTime = null, endTime = null;
            string weather = null;
            var reqSeasons = new List<string>();
            var excSeasons = new List<string>();
            var reqDays = new List<string>();
            var excDays = new List<string>();
            var reqEvents = new List<string>();
            var excEvents = new List<string>();
            var reqMail = new List<string>();
            var excMail = new List<string>();
            var dating = new List<string>();
            var spouse = new List<string>();
            var notSpouse = new List<string>();
            var roommate = new List<string>();
            var reqItems = new List<string>();
            var presentNpcs = new List<string>();
            int? minYear = null, reqDayOfMonth = null;
            string reqGender = null;
            bool needsUpgradedHouse = false;

            for (int i = 1; i < parts.Length; i++)
            {
                var tokens = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0)
                    continue;
                string op = tokens[0];
                switch (op)
                {
                    case "f":
                    case "Friendship":
                        for (int j = 1; j + 1 < tokens.Length; j += 2)
                        {
                            if (int.TryParse(tokens[j + 1], out int pts) && pts > 0)
                                friendshipReqs.Add((tokens[j], pts));
                        }
                        break;
                    case "t":
                    case "Time":
                        if (tokens.Length >= 3 && int.TryParse(tokens[1], out int t1) && int.TryParse(tokens[2], out int t2))
                        {
                            startTime = t1;
                            endTime = t2;
                        }
                        break;
                    case "w":
                    case "Weather":
                        if (tokens.Length >= 2)
                            weather = tokens[1];
                        break;
                    case "Season":
                        for (int j = 1; j < tokens.Length; j++)
                            reqSeasons.Add(tokens[j]);
                        break;
                    case "z":
                    case "NotSeason":
                    case "!Season":
                        for (int j = 1; j < tokens.Length; j++)
                            excSeasons.Add(tokens[j]);
                        break;
                    case "DayOfWeek":
                        for (int j = 1; j < tokens.Length; j++)
                            reqDays.Add(tokens[j]);
                        break;
                    case "d":
                    case "NotDayOfWeek":
                    case "!DayOfWeek":
                        for (int j = 1; j < tokens.Length; j++)
                            excDays.Add(tokens[j]);
                        break;
                    case "e":
                    case "SawEvent":
                        for (int j = 1; j < tokens.Length; j++)
                            reqEvents.Add(tokens[j]);
                        break;
                    case "k":
                    case "NotSawEvent":
                    case "!SawEvent":
                        for (int j = 1; j < tokens.Length; j++)
                            excEvents.Add(tokens[j]);
                        break;
                    case "n":
                    case "LocalMail":
                    case "Hn":
                    case "HostMail":
                    case "*n":
                    case "HostOrLocalMail":
                        if (tokens.Length >= 2)
                            reqMail.Add(tokens[1]);
                        break;
                    case "l":
                    case "NotLocalMail":
                    case "!LocalMail":
                    case "Hl":
                    case "NotHostMail":
                    case "*l":
                    case "NotHostOrLocalMail":
                        if (tokens.Length >= 2)
                            excMail.Add(tokens[1]);
                        break;
                    case "D":
                    case "Dating":
                        if (tokens.Length >= 2)
                            dating.Add(tokens[1]);
                        break;
                    case "O":
                    case "Spouse":
                        if (tokens.Length >= 2)
                            spouse.Add(tokens[1]);
                        break;
                    case "o":
                    case "NotSpouse":
                    case "!Spouse":
                        if (tokens.Length >= 2)
                            notSpouse.Add(tokens[1]);
                        break;
                    case "R":
                    case "Roommate":
                        if (tokens.Length >= 2)
                            roommate.Add(tokens[1]);
                        break;
                    case "i":
                    case "HasItem":
                        if (tokens.Length >= 2)
                            reqItems.Add(tokens[1]);
                        break;
                    case "p":
                    case "NpcVisibleHere":
                        if (tokens.Length >= 2)
                            presentNpcs.Add(tokens[1]);
                        break;
                    case "y":
                    case "Year":
                        if (tokens.Length >= 2 && int.TryParse(tokens[1], out int yr))
                            minYear = yr;
                        break;
                    case "u":
                    case "DayOfMonth":
                        if (tokens.Length >= 2 && int.TryParse(tokens[1], out int dom))
                            reqDayOfMonth = dom;
                        break;
                    case "g":
                    case "Gender":
                        if (tokens.Length >= 2)
                            reqGender = tokens[1];
                        break;
                    case "L":
                    case "InUpgradedHouse":
                        needsUpgradedHouse = true;
                        break;
                }
            }

            if (friendshipReqs.Count == 0)
                return null;

            return new HeartEventSpec(
                eventId, location, friendshipReqs, startTime, endTime, weather,
                reqSeasons, excSeasons, reqDays, excDays, reqEvents, excEvents,
                reqMail, excMail, dating, spouse, notSpouse, roommate,
                reqItems, presentNpcs, minYear, reqDayOfMonth, reqGender, needsUpgradedHouse);
        }

        private static string FormatWeather(string w) => (w ?? "").ToLowerInvariant() switch
        {
            "sunny" => "晴天",
            "rainy" => "雨天",
            "storm" => "雷雨",
            "snow" => "下雪",
            "wind" => "大风",
            "" => null,
            _ => w
        };

        private static string FormatSeason(string s) => (s ?? "").ToLowerInvariant() switch
        {
            "spring" => "春",
            "summer" => "夏",
            "fall" => "秋",
            "winter" => "冬",
            _ => s
        };

        private static string FormatDayOfWeek(string d) => (d ?? "").ToLowerInvariant() switch
        {
            "mon" or "monday" => "周一",
            "tue" or "tuesday" => "周二",
            "wed" or "wednesday" => "周三",
            "thu" or "thursday" => "周四",
            "fri" or "friday" => "周五",
            "sat" or "saturday" => "周六",
            "sun" or "sunday" => "周日",
            _ => d
        };

        private static string FormatTimeRange(int? start, int? end)
        {
            if (start == null || end == null)
                return null;
            static string Fmt(int t) => $"{t / 100}:{t % 100:00}";
            return $"{Fmt(start.Value)}-{Fmt(end.Value)}";
        }

        private static bool IsEventBlockedPermanently(HeartEventSpec ev, PlayerEventContext ctx)
        {
            if (ctx.EventsSeen.Contains(ev.EventId))
                return true;
            if (ev.ExcludedEvents.Any(ctx.EventsSeen.Contains))
                return true;
            if (ev.ExcludedMail.Any(ctx.MailReceived.Contains))
                return true;
            if (ev.SpouseNpcs.Count > 0 && !ev.SpouseNpcs.Any(s => s.Equals(ctx.Spouse, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (ev.NotSpouseNpcs.Any(s => s.Equals(ctx.Spouse, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (ev.RoommateNpcs.Count > 0 && !ev.RoommateNpcs.Any(s => s.Equals(ctx.Spouse, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(ev.RequiredGender))
            {
                bool wantMale = ev.RequiredGender.Equals("male", StringComparison.OrdinalIgnoreCase);
                bool wantFemale = ev.RequiredGender.Equals("female", StringComparison.OrdinalIgnoreCase);
                if ((wantMale && !ctx.IsMale) || (wantFemale && ctx.IsMale))
                    return true;
            }
            return false;
        }

        private static string FormatSingleEvent(HeartEventSpec ev, int reqPoints, PlayerEventContext ctx)
        {
            int hearts = reqPoints / 250;
            var conds = new List<string>();
            if (FormatTimeRange(ev.StartTime, ev.EndTime) is string timeStr)
                conds.Add(timeStr);
            if (FormatWeather(ev.Weather) is string weatherStr)
                conds.Add(weatherStr);
            if (ev.RequiredSeasons.Count > 0)
                conds.Add("仅" + string.Join("/", ev.RequiredSeasons.Select(FormatSeason)) + "季");
            if (ev.ExcludedSeasons.Count > 0)
                conds.Add("非" + string.Join("/", ev.ExcludedSeasons.Select(FormatSeason)) + "季");
            if (ev.RequiredDaysOfWeek.Count > 0)
                conds.Add(string.Join("/", ev.RequiredDaysOfWeek.Select(FormatDayOfWeek)));
            if (ev.ExcludedDaysOfWeek.Count > 0)
                conds.Add("非" + string.Join("/", ev.ExcludedDaysOfWeek.Select(FormatDayOfWeek)));
            if (ev.RequiredDayOfMonth is int dom)
                conds.Add($"{dom}日");
            if (ev.MinYear is int yr && ctx.Year < yr)
                conds.Add($"第{yr}年起");
            if (ev.PresentNpcs.Any(p => p.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase)))
                conds.Add("需其在场");
            if (ev.DatingNpcs.Any(d => d.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase)) && !ctx.IsDating)
                conds.Add("需先送花束恋爱");
            if (ev.RequiredMail.Any(m => !ctx.MailReceived.Contains(m)))
                conds.Add("需先收信");
            if (ev.RequiredEvents.Any(e => !ctx.EventsSeen.Contains(e)))
                conds.Add("需先看前置事件");
            if (ev.NeedsUpgradedHouse)
                conds.Add("需升级农舍");
            if (ev.RequiredItems.Count > 0)
            {
                string items = string.Join("/", ev.RequiredItems.Select(id => id is "446" or "(O)446" ? "兔子的脚" : id));
                conds.Add($"需携带{items}");
            }
            string detail = conds.Count > 0 ? $"（{string.Join("，", conds)}）" : "";
            return $"{hearts}心：{ev.Location}{detail}";
        }

        /// <summary>生成某个村民的待触发心事件与群体 10 心事件提示（无相关信息时返回 null）。</summary>
        internal static string FormatNpcHeartEvents(IReadOnlyList<HeartEventSpec> allEvents, PlayerEventContext ctx, int maxItems = 5)
        {
            if (allEvents == null || ctx == null || string.IsNullOrWhiteSpace(ctx.NpcName))
                return null;

            var lines = new List<string>();
            var eligible = new List<(HeartEventSpec ev, int reqPoints)>();
            bool hasTenHeartEvent = false;
            bool seenTenHeartEvent = false;

            foreach (var ev in allEvents)
            {
                if (IsGroupTenHeartEvent(ev.EventId))
                    continue;
                var match = ev.FriendshipReqs.FirstOrDefault(r => r.Npc.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase));
                if (match.Npc == null || match.MinPoints < 250)
                    continue;

                if (match.MinPoints >= 2500 && match.MinPoints < 3500)
                {
                    hasTenHeartEvent = true;
                    if (ctx.EventsSeen.Contains(ev.EventId))
                        seenTenHeartEvent = true;
                }

                if (ctx.FriendshipPoints < match.MinPoints)
                    continue;
                // 若事件同时要求其他 NPC 好感，检查是否满足
                bool othersOk = true;
                foreach (var other in ev.FriendshipReqs)
                {
                    if (other.Npc.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!ctx.AllFriendships.TryGetValue(other.Npc, out int otherPts) || otherPts < other.MinPoints)
                    {
                        othersOk = false;
                        break;
                    }
                }
                if (!othersOk)
                    continue;
                if (IsEventBlockedPermanently(ev, ctx))
                    continue;

                eligible.Add((ev, match.MinPoints));
            }

            // 同一地点同一心数若有多个等价条目，按 EventId 去重
            eligible = eligible
                .GroupBy(x => x.ev.EventId, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderByDescending(x => x.reqPoints)
                .ThenBy(x => x.ev.Location, StringComparer.Ordinal)
                .ToList();

            if (eligible.Count > 0)
            {
                int limit = Math.Max(1, maxItems);
                var shown = eligible.Take(limit).Select(x => FormatSingleEvent(x.ev, x.reqPoints, ctx));
                string suffix = eligible.Count > limit ? $"；另有 {eligible.Count - limit} 个较低心事件未看" : "";
                lines.Add("待触发心事件：" + string.Join("；", shown) + suffix);
            }
            else if (ctx.FriendshipPoints >= 2500 && hasTenHeartEvent && seenTenHeartEvent)
            {
                lines.Add("心事件：10 心事件已看过，当前无待触发心事件");
            }

            if (FormatGroupTenHeartHint(ctx) is string groupHint)
                lines.Add(groupHint);

            return lines.Count > 0 ? string.Join("\n", lines) : null;
        }

        /// <summary>群体 10 心事件状态与触发提示（男：Saloon 195099/195013；女：HaleyHouse 195019/195012）。</summary>
        internal static string FormatGroupTenHeartHint(PlayerEventContext ctx)
        {
            if (ctx == null || ctx.FriendshipPoints < 2500)
                return null;
            bool isBachelor = Bachelors.Any(n => n.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase));
            bool isBachelorette = !isBachelor && Bachelorettes.Any(n => n.Equals(ctx.NpcName, StringComparison.OrdinalIgnoreCase));
            if (!isBachelor && !isBachelorette)
                return null;

            string[] group = isBachelor ? Bachelors : Bachelorettes;
            string[] personalIds = isBachelor ? BachelorTenHeartEvents : BacheloretteTenHeartEvents;
            string where = isBachelor ? "Saloon" : "HaleyHouse";
            string label = isBachelor ? "单身男性" : "单身女性";
            bool groupSeen = isBachelor
                ? ctx.EventsSeen.Contains("195099") || ctx.EventsSeen.Contains("195013")
                : ctx.EventsSeen.Contains("195019") || ctx.EventsSeen.Contains("195012");

            int tenHeartCount = group.Count(n => ctx.AllFriendships.TryGetValue(n, out int pts) && pts >= 2500);
            if (groupSeen)
                return tenHeartCount >= 2 ? $"群体 10 心事件（{label}·{where}）：已看过" : null;

            if (!string.IsNullOrEmpty(ctx.Spouse) || tenHeartCount < group.Length)
                return null;

            int seenPersonal = personalIds.Count(ctx.EventsSeen.Contains);
            if (seenPersonal < personalIds.Length)
                return $"群体 10 心事件（{label}）：6 人均已 10 心，看完剩余 {personalIds.Length - seenPersonal} 个个人 10 心事件后，带兔子的脚进 {where} 触发和平结局";

            return ctx.HasRabbitsFoot
                ? $"群体 10 心事件（{label}）：已满足条件，进 {where} 触发（背包已有兔子的脚，将走和平结局且不消耗）"
                : $"群体 10 心事件（{label}）：已满足条件，进 {where} 触发；⚠ 建议先带兔子的脚（(O)446，不消耗），不带会触发全员冷战一周结局";
        }

        /// <summary>从当前游戏内容加载全部地点事件表中的心事件（带缓存）。</summary>
        internal static IReadOnlyList<HeartEventSpec> LoadAllHeartEvents()
        {
            if (cachedEvents != null)
                return cachedEvents;
            var list = new List<HeartEventSpec>();
            var locNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Game1.locations != null)
            {
                foreach (var loc in Game1.locations)
                {
                    if (!string.IsNullOrWhiteSpace(loc?.Name))
                        locNames.Add(loc.Name);
                }
            }
            locNames.Add("FarmHouse");
            locNames.Add("Trailer");

            foreach (string locName in locNames)
            {
                string asset = "Data\\Events\\" + locName;
                Dictionary<string, string> dict = null;
                try
                {
                    if (Game1.content.DoesAssetExist<Dictionary<string, string>>(asset))
                        dict = Game1.content.Load<Dictionary<string, string>>(asset);
                }
                catch
                {
                    // 个别地点没有事件表或模组资源异常时跳过
                }
                if (dict == null)
                    continue;
                foreach (string key in dict.Keys)
                {
                    if (ParseEventKey(locName, key) is HeartEventSpec spec)
                        list.Add(spec);
                }
            }
            cachedEvents = list;
            return cachedEvents;
        }

        /// <summary>用当前玩家状态查询某个村民的心事件提示。</summary>
        internal static string DescribeForNpc(NPC npc, Friendship f)
        {
            if (npc == null || f == null || Game1.player == null)
                return null;
            var p = Game1.player;
            var allFriendships = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in p.friendshipData.Keys)
                allFriendships[name] = p.friendshipData[name].Points;
            var eventsSeen = new HashSet<string>(p.eventsSeen, StringComparer.Ordinal);
            var mailReceived = new HashSet<string>(p.mailReceived, StringComparer.Ordinal);
            bool hasFoot = p.Items.ContainsId("(O)446") || (p.ActiveObject != null && ItemRegistry.HasItemId(p.ActiveObject, "(O)446"));
            var ctx = new PlayerEventContext(
                npc.Name, f.Points, f.IsDating(), p.spouse, p.IsMale, Game1.year,
                eventsSeen, mailReceived, allFriendships, hasFoot);
            return FormatNpcHeartEvents(LoadAllHeartEvents(), ctx);
        }
    }
}
