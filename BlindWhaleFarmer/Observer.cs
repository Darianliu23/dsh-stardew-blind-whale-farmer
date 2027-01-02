using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.SpecialOrders;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace BlindWhaleFarmer
{
    /// <summary>把游戏画面“翻译”成纯文本，供不带视觉能力的大模型理解。</summary>
    internal sealed class Observer
    {
        private readonly ModConfig config;
        private readonly IReflectionHelper reflection;
        private readonly MainThread main;

        public Observer(ModConfig config, IReflectionHelper reflection, MainThread main)
        {
            this.config = config;
            this.reflection = reflection;
            this.main = main;
        }

        public const string Legend =
            "@你 .可走 #不可走 ~水 D出口/门 N村民 a动物 p宠物/马 M怪物 B建筑 $出货箱 " +
            "o石头/矿 w杂草 /树枝 *可捡的采集品 ?远古斑点/野生姜(用锄头挖) X物品/机器/箱子 &机器有产物可收取 R大型障碍(大树桩/大石头) " +
            "T树 t小树苗 S树桩 F果树 b灌木 \"草 _地板/小路 =空耕地(干) :空耕地(已浇水) v作物(需浇水) c作物(已浇水/不需浇水) !作物可收获 d枯死作物 f家具 L矿洞下楼梯 H矿洞竖井";

        /// <summary>
        /// 每轮都一样的大段内容（箱子、穿戴、田地规划、图例、出口等）上次给过、没变、而且没隔太久就只写一句“没变”，省 token。
        /// full=true（或 MCP 重新连接）时全部重给。
        /// </summary>
        internal const int OnceMinCollapseLength = 80;
        internal const string OnceCollapsedText = "（没变，略；full=true 重看）";

        internal sealed class OnceCache
        {
            private readonly Dictionary<string, (int hash, DateTime at)> lastShown = new();
            private readonly TimeSpan repeatAfter;

            public OnceCache(TimeSpan? repeatAfter = null)
            {
                this.repeatAfter = repeatAfter ?? TimeSpan.FromMinutes(10);
            }

            public void Reset()
            {
                lock (lastShown)
                    lastShown.Clear();
            }

            public string Check(string key, string text, bool showAll, bool record = true, bool allowShortCollapse = false, DateTime? nowUtc = null)
            {
                if (text == null)
                    return null;
                DateTime now = nowUtc ?? DateTime.UtcNow;
                bool canCollapse = allowShortCollapse || text.Length >= OnceMinCollapseLength;
                int h = text.GetHashCode();
                lock (lastShown)
                {
                    if (!showAll && canCollapse && lastShown.TryGetValue(key, out var prev) && prev.hash == h && now - prev.at < repeatAfter)
                        return OnceCollapsedText;
                    if (record)
                        lastShown[key] = (h, now);
                }
                return text;
            }
        }

        private readonly OnceCache onceCache = new();
        private readonly DailyHintTracker dailyHintTracker = new();
        private bool showAll;
        private bool recordSeen = true;

        public void ResetSeen()
        {
            onceCache.Reset();
            dailyHintTracker.Reset();
        }

        internal readonly record struct WorldProgressSnapshot(
            int HouseUpgradeLevel,
            bool IsJojaMember,
            bool CommunityDoorUnlocked,
            bool CommunityComplete,
            int CommunityAreasDone,
            bool GreenhouseUnlocked,
            bool GreenhouseTomorrow,
            bool BusRepaired,
            bool BusTomorrow,
            bool MinecartsRepaired,
            bool MinecartsTomorrow,
            bool QuarryBridgeRepaired,
            bool QuarryBridgeTomorrow,
            bool PanningUnlocked,
            bool PanningTomorrow,
            int MineLowestLevel,
            bool HasSkullKey,
            bool HasRustyKey,
            bool HasMagicInk,
            bool HasWillyInvitation,
            bool BoatRepaired,
            bool BoatTomorrow,
            string BoatMissingShort,
            int GoldenWalnuts,
            int GoldenWalnutsFound,
            bool IslandNorth,
            bool IslandWest,
            bool IslandHouse,
            bool IslandResort,
            bool IslandBridge,
            bool IslandTrader,
            bool QiWalnutRoom,
            int MuseumDonated,
            int MuseumTotal,
            int RarecrowsOwned,
            bool RarecrowSocietyDone,
            bool IsFarmhandCcClosed);

        /// <summary>世界进度一行（常驻不折叠，控制在约 120 字以内；农场类型与模组说明由独立的 Once 行给出，这里不重复）。纯函数便于单测。</summary>
        internal static string FormatWorldProgressLine(WorldProgressSnapshot s)
        {
            var parts = new List<string>();

            string house = s.HouseUpgradeLevel switch
            {
                0 => "农舍0级",
                1 => "农舍1级(厨房)",
                2 => "农舍2级",
                _ => $"农舍{s.HouseUpgradeLevel}级(地窖)"
            };
            parts.Add(house);

            static string Mark(string label, bool done, bool tomorrow) =>
                done ? label + "✓" : tomorrow ? label + "(明天)" : label + "✗";

            if (s.CommunityComplete)
            {
                parts.Add(s.IsJojaMember ? "Joja✓" : "社区中心✓");
            }
            else
            {
                string route = s.IsJojaMember
                    ? $"Joja {s.CommunityAreasDone}/5"
                    : s.IsFarmhandCcClosed
                        ? "社区中心未开(需主机开门)"
                        : !s.CommunityDoorUnlocked && s.CommunityAreasDone == 0
                            ? "社区中心未开"
                            : $"社区中心{s.CommunityAreasDone}/6";
                var fac = new List<string>
                {
                    Mark("温室", s.GreenhouseUnlocked, s.GreenhouseTomorrow),
                    Mark("巴士", s.BusRepaired, s.BusTomorrow),
                    Mark("矿车", s.MinecartsRepaired, s.MinecartsTomorrow),
                    Mark("桥", s.QuarryBridgeRepaired, s.QuarryBridgeTomorrow),
                };
                if (s.PanningUnlocked || s.PanningTomorrow)
                    fac.Add(Mark("淘盘", s.PanningUnlocked, s.PanningTomorrow));
                parts.Add($"{route}（{string.Join(" ", fac)}）");
            }

            if (s.MineLowestLevel >= 120)
                parts.Add("矿洞120✓");
            else if (s.MineLowestLevel >= 5)
                parts.Add($"矿洞{s.MineLowestLevel}层(电梯{s.MineLowestLevel / 5 * 5})");
            else
                parts.Add($"矿洞{Math.Max(0, s.MineLowestLevel)}层");

            var keys = new List<string>();
            if (s.HasRustyKey) keys.Add("生锈钥匙✓");
            if (s.HasSkullKey) keys.Add("骷髅钥匙✓");
            if (s.HasMagicInk) keys.Add("魔法墨水✓");
            if (keys.Count > 0)
                parts.Add(string.Join(" ", keys));

            if (s.HasWillyInvitation)
            {
                if (!s.BoatRepaired)
                {
                    parts.Add(s.BoatTomorrow
                        ? "船：明天通航"
                        : string.IsNullOrEmpty(s.BoatMissingShort)
                            ? "船：未修(repair_boat)"
                            : $"船：差{s.BoatMissingShort}(repair_boat)");
                }
                else
                {
                    var opened = new List<string>();
                    if (s.IslandNorth) opened.Add("北");
                    if (s.IslandWest) opened.Add("西");
                    if (s.IslandHouse) opened.Add("农舍");
                    if (s.IslandResort) opened.Add("度假村");
                    if (s.IslandBridge) opened.Add("挖掘场");
                    if (s.IslandTrader) opened.Add("岛商");
                    if (s.QiWalnutRoom) opened.Add("核桃房");
                    string island = opened.Count == 7
                        ? $"姜岛全开(核桃余{s.GoldenWalnuts}/共{s.GoldenWalnutsFound})"
                        : opened.Count > 0
                            ? $"姜岛(核桃余{s.GoldenWalnuts}/共{s.GoldenWalnutsFound})：{string.Join("/", opened)}✓"
                            : $"姜岛(核桃余{s.GoldenWalnuts}/共{s.GoldenWalnutsFound})";
                    parts.Add(island);
                }
            }

            if (s.MuseumTotal > 0)
                parts.Add(s.MuseumDonated >= s.MuseumTotal ? "博物馆✓" : $"博物馆{s.MuseumDonated}/{s.MuseumTotal}");
            if (!s.RarecrowSocietyDone && s.RarecrowsOwned > 0)
                parts.Add($"珍奇乌鸦{s.RarecrowsOwned}/8(section=背包)");

            return "世界进度：" + string.Join("｜", parts);
        }

        internal readonly record struct TodayActionItem(string Kind, string Target, string Tag, string FullText);

        /// <summary>稳定短签名（FNV-1a 32 位十六进制），用于当天内容会变化的今日可做项：内容不变时折叠，变了当天再给一次全文。</summary>
        internal static string ContentSignature(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "0";
            unchecked
            {
                uint h = 2166136261u;
                foreach (char c in text)
                {
                    h ^= c;
                    h *= 16777619u;
                }
                return h.ToString("x8");
            }
        }

        /// <summary>
        /// “今日可做”长提示的去重跟踪器：同一个“提示类型+日期+目标”当天第一次出现时返回全文，
        /// 之后只留索引里的一项；换一天自动重置再给全文。纯逻辑便于单测。
        /// </summary>
        internal sealed class DailyHintTracker
        {
            private readonly object gate = new();
            private readonly HashSet<string> shownKeys = new(StringComparer.Ordinal);
            private int lastDay = -1;

            public void Reset()
            {
                lock (gate)
                {
                    shownKeys.Clear();
                    lastDay = -1;
                }
            }

            internal static string BuildKey(string kind, int totalDays, string target) =>
                $"{kind ?? ""}|{totalDays}|{target ?? ""}";

            public List<TodayActionItem> FilterFirstToday(int totalDays, IReadOnlyList<TodayActionItem> items, bool record = true, bool noCollapse = false)
            {
                var firsts = new List<TodayActionItem>();
                if (items == null || items.Count == 0)
                    return firsts;
                if (noCollapse)
                {
                    foreach (var it in items)
                        if (!string.IsNullOrWhiteSpace(it.FullText))
                            firsts.Add(it);
                    return firsts;
                }
                lock (gate)
                {
                    if (lastDay != totalDays)
                    {
                        if (record)
                        {
                            shownKeys.Clear();
                            lastDay = totalDays;
                        }
                        else
                        {
                            foreach (var it in items)
                                if (!string.IsNullOrWhiteSpace(it.FullText))
                                    firsts.Add(it);
                            return firsts;
                        }
                    }
                    foreach (var it in items)
                    {
                        if (string.IsNullOrWhiteSpace(it.FullText))
                            continue;
                        string key = BuildKey(it.Kind, totalDays, it.Target);
                        if (!shownKeys.Contains(key))
                        {
                            firsts.Add(it);
                            if (record)
                                shownKeys.Add(key);
                        }
                    }
                }
                return firsts;
            }
        }

        /// <summary>格式化“今日可做”一行索引与当天首次出现的全文提示。纯函数便于单测。</summary>
        internal static string FormatTodayActionable(IReadOnlyList<TodayActionItem> items, IReadOnlyList<TodayActionItem> firstTodayDetails)
        {
            if (items == null || items.Count == 0)
                return "今日可做：无";
            var sb = new StringBuilder();
            sb.Append("今日可做：").Append(string.Join("；", items.Select(i => i.Tag))).Append("（详情 section=今日可做）");
            if (firstTodayDetails != null)
            {
                foreach (var d in firstTodayDetails)
                {
                    if (!string.IsNullOrWhiteSpace(d.FullText))
                        sb.AppendLine().Append("  · ").Append(d.FullText);
                }
            }
            return sb.ToString();
        }

        /// <summary>当前生效的临时 buff/debuff 快照（不含戒指/鞋子等装备常驻加成）。纯数据便于单测。</summary>
        internal readonly record struct ActiveBuffSnapshot(
            string Id,
            string DisplayName,
            string DisplaySource,
            string Source,
            string Description,
            int MillisecondsDuration,
            float FarmingLevel = 0f,
            float MiningLevel = 0f,
            float ForagingLevel = 0f,
            float FishingLevel = 0f,
            float CombatLevel = 0f,
            float LuckLevel = 0f,
            float Speed = 0f,
            float Defense = 0f,
            float Attack = 0f,
            float AttackMultiplier = 0f,
            float Immunity = 0f,
            float MaxStamina = 0f,
            float MagneticRadius = 0f,
            float KnockbackMultiplier = 0f,
            float WeaponSpeedMultiplier = 0f,
            float CriticalChanceMultiplier = 0f,
            float CriticalPowerMultiplier = 0f,
            float WeaponPrecisionMultiplier = 0f);

        /// <summary>纯逻辑：把 Buff 剩余现实毫秒数换算成星露谷游戏时间（默认每 7000ms = 10 游戏分钟），输出“到 HH:MM”或“到今晚结束”。</summary>
        internal static string FormatBuffDuration(int millisecondsDuration, int currentTimeOfDay, int msPerGameTenMinutes = 7000)
        {
            if (millisecondsDuration == Buff.ENDLESS)
                return "持续整天";
            if (millisecondsDuration <= 0)
                return null;
            int stepMs = msPerGameTenMinutes > 0 ? msPerGameTenMinutes : 7000;
            int gameMinutes = Math.Max(1, (int)Math.Round(millisecondsDuration * 10.0 / stepMs));
            int curTotalMin = (currentTimeOfDay / 100) * 60 + (currentTimeOfDay % 100);
            int endTotalMin = curTotalMin + gameMinutes;
            if (endTotalMin >= 26 * 60)
                return "到今晚结束";
            int endH = endTotalMin / 60;
            int endM = endTotalMin % 60;
            return $"到 {endH:D2}:{endM:D2}";
        }

        private static string FormatSignedNumber(float v)
        {
            float rounded = MathF.Round(v);
            if (MathF.Abs(v - rounded) < 0.01f)
            {
                int iv = (int)rounded;
                return iv >= 0 ? $"+{iv}" : iv.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return v >= 0f
                ? "+" + v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string FormatSignedPercent(float v)
        {
            int pct = (int)MathF.Round(v * 100f);
            return pct >= 0 ? $"+{pct}%" : $"{pct}%";
        }

        private static string KnownBuffFallbackName(string id) => id switch
        {
            Buff.goblinsCurse => "灼烧",
            Buff.slimed => "史莱姆减速",
            Buff.evilEye => "厄运",
            Buff.tipsy => "微醺",
            Buff.fear => "恐惧",
            Buff.frozen => "冰冻",
            Buff.warriorEnergy => "战士能量",
            Buff.yobaBlessing => "由巴的祝福",
            Buff.adrenalineRush => "肾上腺素",
            Buff.avoidMonsters => "蒜油",
            Buff.spawnMonsters => "怪兽香水",
            Buff.nauseous => "中毒/反胃",
            Buff.darkness => "黑暗",
            Buff.weakness => "虚弱",
            Buff.squidInkRavioli => "鱿鱼墨汁饺",
            Buff.full => "饱腹",
            Buff.quenched => "解渴",
            _ => null
        };

        private static string KnownBuffFallbackEffect(string id) => id switch
        {
            Buff.nauseous => "无法进食",
            Buff.darkness => "视野变暗",
            Buff.frozen => "无法移动",
            Buff.yobaBlessing => "暂时无敌",
            Buff.avoidMonsters => "减少刷怪",
            Buff.spawnMonsters => "增加刷怪",
            Buff.squidInkRavioli => "免疫负面效果",
            Buff.weakness => "防御降低",
            Buff.slimed => "移动减速",
            _ => null
        };

        private static bool IsGenericBuffSource(string s) =>
            string.IsNullOrWhiteSpace(s)
            || s.Equals("food", StringComparison.OrdinalIgnoreCase)
            || s.Equals("drink", StringComparison.OrdinalIgnoreCase)
            || s is "食物" or "饮料";

        /// <summary>纯逻辑：把当前生效的临时 buff/debuff 与疲惫状态格式化为一行紧凑说明；没有任何临时状态时返回 null（不占字数）。</summary>
        internal static string FormatActiveBuffsLine(IReadOnlyList<ActiveBuffSnapshot> buffs, bool exhausted, int currentTimeOfDay = 600, int msPerGameTenMinutes = 7000)
        {
            var items = new List<string>();
            if (buffs != null)
            {
                foreach (var b in buffs)
                {
                    var eff = new List<string>();
                    if (b.FarmingLevel != 0f) eff.Add($"耕种 {FormatSignedNumber(b.FarmingLevel)}");
                    if (b.MiningLevel != 0f) eff.Add($"采矿 {FormatSignedNumber(b.MiningLevel)}");
                    if (b.ForagingLevel != 0f) eff.Add($"采集 {FormatSignedNumber(b.ForagingLevel)}");
                    if (b.FishingLevel != 0f) eff.Add($"钓鱼 {FormatSignedNumber(b.FishingLevel)}");
                    if (b.CombatLevel != 0f) eff.Add($"战斗 {FormatSignedNumber(b.CombatLevel)}");
                    if (b.LuckLevel != 0f) eff.Add($"运气 {FormatSignedNumber(b.LuckLevel)}");
                    if (b.Speed != 0f) eff.Add($"速度 {FormatSignedNumber(b.Speed)}");
                    if (b.Defense != 0f) eff.Add($"防御 {FormatSignedNumber(b.Defense)}");
                    if (b.Attack != 0f) eff.Add($"攻击 {FormatSignedNumber(b.Attack)}");
                    if (b.AttackMultiplier != 0f) eff.Add($"攻击 {FormatSignedPercent(b.AttackMultiplier)}");
                    if (b.Immunity != 0f) eff.Add($"免疫 {FormatSignedNumber(b.Immunity)}");
                    if (b.MaxStamina != 0f) eff.Add($"体力上限 {FormatSignedNumber(b.MaxStamina)}");
                    if (b.MagneticRadius != 0f) eff.Add($"磁力 {FormatSignedNumber(b.MagneticRadius)}");
                    if (b.KnockbackMultiplier != 0f) eff.Add($"击退 {FormatSignedPercent(b.KnockbackMultiplier)}");
                    if (b.WeaponSpeedMultiplier != 0f) eff.Add($"攻速 {FormatSignedPercent(b.WeaponSpeedMultiplier)}");
                    if (b.CriticalChanceMultiplier != 0f) eff.Add($"暴击率 {FormatSignedPercent(b.CriticalChanceMultiplier)}");
                    if (b.CriticalPowerMultiplier != 0f) eff.Add($"暴击伤害 {FormatSignedPercent(b.CriticalPowerMultiplier)}");
                    if (b.WeaponPrecisionMultiplier != 0f) eff.Add($"精准 {FormatSignedPercent(b.WeaponPrecisionMultiplier)}");

                    if (eff.Count == 0)
                    {
                        string desc = b.Description?.Replace('\r', ' ').Replace('\n', ' ').Trim();
                        if (!string.IsNullOrEmpty(desc))
                        {
                            if (desc.Length > 36) desc = desc.Substring(0, 36) + "…";
                            eff.Add(desc);
                        }
                        else if (KnownBuffFallbackEffect(b.Id) is string fb)
                        {
                            eff.Add(fb);
                        }
                    }

                    string src = !string.IsNullOrWhiteSpace(b.DisplaySource) ? b.DisplaySource.Trim()
                               : !string.IsNullOrWhiteSpace(b.Source) ? b.Source.Trim() : null;
                    string name = !string.IsNullOrWhiteSpace(b.DisplayName) ? b.DisplayName.Trim() : null;
                    string label;
                    if (!IsGenericBuffSource(src) && (b.Id is "food" or "drink" || string.IsNullOrEmpty(name) || name.Equals(src, StringComparison.OrdinalIgnoreCase)))
                        label = src;
                    else if (!string.IsNullOrEmpty(name) && !IsGenericBuffSource(src) && !name.Equals(src, StringComparison.OrdinalIgnoreCase))
                        label = $"{name}[{src}]";
                    else
                        label = name ?? (!IsGenericBuffSource(src) ? src : null) ?? KnownBuffFallbackName(b.Id) ?? b.Id ?? "临时效果";

                    string dur = FormatBuffDuration(b.MillisecondsDuration, currentTimeOfDay, msPerGameTenMinutes);
                    var detailParts = new List<string>();
                    if (eff.Count > 0) detailParts.Add(string.Join("、", eff));
                    if (dur != null) detailParts.Add(dur);
                    items.Add(detailParts.Count > 0 ? $"{label}（{string.Join("，", detailParts)}）" : label);
                }
            }
            if (exhausted)
                items.Add("疲惫");
            if (items.Count == 0)
                return null;
            return $"临时增益/状态（不计入技能等级）：{string.Join("；", items)}";
        }

        private static List<ActiveBuffSnapshot> CaptureActiveBuffs(Farmer player)
        {
            var list = new List<ActiveBuffSnapshot>();
            var applied = player?.buffs?.AppliedBuffs;
            if (applied == null || applied.Count == 0)
                return list;
            foreach (var b in applied.Values)
            {
                if (b == null || !b.visible)
                    continue;
                if (b.millisecondsDuration != Buff.ENDLESS && b.millisecondsDuration <= 0)
                    continue;
                var e = b.effects;
                list.Add(new ActiveBuffSnapshot(
                    b.id,
                    b.displayName,
                    b.displaySource,
                    b.source,
                    b.description,
                    b.millisecondsDuration,
                    e?.FarmingLevel.Value ?? 0f,
                    e?.MiningLevel.Value ?? 0f,
                    e?.ForagingLevel.Value ?? 0f,
                    e?.FishingLevel.Value ?? 0f,
                    e?.CombatLevel.Value ?? 0f,
                    e?.LuckLevel.Value ?? 0f,
                    e?.Speed.Value ?? 0f,
                    e?.Defense.Value ?? 0f,
                    e?.Attack.Value ?? 0f,
                    e?.AttackMultiplier.Value ?? 0f,
                    e?.Immunity.Value ?? 0f,
                    e?.MaxStamina.Value ?? 0f,
                    e?.MagneticRadius.Value ?? 0f,
                    e?.KnockbackMultiplier.Value ?? 0f,
                    e?.WeaponSpeedMultiplier.Value ?? 0f,
                    e?.CriticalChanceMultiplier.Value ?? 0f,
                    e?.CriticalPowerMultiplier.Value ?? 0f,
                    e?.WeaponPrecisionMultiplier.Value ?? 0f));
            }
            return list;
        }

        /// <summary>紧凑版出口一行摘要：只列出口能去哪些地点，坐标按需用 section=出口 查。纯函数便于单测。</summary>
        internal static string FormatCompactExits(IEnumerable<string> targets)
        {
            var distinct = targets?.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (distinct == null || distinct.Count == 0)
                return "无";
            return $"可直达：{string.Join("、", distinct)}（坐标见 section=出口；跨图直接用 travel_to）";
        }

        /// <summary>紧凑版人物段送礼表收窄：只给寿星和最近的 3 个村民（20 格内）。纯函数便于单测。</summary>
        internal static bool ShouldIncludeGiftTable(bool isBirthday, int nonBirthdayVillagerRank, int manhattanDist)
        {
            if (isBirthday)
                return true;
            return nonBirthdayVillagerRank < 3 && manhattanDist <= 20;
        }

        /// <summary>紧凑版任务的“怎么做”长文：只给今天或明天到期的限时任务，其余省略。纯函数便于单测。</summary>
        internal static bool ShouldIncludeQuestHowTo(bool compact, bool isTimed, int daysLeft, bool completed)
        {
            if (completed)
                return false;
            if (!compact)
                return true;
            return isTimed && daysLeft <= 1;
        }

        /// <summary>text 和上次一样就返回一句省略说明，否则原样返回并按 record 决定是否记下。forceFull=true 时（如显式点名的 section）不折叠。</summary>
        private string Once(string key, string text, bool record = true, bool allowShortCollapse = false, bool forceFull = false) =>
            onceCache.Check(key, text, showAll || forceFull, record: recordSeen && record, allowShortCollapse: allowShortCollapse);

        private readonly ScreenHistory screenHistory = new();
        private readonly Dictionary<HUDMessage, (string text, int number)> hudSeen = new(ReferenceEqualityComparer.Instance);
        private DialogueBox lastBox;
        private string lastPage;
        private Event lastDialogueEvent;
        private int lastDialogueCommand;

        internal void ResetScreenHistory()
        {
            screenHistory.Clear();
            hudSeen.Clear();
            lastBox = null;
            lastPage = null;
            lastDialogueEvent = null;
        }

        internal void SampleScreen()
        {
            string stamp = null;
            // 原版合并或刷新 HUD 时会留着同一个对象，叠加物品只更新数量。
            if (hudSeen.Count > 0)
                foreach (var expired in hudSeen.Keys.Where(m => !Game1.hudMessages.Contains(m)).ToArray())
                    hudSeen.Remove(expired);
            foreach (var message in Game1.hudMessages)
            {
                string text = message.message;
                int count = message.number;
                bool known = hudSeen.TryGetValue(message, out var previous);
                if (!string.IsNullOrWhiteSpace(text) && ScreenHistory.HudChanged(known, previous, (text, count)))
                {
                    string quantity = count > 1 || (known && count >= 0 && count != previous.number) ? $" ×{count}" : "";
                    screenHistory.Add(stamp ??= Util.Stamp(), "提示", ScreenHistory.Clip(text, 160 - quantity.Length) + quantity, message);
                }
                hudSeen[message] = (text, count);
            }

            if (Game1.activeClickableMenu is not DialogueBox box)
            {
                lastBox = null;
                lastPage = null;
                return;
            }
            // 只收当前页，等对话框展开且已经开始显示文字。
            if (box.transitioning || box.characterIndexInDialogue <= 0)
                return;
            string page = box.getCurrentString();
            if (string.IsNullOrWhiteSpace(page) || (ReferenceEquals(lastBox, box) && lastPage == page))
                return;
            lastBox = box;
            lastPage = page;
            var ev = Game1.CurrentEvent;
            lastDialogueEvent = ev;
            lastDialogueCommand = ev?.CurrentCommand ?? -1;
            string speaker = box.characterDialogue?.speaker?.displayName;
            screenHistory.Add(stamp ?? Util.Stamp(), "台词", speaker != null && Game1.options.showPortraits ? $"{speaker}：{page}" : page);
        }

        internal bool SawCurrentEventDialogue(Event ev) =>
            ReferenceEquals(lastDialogueEvent, ev) && lastDialogueCommand == ev.CurrentCommand;

        internal Func<string> FieldSummary;

        private static WorldProgressSnapshot CaptureWorldProgress(Farmer player)
        {
            var master = Game1.MasterPlayer;
            bool HasMail(string m) => master?.mailReceived.Contains(m) == true;
            bool WillMail(string m) => master?.hasOrWillReceiveMail(m) == true && !HasMail(m);

            bool isJoja = HasMail("JojaMember");
            bool ccComplete = HasMail("ccIsComplete") || HasMail("jojaMemberComplete");
            bool ccDoor = HasMail("ccDoorUnlock");
            bool greenhouse = Util.TryGetFarm()?.greenhouseUnlocked.Value == true;
            bool bus = Exits.BusRepaired;
            bool minecarts = HasMail("ccBoilerRoom") || HasMail("jojaBoilerRoom");
            bool quarry = HasMail("ccCraftsRoom") || HasMail("jojaCraftsRoom");
            bool panning = HasMail("ccFishTank") || HasMail("jojaFishTank");
            bool bulletin = !isJoja && HasMail("ccBulletin");
            int areasDone = (greenhouse ? 1 : 0) + (bus ? 1 : 0) + (minecarts ? 1 : 0) + (quarry ? 1 : 0) + (panning ? 1 : 0) + (bulletin ? 1 : 0);

            bool hasWillyInv = player.mailReceived.Contains("willyBackRoomInvitation");
            bool boatRepaired = Exits.BoatRepaired;
            string boatMissingShort = hasWillyInv && !boatRepaired ? GameActions.BoatPartsMissingShort() : "";
            bool boatTomorrow = hasWillyInv && !boatRepaired && string.IsNullOrEmpty(boatMissingShort);

            bool islandNorth = false, islandWest = false, islandHouse = false, islandResort = false, islandBridge = false, islandTrader = false, qiRoom = false;
            if (boatRepaired)
            {
                islandNorth = master?.hasOrWillReceiveMail("Island_FirstParrot") == true;
                var isouth = Game1.getLocationFromName("IslandSouth") as IslandSouth;
                islandWest = Exits.IslandWestTurtleMoved(isouth);
                islandResort = Exits.IslandResortRestored(isouth);
                var iw = Game1.getLocationFromName("IslandWest") as IslandWest;
                islandHouse = Exits.IslandHouseRestored(iw);
                var inorth = Game1.getLocationFromName("IslandNorth") as IslandNorth;
                islandBridge = Exits.IslandNorthBridgeFixed(inorth);
                islandTrader = Exits.IslandNorthTraderActivated(inorth);
                qiRoom = IslandWest.IsQiWalnutRoomDoorUnlocked(out _);
            }

            int museumDonated = 0, museumTotal = 0;
            if (Knowledge.MuseumCollection() is { } col)
            {
                museumTotal = col.Count;
                museumDonated = col.Count(p => p.Donated);
            }

            bool rcDone = player.hasOrWillReceiveMail("RarecrowSociety");
            int rcOwned = 0;
            if (!rcDone)
            {
                var owned = new HashSet<int>();
                Utility.ForEachItem(item =>
                {
                    int n = Util.RarecrowNumber(item.QualifiedItemId);
                    if (n > 0)
                        owned.Add(n);
                    return owned.Count < Util.Rarecrows.Length;
                });
                rcOwned = owned.Count;
            }

            return new WorldProgressSnapshot(
                HouseUpgradeLevel: player.HouseUpgradeLevel,
                IsJojaMember: isJoja,
                CommunityDoorUnlocked: ccDoor,
                CommunityComplete: ccComplete,
                CommunityAreasDone: areasDone,
                GreenhouseUnlocked: greenhouse,
                GreenhouseTomorrow: !greenhouse && (WillMail("ccPantry") || WillMail("jojaPantry")),
                BusRepaired: bus,
                BusTomorrow: !bus && (WillMail("ccVault") || WillMail("jojaVault")),
                MinecartsRepaired: minecarts,
                MinecartsTomorrow: !minecarts && (WillMail("ccBoilerRoom") || WillMail("jojaBoilerRoom")),
                QuarryBridgeRepaired: quarry,
                QuarryBridgeTomorrow: !quarry && (WillMail("ccCraftsRoom") || WillMail("jojaCraftsRoom")),
                PanningUnlocked: panning,
                PanningTomorrow: !panning && (WillMail("ccFishTank") || WillMail("jojaFishTank")),
                MineLowestLevel: MineShaft.lowestLevelReached,
                HasSkullKey: master?.hasSkullKey == true || player.hasSkullKey,
                HasRustyKey: master?.hasRustyKey == true || player.hasRustyKey,
                HasMagicInk: player.hasMagicInk || player.mailReceived.Contains("hasPickedUpMagicInk"),
                HasWillyInvitation: hasWillyInv,
                BoatRepaired: boatRepaired,
                BoatTomorrow: boatTomorrow,
                BoatMissingShort: boatMissingShort,
                GoldenWalnuts: Game1.netWorldState?.Value?.GoldenWalnuts ?? 0,
                GoldenWalnutsFound: Game1.netWorldState?.Value?.GoldenWalnutsFound ?? 0,
                IslandNorth: islandNorth,
                IslandWest: islandWest,
                IslandHouse: islandHouse,
                IslandResort: islandResort,
                IslandBridge: islandBridge,
                IslandTrader: islandTrader,
                QiWalnutRoom: qiRoom,
                MuseumDonated: museumDonated,
                MuseumTotal: museumTotal,
                RarecrowsOwned: rcOwned,
                RarecrowSocietyDone: rcDone,
                IsFarmhandCcClosed: !Game1.IsMasterGame && !ccDoor && !ccComplete && !isJoja);
        }

        private static List<TodayActionItem> CollectTodayActionItems(Farmer player, GameLocation loc)
        {
            var items = new List<TodayActionItem>();
            static void SafeCollect(Action fn)
            {
                try { fn(); }
                catch { /* 单项异常跳过，不连坐其余今日可做 */ }
            }

            // 1. 今日生日
            SafeCollect(() =>
            {
                var bNames = new List<string>();
                var bDetails = new List<string>();
                var birthdaySeen = new HashSet<string>();
                Utility.ForEachVillager(n =>
                {
                    if (n.isBirthday() && n.CanSocialize && !GameActions.IsShadowVillager(n, birthdaySeen))
                    {
                        bNames.Add(n.displayName);
                        string where = GameActions.WhereText(n);
                        string capTag = Game1.player.friendshipData.TryGetValue(n.Name, out var bf)
                            ? GameActions.ShortFriendshipCapTag(n, bf) : null;
                        bDetails.Add(capTag != null
                            ? $"{n.displayName}（现在在 {where}，{capTag}）"
                            : $"{n.displayName}（现在在 {where}）");
                    }
                    return true;
                });
                if (bNames.Count > 0)
                {
                    items.Add(new TodayActionItem(
                        "birthday",
                        string.Join(",", bNames),
                        $"生日：{string.Join("、", bDetails)}（今天，送最爱8倍且不受每周2次限制，gift_info）",
                        ""));
                }
            });

            // 2. 节日当天（入场前）
            SafeCollect(() =>
            {
                var fest = Knowledge.TodaysFestival();
                if (fest != null && Game1.timeOfDay <= fest.End && !Game1.isFestival())
                {
                    string festShop = GameActions.FestivalShopHintForDay(Game1.currentSeason, Game1.dayOfMonth);
                    string shopHint = festShop != null ? $"；场内商店：{festShop}（入场后用 open_shop 逛摊）" : "";
                    string fullFest = $"今天是{fest}：建议参加（节日上打招呼加好感，主活动有奖励{shopHint}）。先 get_guide topic=节日 看这个节日做什么，"
                        + $"{Util.TimeString(fest.Start)}-{Util.TimeString(fest.End)} 之间用 festival enter 入场 → greet → open_shop → start。"
                        + $"节日当天镇上商店都关门；不参加的话这段时间别走 {fest.Location}（travel_to 会拦下）";
                    items.Add(new TodayActionItem(
                        "festival",
                        fest.Name,
                        $"节日：{fest.Name}（今天 {Util.TimeString(fest.Start)}-{Util.TimeString(fest.End)}，{fest.Location}）",
                        fullFest));
                }
            });

            // 3. 夜市（冬 15-17）
            SafeCollect(() =>
            {
                if (GameActions.NightMarketHint() is string market)
                {
                    bool hasPearl = player.mailReceived.Contains("gotPearl");
                    string deadline = Game1.dayOfMonth == 17 ? "今晚最后一晚 17:00-24:00" : $"今晚 17:00-24:00，剩{17 - Game1.dayOfMonth + 1}晚";
                    items.Add(new TodayActionItem(
                        "night_market",
                        hasPearl ? "market" : "pearl",
                        $"夜市（{deadline}{(hasPearl ? "" : "，珍珠未拿")}）",
                        market));
                }
            });

            // 4. 旅行货车（猪车）
            SafeCollect(() =>
            {
                if (Game1.getLocationFromName("Forest") is Forest cartForest)
                {
                    bool cartDay = cartForest.travelingMerchantDay || cartForest.ShouldTravelingMerchantVisitToday();
                    if (cartDay && Game1.timeOfDay < 2000)
                    {
                        var cartTile = cartForest.GetTravelingMerchantCartTile();
                        string cartHint = loc is Forest
                            ? null
                            : FormatTravelingCartHint(cartDay, Game1.timeOfDay, inForest: false, new Point(cartTile.X + 4, cartTile.Y + 1));
                        items.Add(new TodayActionItem(
                            "cart",
                            "Forest",
                            "猪车（Forest，今天 20:00 收摊）",
                            cartHint));
                    }
                }
            });

            // 4.5 姜岛度假村酒吧（格斯随机上岛日约 12:10-17:20 在 IslandSouth (14,22) 营业；仅尚未学会热带咖喱食谱时主动提醒）
            SafeCollect(() =>
            {
                bool gusVisiting = Game1.IsVisitingIslandToday("Gus");
                bool knowsCurry = player.cookingRecipes.ContainsKey("Tropical Curry");
                if (gusVisiting && !knowsCurry && Game1.timeOfDay < 1720)
                {
                    string barHint = loc is IslandSouth
                        ? null
                        : FormatResortBarHint(true, Game1.timeOfDay, inIslandSouth: false, knowsTropicalCurry: false, GameActions.ResortBarCounterTile);
                    items.Add(new TodayActionItem(
                        "resort_bar",
                        "IslandSouth:curry",
                        "度假村酒吧（IslandSouth，可买热带咖喱食谱）",
                        barHint));
                }
            });

            // 5. 书商
            SafeCollect(() =>
            {
                if (GameActions.BooksellerHint() is string books)
                {
                    var days = Utility.getDaysOfBooksellerThisSeason();
                    bool isToday = days != null && days.Contains(Game1.dayOfMonth);
                    items.Add(new TodayActionItem(
                        "bookseller",
                        isToday ? "today" : "tomorrow",
                        isToday ? "书商（今天在 Town，买技能/能力书）" : "书商（明天来 Town）",
                        books));
                }
            });

            // 6. 特别订单快到期（剩 ≤ 1 天）
            SafeCollect(() =>
            {
                foreach (var order in player.team.specialOrders.Where(o => !o.IsHidden() && o.questState.Value == SpecialOrderStatus.InProgress && o.IsTimedQuest() && o.GetDaysLeft() <= 1))
                {
                    int left = Math.Max(0, order.GetDaysLeft());
                    var parts = order.objectives
                        .Select(ob => (text: GameActions.FormatOrderObjective(order, ob), ob))
                        .Where(x => !string.IsNullOrEmpty(x.text))
                        .Select(x => $"{x.text}（{x.ob.GetCount()}/{x.ob.GetMaxCount()}）")
                        .ToList();
                    string objPart = parts.Count > 0 ? "：" + string.Join("；", parts) : "";
                    string when = left == 0 ? "今天到期" : $"剩{left}天";
                    string fullOrder = $"特别订单“{order.GetName()}”快到期（{when}）{objPart}，先用 special_orders 查剩余目标和投递位置。";
                    items.Add(new TodayActionItem(
                        "special_order_urgent",
                        (order.questKey.Value ?? order.GetName()) + ":" + ContentSignature(fullOrder),
                        $"特别订单“{order.GetName()}”（{when}，special_orders）",
                        fullOrder));
                }
            });

            // 7. 限时任务明天或今天到期（任务段已保留“下一步”全文，这里只留索引避免重复）
            SafeCollect(() =>
            {
                foreach (var q in player.questLog.Where(q => !q.completed.Value && q.IsTimedQuest() && q.GetDaysLeft() <= 1))
                {
                    int left = Math.Max(0, q.GetDaysLeft());
                    string when = left == 0 ? "今天到期" : "明天到期";
                    items.Add(new TodayActionItem(
                        "urgent_quest",
                        q.id.Value ?? q.GetName(),
                        $"任务“{q.GetName()}”（{when}）",
                        ""));
                }
            });

            // 8. 其他今日/持续可做项（首次给全文，后续留索引；当天内容会变的项用内容签名，变了再给一次全文）
            SafeCollect(() =>
            {
                if (GameActions.DailyQuestHint() is string dailyQuest)
                    items.Add(new TodayActionItem("daily_quest", "board", "告示板委托（今天，quest_board）", dailyQuest));
            });

            SafeCollect(() =>
            {
                if (GameActions.SpecialOrderHint() is string orderHint)
                    items.Add(new TodayActionItem("special_order", ContentSignature(orderHint), "特别订单/奖券（special_orders）", orderHint));
            });

            SafeCollect(() =>
            {
                if (GameActions.FarmCaveHint() is string cave)
                    items.Add(new TodayActionItem("farm_cave", ContentSignature(cave), "农场山洞可收（FarmCave）", cave));
            });

            // 蟹笼：只在可收 > 0 或没饵 > 0 时出现
            SafeCollect(() =>
            {
                var crabParts = new List<string>();
                int crabReady = 0, crabNoBait = 0;
                foreach (var l in Util.LiveLocations())
                {
                    int total = 0, ready = 0, noBait = 0;
                    foreach (var obj in l.objects.Values)
                    {
                        if (obj is not CrabPot pot) continue;
                        total++;
                        if (pot.readyForHarvest.Value && pot.heldObject.Value != null) ready++;
                        else if (pot.NeedsBait(player) && pot.bait.Value == null) noBait++;
                    }
                    if (ready > 0 || noBait > 0)
                    {
                        crabReady += ready;
                        crabNoBait += noBait;
                        crabParts.Add($"{l.NameOrUniqueName} {total}个（可收 {ready}，没饵 {noBait}）");
                    }
                }
                if (crabParts.Count > 0)
                {
                    string crabFull = "蟹笼：" + string.Join("；", crabParts) + "（check_crab_pots location=地点）";
                    items.Add(new TodayActionItem(
                        "crab_pot",
                        ContentSignature(crabFull),
                        $"蟹笼（可收{crabReady}/没饵{crabNoBait}，check_crab_pots）",
                        crabFull));
                }
            });

            SafeCollect(() =>
            {
                if (GameActions.AffordableParrotsHint() is string parrots)
                    items.Add(new TodayActionItem("parrots", ContentSignature(parrots), "鹦鹉可解锁（feed_parrot）", parrots));
            });

            SafeCollect(() =>
            {
                if (GameActions.MasteryHint() is string mastery)
                    items.Add(new TodayActionItem("mastery", ContentSignature(mastery), "精通可领（mastery）", mastery));
            });

            SafeCollect(() =>
            {
                if (GameActions.SlayerRewardHint() is string slayer)
                    items.Add(new TodayActionItem("slayer", ContentSignature(slayer), "讨伐奖励可领（AdventureGuild）", slayer));
            });

            SafeCollect(() =>
            {
                if (GameActions.UnreadItemsHint() is string unread)
                    items.Add(new TodayActionItem("unread", ContentSignature(unread), "背包有未读书/纸条", unread));
            });

            SafeCollect(() =>
            {
                if (WitchStatueHint(player) is string witchStatue)
                    items.Add(new TodayActionItem("witch_statue", "Railroad", "女巫雕像可解封（Railroad）", witchStatue));
            });

            SafeCollect(() =>
            {
                if (WoodsStatueHint(player) is string woodsStatue)
                    items.Add(new TodayActionItem("woods_statue", "Woods", "老大师卡诺利雕像可换星之果实（Woods）", woodsStatue));
            });

            SafeCollect(() =>
            {
                if (SecretNoteDigHint(player) is string digHint)
                    items.Add(new TodayActionItem("secret_note_dig", ContentSignature(digHint), "纸条藏宝点可挖（use_tool hoe）", digHint));
            });

            // 博物馆/收集包背包可交项
            SafeCollect(() =>
            {
                var museumDonatable = Knowledge.MuseumDonatable();
                if (museumDonatable.Count > 0)
                {
                    string museumFull = $"可以捐给博物馆：{string.Join("、", museumDonatable.Select(i => i.DisplayName))}（用 donate_museum）";
                    items.Add(new TodayActionItem(
                        "museum",
                        ContentSignature(museumFull),
                        $"可捐博物馆{museumDonatable.Count}件（donate_museum）",
                        museumFull));
                }
            });

            SafeCollect(() =>
            {
                if (Knowledge.CommunityCenterUnavailable() == null)
                {
                    var bHints = new List<string>();
                    var vHints = new List<string>();
                    foreach (var b in Knowledge.Bundles().Where(b => !b.Complete && Knowledge.IsBundleAvailable(b)))
                    {
                        int cost = Knowledge.VaultCost(b);
                        if (cost > 0)
                        {
                            if (player.Money >= cost)
                                vHints.Add($"{b.DisplayName}({cost}g)");
                            continue;
                        }
                        var have = Knowledge.InventoryMatches(b);
                        if (have.Count > 0)
                            bHints.Add($"{string.Join("、", have)}→{b.DisplayName}");
                    }
                    if (bHints.Count > 0 || vHints.Count > 0)
                    {
                        var fullLines = new List<string>();
                        if (bHints.Count > 0)
                            fullLines.Add($"可以交给社区中心收集包：{string.Join("；", bHints.Take(8))}（用 donate_bundles；bundle_info 看还缺什么）");
                        if (vHints.Count > 0)
                            fullLines.Add($"金库收集包钱够交：{string.Join("、", vHints)}（用 donate_bundles pay_vault=true 交钱并领奖励）");
                        string bundleFull = string.Join("；", fullLines);
                        items.Add(new TodayActionItem("bundles", ContentSignature(bundleFull), "社区中心收集包可交（donate_bundles）", bundleFull));
                    }
                }
            });

            SafeCollect(() =>
            {
                if (GameActions.SpendingAdvice() is string spend)
                    items.Add(new TodayActionItem("spend", ContentSignature(spend), "有花钱建议（section=今日可做）", spend));
            });

            SafeCollect(() =>
            {
                var storageHints = new List<string>();
                if (GameActions.StorageSpreadHint() is string spread) storageHints.Add(spread);
                if (GameActions.BigChestUpgradeHint() is string upgrade) storageHints.Add(upgrade);
                if (storageHints.Count > 0)
                {
                    string storageFull = string.Join("；", storageHints);
                    items.Add(new TodayActionItem("storage", ContentSignature(storageFull), "存储可优化（storage_info）", storageFull));
                }
            });

            SafeCollect(() =>
            {
                if (GameActions.ProactiveGiftHint() is string giftPrompt)
                    items.Add(new TodayActionItem("proactive_gift", ContentSignature(giftPrompt), "联机送礼灵感", giftPrompt));
            });

            return items;
        }

        public string Build(bool full = false, bool includeRecentScreen = false, bool record = true, Func<string, bool> sectionFilter = null, bool compact = false, bool noCollapse = false, Func<string, bool> forceFullSection = null, bool consumeEvents = true)
        {
            showAll = full || noCollapse;
            recordSeen = record;
            bool RecordSection(string head) => sectionFilter == null || sectionFilter(head);
            bool ForceFull(string head) => forceFullSection != null && forceFullSection(head);
            // 传 section=... 但未显式点名“基本状态”且未传 full=true 时，附带的“基本状态”保持紧凑且不展开今日可做全文（也不写 dailyHintTracker）
            bool compactBasic = compact || (!full && sectionFilter != null && !ForceFull("基本状态"));
            var sb = new StringBuilder();
            var player = Game1.player;
            var loc = Game1.currentLocation;
            var pt = player.TilePoint;

            List<TodayActionItem> todayItems = null;
            if (compactBasic || sectionFilter != null)
            {
                try { todayItems = CollectTodayActionItems(player, loc); }
                catch { todayItems = new List<TodayActionItem>(); }
            }

            sb.AppendLine("## 基本状态");
            if (FieldSummary?.Invoke() is string fields)
                sb.AppendLine(fields);
            if (consumeEvents && main.TakeOutsideInventoryNote() is string outsideInventory)
                sb.AppendLine(outsideInventory);
            sb.AppendLine($"时间：{Util.Stamp()}（{Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth)}），{BuildWeatherSummary(loc)}");
            sb.AppendLine($"金钱：{player.Money}g  体力：{(int)player.Stamina}/{player.MaxStamina}{(player.exhausted.Value ? "（筋疲力尽：体力≤0 时跑不动，明早只有一半体力）" : "")}  生命：{player.health}/{player.maxHealth}  今日运气：{player.DailyLuck:+0.00;-0.00}");
            sb.AppendLine($"技能等级：耕种{player.farmingLevel.Value} 采矿{player.miningLevel.Value} 采集{player.foragingLevel.Value} 钓鱼{player.fishingLevel.Value} 战斗{player.combatLevel.Value}");
            Safe(sb, () =>
            {
                if (FormatActiveBuffsLine(CaptureActiveBuffs(player), player.exhausted.Value, Game1.timeOfDay, Game1.realMilliSecondsPerGameTenMinutes) is string buffsLine)
                    sb.AppendLine(buffsLine);
            });
            Safe(sb, () =>
            {
                // 今天谁过生日：用游戏自己的村民数据（不依赖 UI Info Suite），生日送最爱的礼物好感 8 倍
                var birthdays = new List<string>();
                Utility.ForEachVillager(n =>
                {
                    if (n.isBirthday() && n.CanSocialize)
                        birthdays.Add(n.displayName);
                    return true;
                });
                var fest = Knowledge.TodaysFestival();
                if (compactBasic)
                    sb.AppendLine($"今日：生日 {(birthdays.Count > 0 ? string.Join("、", birthdays) : "无")}；节日 {(string.IsNullOrEmpty(fest?.ToString()) ? "无" : fest.ToString())}");
                else
                    sb.AppendLine(TodayLine(birthdays, fest?.ToString()));
                if (GameActions.LastNightNote() is string night)
                    sb.AppendLine(night);
            });

            if (compactBasic)
            {
                Safe(sb, () => sb.AppendLine(FormatWorldProgressLine(CaptureWorldProgress(player))));
                Safe(sb, () =>
                {
                    IReadOnlyList<TodayActionItem> firstToday = sectionFilter != null
                        ? null
                        : dailyHintTracker.FilterFirstToday(Game1.Date.TotalDays, todayItems, record: recordSeen && RecordSection("基本状态"), noCollapse: noCollapse);
                    sb.AppendLine(FormatTodayActionable(todayItems, firstToday));
                });
                Safe(sb, () =>
                {
                    AppendWorkInProgress(sb, player);
                    if (HomeGiftboxHint(player, loc) is string giftHint)
                        sb.AppendLine(giftHint);
                    if (Once("farmtype", $"农场类型：{FarmTypeName()}（get_guide 专题“农场类型”有这种地图的要点）", record: RecordSection("基本状态"), allowShortCollapse: true, forceFull: ForceFull("基本状态")) is string ft && !ft.StartsWith("（"))
                        sb.AppendLine(ft);
                    if (ModSupport.InstalledModsNote() is string modNote && Once("mods", modNote, record: RecordSection("基本状态"), allowShortCollapse: true, forceFull: ForceFull("基本状态")) is string mn && !mn.StartsWith("（"))
                        sb.AppendLine(mn);
                    AppendWarnings(sb);
                });
                if (player.mailbox.Count > 0)
                    sb.AppendLine($"邮箱：{player.mailbox.Count} 封未读（read_mail 自动去读，信里常有任务/物品/剧情）");
                Safe(sb, () =>
                {
                    if (GameActions.RomanceLine() is string romance)
                        sb.AppendLine(romance);
                    if (GameActions.OtherPlayersLine() is string others)
                        sb.AppendLine(others);
                    if (consumeEvents && GameActions.TakeChat() is string chat)
                        sb.AppendLine(chat);
                });
            }
            else
            {
                Safe(sb, () => AppendCrabPotSummary(sb));
                Safe(sb, () =>
                {
                    AppendWorkInProgress(sb, player);
                    if (GameActions.DailyQuestHint() is string quest)
                        sb.AppendLine(quest);
                    if (GameActions.SpecialOrderHint() is string order)
                        sb.AppendLine(order);
                    if (GameActions.MasteryHint() is string mastery)
                        sb.AppendLine(mastery);
                    if (GameActions.NightMarketHint() is string market)
                        sb.AppendLine(market);
                    if (GameActions.SlayerRewardHint() is string slayer)
                        sb.AppendLine(slayer);
                    if (GameActions.FarmCaveHint() is string cave)
                        sb.AppendLine(cave);
                    if (GameActions.PanHint() is string panHint)
                        sb.AppendLine(panHint);
                    if (GameActions.BooksellerHint() is string books)
                        sb.AppendLine(books);
                    if (loc is not Forest && Game1.getLocationFromName("Forest") is Forest cartForest)
                    {
                        bool cartDay = cartForest.travelingMerchantDay || cartForest.ShouldTravelingMerchantVisitToday();
                        var cartTile = cartForest.GetTravelingMerchantCartTile();
                        if (FormatTravelingCartHint(cartDay, Game1.timeOfDay, inForest: false, new Point(cartTile.X + 4, cartTile.Y + 1)) is string cartHint)
                            sb.AppendLine(cartHint);
                    }
                    if (loc is not IslandSouth && Game1.IsVisitingIslandToday("Gus")
                        && !(sectionFilter != null && sectionFilter("今日可做")))
                    {
                        if (FormatResortBarHint(true, Game1.timeOfDay, inIslandSouth: false, player.cookingRecipes.ContainsKey("Tropical Curry"), GameActions.ResortBarCounterTile) is string barHint)
                            sb.AppendLine(barHint);
                    }
                    if (HomeGiftboxHint(player, loc) is string giftHint)
                        sb.AppendLine(giftHint);
                    if (GameActions.UnreadItemsHint() is string unread)
                        sb.AppendLine(unread);
                    if (WitchStatueHint(player) is string witchStatue)
                        sb.AppendLine(witchStatue);
                    if (WoodsStatueHint(player) is string woodsStatue)
                        sb.AppendLine(woodsStatue);
                    if (SecretNoteDigHint(player) is string digHint)
                        sb.AppendLine(digHint);
                    if (GameActions.IslandHint() is string island)
                        sb.AppendLine(island);
                    if (GameActions.AffordableParrotsHint() is string parrots)
                        sb.AppendLine(parrots);
                    if (Once("farmtype", $"农场类型：{FarmTypeName()}（get_guide 专题“农场类型”有这种地图的要点）", record: RecordSection("基本状态"), allowShortCollapse: true, forceFull: ForceFull("基本状态")) is string ft && !ft.StartsWith("（"))
                        sb.AppendLine(ft);
                    if (ModSupport.InstalledModsNote() is string modNote && Once("mods", modNote, record: RecordSection("基本状态"), allowShortCollapse: true, forceFull: ForceFull("基本状态")) is string mn && !mn.StartsWith("（"))
                        sb.AppendLine(mn);
                    if (GameActions.SpendingAdvice() is string spend)
                        sb.AppendLine(Once("spend", spend, record: RecordSection("基本状态"), forceFull: ForceFull("基本状态")) is string sp && sp.StartsWith("（") ? "【花钱建议】没变，略" : spend);
                });
                Safe(sb, () =>
                {
                    var fest = Knowledge.TodaysFestival();
                    if (fest != null && Game1.timeOfDay <= fest.End && !Game1.isFestival())
                    {
                        string festShop = GameActions.FestivalShopHintForDay(Game1.currentSeason, Game1.dayOfMonth);
                        string shopHint = festShop != null ? $"；场内商店：{festShop}（入场后用 open_shop 逛摊）" : "";
                        sb.AppendLine($"今天是{fest}：建议参加（节日上打招呼加好感，主活动有奖励{shopHint}）。先 get_guide topic=节日 看这个节日做什么，"
                            + $"{Util.TimeString(fest.Start)}-{Util.TimeString(fest.End)} 之间用 festival enter 入场 → greet → open_shop → start。"
                            + $"节日当天镇上商店都关门；不参加的话这段时间别走 {fest.Location}（travel_to 会拦下）");
                    }
                    AppendWarnings(sb);
                });
                if (player.mailbox.Count > 0)
                    sb.AppendLine($"邮箱里有 {player.mailbox.Count} 封未读信件：邮箱在 Farm 的 ({player.getMailboxPosition().X},{player.getMailboxPosition().Y})，用 read_mail 一次读完（会自己走过去）。信里常有任务、物品，有的剧情要先读信才会触发（比如威利送鱼竿）");

                Safe(sb, () =>
                {
                    if (GameActions.RomanceLine() is string romance)
                        sb.AppendLine(romance);
                    if (GameActions.OtherPlayersLine() is string others)
                        sb.AppendLine(others);
                    if (GameActions.ProactiveGiftHint() is string giftPrompt)
                        sb.AppendLine(giftPrompt);
                    if (consumeEvents && GameActions.TakeChat() is string chat)
                        sb.AppendLine(chat);
                });
            }

            sb.AppendLine();
            sb.AppendLine("## 当前界面");
            Safe(sb, () => sb.AppendLine(DescribeMenu()));

            if (includeRecentScreen)
            {
                SampleScreen();
                var recent = screenHistory.TakeRecent();
                if (recent.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("## 最近的提示/台词");
                    foreach (var line in recent)
                        sb.AppendLine(line);
                }
            }

            sb.AppendLine();
            sb.AppendLine("## 位置");
            sb.AppendLine(LocationLine(loc.NameOrUniqueName, Safe(() => loc.DisplayName, null), loc.IsOutdoors, Pathfinder.MapWidth(loc), Pathfinder.MapHeight(loc)));
            sb.AppendLine(FormatPlayerPositionLine(pt, player.FacingDirection, player.IsSitting()));
            if (compactBasic)
            {
                Safe(sb, () =>
                {
                    if (GameActions.PanHint() is string panHint)
                        sb.AppendLine(panHint);
                    int easyWalnuts = GameActions.LocalEasyWalnuts(loc);
                    if (easyWalnuts > 0)
                        sb.AppendLine($"本地还有 {easyWalnuts} 处灌木/地下金核桃可直接捡（collect_walnuts）");
                });
            }
            Safe(sb, () =>
            {
                // 联机时的农场工人：自己的小屋在哪、自己的田算门口多少格内（till_area / plant_seeds 不给坐标就在这一片）
                if (GameActions.MyCabinDoor() is Point door && Utility.getHomeOfFarmer(player)?.ParentBuilding is StardewValley.Buildings.Building cabin)
                    sb.AppendLine(CabinLine(cabin.tileX.Value, cabin.tileY.Value, door, GameActions.OwnFieldRadius));
            });
            Safe(sb, () =>
            {
                // 鸡舍、畜棚、小屋这些建筑里面：地点名是一串编号，说清楚这是哪栋建筑、门在农场哪儿
                if (loc.ParentBuilding is StardewValley.Buildings.Building b && b.GetParentLocation() is GameLocation parent)
                {
                    string kind = StardewValley.TokenizableStrings.TokenParser.ParseText(b.GetData()?.Name) ?? b.buildingType.Value;
                    string animals = loc is AnimalHouse ah ? $"，里面住着 {ah.animalsThatLiveHere.Count} 只动物（现在在屋里的 {loc.animals.Length} 只）" : "";
                    sb.AppendLine($"这里是{parent.DisplayName}上 ({b.tileX.Value},{b.tileY.Value}) 那栋{kind}（{b.buildingType.Value}）的里面{animals}。出门回到{parent.NameOrUniqueName}");
                }
            });
            // 有的剧情开头把主角藏在地图外面（马龙送剑是 -100,-100），坐标是负的、四周全空，AI 看了会以为出错了
            bool offMap = !loc.isTileOnMap(pt.X, pt.Y);
            if (offMap)
                sb.AppendLine(Game1.eventUp
                    ? "⚠ 你现在在地图外面：这是剧情把你暂时藏起来了，坐标和空地图都是正常的，不要 move_to/travel_to。用 dialogue 推进对话（或 skip_event 跳过），剧情会把你送回地图里"
                    : "⚠ 你现在在地图外面（剧情结束后没被送回来）。模组会在几秒内把你送回地图里：wait 1 分钟后再 get_state，不用做别的");
            Safe(sb, () =>
            {
                if (loc.canFishHere() && Util.FindTool<StardewValley.Tools.FishingRod>() >= 0 && HasWaterNearby(loc, pt, 30))
                    sb.AppendLine("附近有水，可以用 fish 工具钓鱼（会自动找岸边）");
            });
            Safe(sb, () => AppendMine(sb, loc, pt));
            if (loc is Forest curForest)
            {
                bool cartDay = curForest.travelingMerchantDay || curForest.ShouldTravelingMerchantVisitToday();
                var cartTile = curForest.GetTravelingMerchantCartTile();
                if (FormatTravelingCartHint(cartDay, Game1.timeOfDay, inForest: true, new Point(cartTile.X + 4, cartTile.Y + 1)) is string forestCart)
                    sb.AppendLine(forestCart);
            }
            if (loc is IslandSouth)
            {
                if (FormatResortBarHint(Game1.IsVisitingIslandToday("Gus"), Game1.timeOfDay, inIslandSouth: true, player.cookingRecipes.ContainsKey("Tropical Curry"), GameActions.ResortBarCounterTile) is string resortBar)
                    sb.AppendLine(resortBar);
            }
            if (loc is Woods curWoods)
            {
                bool hasBerry = player.Items.Any(i => i?.QualifiedItemId == "(O)417");
                if (FormatWoodsStatueStatus(FindWoodsStatueTile(curWoods), curWoods.hasUnlockedStatue.Value, curWoods.localPlayerHasFoundStardrop(), hasBerry, player.freeSpotsInInventory()) is string woodsStatue)
                    sb.AppendLine(woodsStatue);
            }
            if (FormatLocalSecretNoteDigHints(loc.Name, player.secretNotesSeen, player.hasOrWillReceiveMail) is string localDig)
                sb.AppendLine(localDig);
            if (loc is MermaidHouse)
                sb.AppendLine("美人鱼表演：进来几秒后自动开演，整场一分多钟（现实时间）。用 mermaid_show 等它演完并按顺序敲贝壳拿珍珠，别进来转一圈就出去（出去再进来要重新看）");
            if (loc is StardewValley.Locations.IslandWestCave1 cave)
            {
                if (cave.completed.Value)
                    sb.AppendLine("晶石洞谜题：已经解完（3 颗金核桃奖励已解锁）");
                else if (cave.netPhase.Value == StardewValley.Locations.IslandWestCave1.PHASE_WAIT_FOR_PLAYER_INPUT)
                    sb.AppendLine($"晶石洞谜题：第 {Math.Max(1, cave.currentDifficulty.Value - 2)} 轮等待点击，顺序 {GameActions.FormatCrystalSequence(cave.currentCrystalSequence.ToList(), cave.currentCrystalSequenceIndex.Value)}（也可直接用 crystal_cave 解完）");
                else
                    sb.AppendLine("晶石洞谜题：未完成（可用 crystal_cave 一键完成全部 5 轮，或 interact (6,2) 启动后按提示顺序点击晶石）");
            }
            Safe(sb, () =>
            {
                if (loc is StardewValley.Locations.IslandLocation il && il.locationGemBird.Value is { } bird && !bird.flying.Value)
                {
                    int bx = (int)(bird.position.X / 64f), by = (int)(bird.position.Y / 64f);
                    string gemName = GameActions.GemBirdDisplayName(bird.itemIndex.Value);
                    sb.AppendLine($"宝石鸟：今天姜岛下雨，({bx},{by}) 有一只掉【{gemName}】的宝石鸟（走过去会让它飞走并掉落{gemName}，对应 IslandShrine 的 {GameActions.GemBirdNameByLocation(loc.Name)} 基座）");
                }
                if (loc is StardewValley.Locations.IslandShrine shrine)
                {
                    var slots = GameActions.GemShrineSlots.Select(s =>
                    {
                        var ped = shrine.getObjectAtTile(s.tile.X, s.tile.Y) as StardewValley.Objects.ItemPedestal;
                        return (s.label, s.islandLoc, s.tile, ped?.heldObject.Value?.ItemId);
                    }).ToList();
                    sb.AppendLine(GameActions.FormatGemShrineStatus(shrine.puzzleFinished.Value, slots));
                }
                if (loc is StardewValley.Locations.IslandSouthEast se)
                {
                    var flutes = se.Objects.Pairs
                        .Where(p => p.Value.QualifiedItemId == "(O)464")
                        .OrderBy(p => (int)p.Key.Y).ThenBy(p => (int)p.Key.X)
                        .Select(p => (new Point((int)p.Key.X, (int)p.Key.Y), GameActions.ParseFlutePitch(p.Value)))
                        .ToList();
                    sb.AppendLine(GameActions.FormatMermaidPuzzleStatus(se.mermaidPuzzleFinished.Value, se.MermaidIsHere(), flutes));
                }
                if (loc is StardewValley.Locations.IslandSouthEastCave cave)
                {
                    int won = Game1.player.team.GetDroppedLimitedNutCount("Darts");
                    sb.AppendLine(GameActions.FormatPirateDartsStatus(
                        StardewValley.Locations.IslandSouthEastCave.isPirateNight(),
                        won, Game1.dayOfMonth, Game1.timeOfDay, Game1.IsRainingHere(cave)));
                }
            });

            sb.AppendLine();
            sb.AppendLine("## 背包（序号: 物品）");
            Safe(sb, () => AppendInventory(sb));
            if (!compact)
                Safe(sb, () => AppendDonationHints(sb));

            // 身上穿戴了什么：鞋子、戒指、帽子不在背包里，不写出来 AI 不知道戒指位还空着
            Safe(sb, () =>
            {
                sb.AppendLine();
                if (compact)
                {
                    sb.AppendLine("## 穿戴");
                    sb.AppendLine(GameActions.GearSummary());
                }
                else
                {
                    sb.AppendLine("## 穿戴（背包里有更好的鞋子、戒指会自动换上）");
                    sb.AppendLine(Once("gear", GameActions.GearOverview(), record: RecordSection("穿戴"), forceFull: ForceFull("穿戴")));
                }
            });

            // 箱子里有什么每次都给出来，不用靠记忆（东西多时只列每个箱子里最多的几样，全部用 list_chests）
            Safe(sb, () =>
            {
                if (compact)
                {
                    if (GameActions.ChestSummary() is string summary && summary != "还没有箱子")
                    {
                        sb.AppendLine();
                        sb.AppendLine("## 箱子");
                        sb.AppendLine($"{summary}（详单用 section=箱子 或 list_chests）");
                    }
                }
                else if (GameActions.ChestOverview() is string chests)
                {
                    sb.AppendLine();
                    sb.AppendLine("## 箱子（所有地点，按数量列主要物品；找某样东西用 list_chests item=名字）");
                    string shown = Once("chests", chests, record: RecordSection("箱子"), forceFull: ForceFull("箱子"));
                    // 折叠时也留一行摘要，不用重新查就知道箱子里大概有什么
                    sb.AppendLine(shown.StartsWith("（") ? $"（没变，略。摘要：{GameActions.ChestSummary()}；full=true 重看，查物用 list_chests）" : shown);
                }
            });

            if (!compact)
            {
                Safe(sb, () =>
                {
                    if (GameActions.StorageSpreadHint() is string storage)
                        sb.AppendLine(storage);
                    if (GameActions.BigChestUpgradeHint() is string upgrade)
                        sb.AppendLine(upgrade);
                });
            }

            Safe(sb, () =>
            {
                sb.AppendLine();
                if (compact)
                {
                    sb.AppendLine("## 农场机器");
                    sb.AppendLine(GameActions.FarmMachineSummary());
                }
                else
                {
                    sb.AppendLine("## 农场机器（含室内，完整位置用 list_machines）");
                    sb.AppendLine(Once("farm_machines", GameActions.FarmMachineOverview(), record: RecordSection("农场机器"), forceFull: ForceFull("农场机器")));
                }
            });

            sb.AppendLine();
            if (compact)
            {
                sb.AppendLine("## 本地出口");
                Safe(sb, () => sb.AppendLine(FormatCompactExits(Exits.Get(loc).Select(e => e.DisplayTarget()))));
            }
            else
            {
                sb.AppendLine("## 本地出口（travel_to 可以自动走多段路，下面只是本地点的直接出口）");
                Safe(sb, () =>
                {
                    var exits = Exits.Get(loc);
                    var lines = new StringBuilder();
                    if (exits.Count == 0)
                        lines.AppendLine("无");
                    foreach (var e in exits.OrderBy(e => e.DisplayTarget(), StringComparer.Ordinal))
                        lines.AppendLine("- " + e.Describe());
                    sb.AppendLine(Once("exits:" + loc.NameOrUniqueName, lines.ToString().TrimEnd(), record: RecordSection("本地出口"), forceFull: ForceFull("本地出口")));
                });
            }

            sb.AppendLine();
            sb.AppendLine("## 人物");
            Safe(sb, () => AppendCharacters(sb, loc, pt, compact));
            Safe(sb, () => AppendVillagerWhereabouts(sb, loc, RecordSection("人物"), compact, forceFull: ForceFull("人物")));
            Safe(sb, () => AppendAnimals(sb, loc, pt));

            sb.AppendLine();
            sb.AppendLine("## 作物（本地点全部）");
            Safe(sb, () =>
            {
                AppendCrops(sb, loc, pt, compact);
                if (loc is Farm && GameActions.FieldOverview(loc) is string fields)
                    sb.AppendLine(Once("fields", fields, record: RecordSection("作物"), forceFull: ForceFull("作物")));
                if (loc is Farm && FarmClutterHint(loc) is string clutter)
                    sb.AppendLine(clutter);
                if (GameActions.SprinklerClutterHint(loc) is string sprClutter)
                    sb.AppendLine(sprClutter);
                if (GameActions.UncoveredBySprinklerHint(loc) is string uncoveredSpr)
                    sb.AppendLine(uncoveredSpr);
                if (loc is not Farm && Util.TryGetFarm() is { } farmLoc)
                {
                    CountCrops(farmLoc, out int needWater, out int ready, out int total);
                    sb.AppendLine($"（农场概况：共 {total} 株作物，需浇水 {needWater}，可收获 {ready}）");
                }
            });

            sb.AppendLine();
            sb.AppendLine($"## 附近物体（半径 {config.ScanRadius} 格内；建筑与大树桩/大原木/大石头等大型障碍物全图列出，按距离排序）");
            Safe(sb, () => AppendNearby(sb, loc, pt));

            sb.AppendLine();
            if (offMap)
            {
                sb.AppendLine("## 文字地图");
                sb.AppendLine("（你在地图外面，四周什么都没有，地图省略；见上面“位置”里的说明）");
            }
            else
            {
                sb.AppendLine($"## 文字地图（以你为中心，左上角坐标=({pt.X - config.MapRadiusX},{pt.Y - config.MapRadiusY})，每个字符一格，向右 x+1，向下 y+1）");
                sb.AppendLine(Once("legend", "图例：" + Legend, record: RecordSection("文字地图"), forceFull: ForceFull("文字地图")));
                Safe(sb, () => AppendMap(sb, loc, pt));
            }

            Safe(sb, () => AppendQuests(sb, compact));

            if (!compact)
            {
                sb.AppendLine();
                sb.AppendLine("## 动物");
                Safe(sb, () => AppendAnimalsDetail(sb));
            }
            if (!compact && sectionFilter != null)
            {
                sb.AppendLine();
                sb.AppendLine("## 今日可做");
                if (todayItems == null || todayItems.Count == 0)
                    sb.AppendLine("今日无特别待办。");
                else
                {
                    foreach (var it in todayItems)
                        sb.AppendLine("- " + (string.IsNullOrWhiteSpace(it.FullText) ? it.Tag : it.FullText));
                }
            }
            return sb.ToString();
        }

        private static void AppendWorkInProgress(StringBuilder sb, Farmer player)
        {
            if (GameActions.ToolUpgradeStatus() is string tool)
                sb.AppendLine("工具升级：" + tool);
            if (player.daysUntilHouseUpgrade.Value > 0)
                sb.AppendLine($"农舍正在升级，还要 {player.daysUntilHouseUpgrade.Value} 天");
            var building = Util.TryGetFarm()?.buildings.FirstOrDefault(b => b.isUnderConstruction(ignoreUpgrades: false));
            if (building != null)
                sb.AppendLine($"Robin 正在农场施工：{building.buildingType.Value}（还要 {Math.Max(building.daysOfConstructionLeft.Value, building.daysUntilUpgrade.Value)} 天）");
        }

        private static void AppendWarnings(StringBuilder sb)
        {
            if (GameActions.ThreatWarning() is string threat)
                sb.AppendLine(threat);
            if (GameActions.BedtimeWarning() is string bed)
                sb.AppendLine(bed);
            if (GameActions.RestHint() is string restHint)
                sb.AppendLine(restHint);
            if (GameActions.ShippingBedtimeReminder() is string shipping)
                sb.AppendLine(shipping);
        }

        /// <summary>所有地点的蟹笼：哪里有收获、哪里没鱼饵。</summary>
        private static void AppendCrabPotSummary(StringBuilder sb)
        {
            var parts = new List<string>();
            foreach (var l in Util.LiveLocations())
            {
                int total = 0, ready = 0, noBait = 0;
                foreach (var obj in l.objects.Values)
                {
                    if (obj is not CrabPot pot)
                        continue;
                    total++;
                    if (pot.readyForHarvest.Value && pot.heldObject.Value != null)
                        ready++;
                    else if (pot.NeedsBait(Game1.player) && pot.bait.Value == null)
                        noBait++;
                }
                if (total > 0)
                    parts.Add($"{l.NameOrUniqueName} {total}个（可收 {ready}，没饵 {noBait}）");
            }
            if (parts.Count > 0)
                sb.AppendLine("蟹笼：" + string.Join("；", parts) + "（check_crab_pots location=地点）");
        }

        /// <summary>背包里能捐给博物馆、能交给社区中心收集包的东西。</summary>
        private static void AppendDonationHints(StringBuilder sb)
        {
            if (Knowledge.MuseumCollection() is { } collection)
                sb.AppendLine($"博物馆已捐 {collection.Count(p => p.Donated)}/{collection.Count} 件（用 museum_info 看缺哪些）");
            if (!Game1.player.hasOrWillReceiveMail("RarecrowSociety"))
            {
                var ownedRarecrows = new HashSet<int>();
                StardewValley.Utility.ForEachItem(item =>
                {
                    int n = Util.RarecrowNumber(item.QualifiedItemId);
                    if (n > 0)
                        ownedRarecrows.Add(n);
                    return ownedRarecrows.Count < Util.Rarecrows.Length;
                });
                if (Util.FormatRarecrowProgress(ownedRarecrows, false) is string rcLine)
                    sb.AppendLine(rcLine);
            }
            var museum = Knowledge.MuseumDonatable();
            if (museum.Count > 0)
                sb.AppendLine($"可以捐给博物馆：{string.Join("、", museum.Select(i => i.DisplayName))}（用 donate_museum）");

            if (Knowledge.CommunityCenterUnavailable() != null)
                return;
            var hints = new List<string>();
            var vaultHints = new List<string>();
            foreach (var b in Knowledge.Bundles().Where(b => !b.Complete && Knowledge.IsBundleAvailable(b)))
            {
                int cost = Knowledge.VaultCost(b);
                if (cost > 0)
                {
                    if (Game1.player.Money >= cost)
                        vaultHints.Add($"{b.DisplayName}({cost}g)");
                    continue;
                }
                var have = Knowledge.InventoryMatches(b);
                if (have.Count > 0)
                    hints.Add($"{string.Join("、", have)}→{b.DisplayName}");
            }
            if (hints.Count > 0)
                sb.AppendLine($"可以交给社区中心收集包：{string.Join("；", hints.Take(8))}（用 donate_bundles；bundle_info 看还缺什么）");
            if (vaultHints.Count > 0)
                sb.AppendLine($"金库收集包钱够交：{string.Join("、", vaultHints)}（用 donate_bundles pay_vault=true 交钱并领奖励）");
        }

        /// <summary>动物：总体待办（任何地点都显示）+ 当前地点里每只动物的状态。</summary>
        private static void AppendAnimals(StringBuilder sb, GameLocation loc, Point pt)
        {
            var farm = Util.TryGetFarm();
            if (farm?.IsWinterHere() == true && GameActions.WinterHeaterHint() is { } heaters)
                sb.AppendLine(heaters);
            var houses = GameActions.AnimalBuildings();
            var farmAnimals = farm != null ? farm.animals.Values : Enumerable.Empty<FarmAnimal>();
            var all = houses.SelectMany(h => h.house.animals.Values).Concat(farmAnimals).ToList();
            if (all.Count == 0)
                return;
            int unpet = all.Count(a => !a.wasPet.Value);
            int toolReady = all.Count(a => a.isAdult() && a.currentProduce.Value != null
                && a.GetHarvestType() == StardewValley.GameData.FarmAnimals.FarmAnimalHarvestType.HarvestWithTool);
            int floor = houses.Sum(h => h.house.objects.Values.Count(o => o.IsSpawnedObject));
            int hayMissing = houses.Sum(h => Math.Max(0, h.house.animalsThatLiveHere.Count
                - h.house.objects.Values.Count(o => o.QualifiedItemId == "(O)178")));
            sb.AppendLine($"（动物共 {all.Count} 只：今天没摸 {unpet}，可挤奶/剪毛 {toolReady}，屋里地上待捡产物 {floor} 个，食槽缺干草 {hayMissing} 份，" +
                $"筒仓干草 {farm?.piecesOfHay.Value ?? 0}。有待办就用 care_animals；全农场每只动物详情见 section=动物）");

            foreach (var a in loc.animals.Values.OrderBy(a => Util.Manhattan(a.TilePoint, pt)).Take(12))
            {
                var t = a.TilePoint;
                string state = a.isAdult() ? (a.currentProduce.Value != null ? "有产物" : "") : "幼崽";
                sb.AppendLine($"动物 {a.displayName}（{a.type.Value}）({t.X},{t.Y}) 好感{a.friendshipTowardFarmer.Value}/1000" +
                    $"{(a.wasPet.Value ? " 今天已摸" : " 今天没摸")}{(a.hasEatenAnimalCracker.Value ? " 已吃金色饼干" : "")}{(state.Length > 0 ? " " + state : "")}");
            }
        }

        /// <summary>单只动物的详细状态行（用于 section=动物）。纯函数，便于单测。</summary>
        internal static string FormatAnimalDetailLine(string name, string type, string whereLabel, Point tile,
            bool wasPet, int happiness, int friendship, bool isAdult, bool hasToolProduce, string produceName, bool ateCracker)
        {
            string produce = !isAdult ? "幼崽"
                : hasToolProduce ? $"可收产物（{(string.IsNullOrWhiteSpace(produceName) ? "可挤奶/剪毛" : produceName)}）"
                : "无待收工具产物";
            string cracker = ateCracker ? "｜已吃金色饼干" : "";
            return $"- {name}（{type}）｜{whereLabel} ({tile.X},{tile.Y})｜{(wasPet ? "今天已摸" : "今天没摸")}｜心情{happiness}/255 好感{friendship}/1000｜{produce}{cracker}";
        }

        /// <summary>全农场动物详单（section=动物，联机农场工人也可读 Farm 与各 AnimalHouse 同步状态）。</summary>
        private static void AppendAnimalsDetail(StringBuilder sb)
        {
            var farm = Util.TryGetFarm();
            if (farm?.IsWinterHere() == true && GameActions.WinterHeaterHint() is { } heaters)
                sb.AppendLine(heaters);
            var houses = GameActions.AnimalBuildings(includeEmpty: true);
            var entries = new List<(FarmAnimal animal, string whereLabel)>();
            var floorNotes = new List<string>();
            int totalFloor = 0;

            foreach (var (b, house) in houses)
            {
                string bName = StardewValley.TokenizableStrings.TokenParser.ParseText(b.GetData()?.Name) ?? b.buildingType.Value;
                string houseLabel = $"舍内：{bName}({b.tileX.Value},{b.tileY.Value})";
                foreach (var a in house.animals.Values)
                    entries.Add((a, houseLabel));
                var spawned = house.objects.Values.Where(o => o.IsSpawnedObject).ToList();
                if (spawned.Count > 0)
                {
                    totalFloor += spawned.Count;
                    var grouped = spawned.GroupBy(o => o.DisplayName).Select(g => $"{g.Key}x{g.Count()}");
                    floorNotes.Add($"{bName}({b.tileX.Value},{b.tileY.Value}) 地上：{string.Join("、", grouped)}");
                }
            }
            if (farm != null)
            {
                foreach (var a in farm.animals.Values)
                {
                    string homePart = a.home != null
                        ? $"（家：{(StardewValley.TokenizableStrings.TokenParser.ParseText(a.home.GetData()?.Name) ?? a.home.buildingType.Value)}({a.home.tileX.Value},{a.home.tileY.Value})）"
                        : "";
                    entries.Add((a, $"室外：Farm{homePart}"));
                }
            }

            if (entries.Count == 0 && totalFloor == 0)
            {
                sb.AppendLine("农场目前没有饲养动物。");
                return;
            }

            int unpet = entries.Count(e => !e.animal.wasPet.Value);
            int toolReady = entries.Count(e => e.animal.isAdult() && e.animal.currentProduce.Value != null
                && e.animal.GetHarvestType() == StardewValley.GameData.FarmAnimals.FarmAnimalHarvestType.HarvestWithTool);
            int hayMissing = houses.Sum(h => Math.Max(0, h.house.animalsThatLiveHere.Count
                - h.house.objects.Values.Count(o => o.QualifiedItemId == "(O)178")));
            sb.AppendLine($"动物共 {entries.Count} 只：今天没摸 {unpet}，可挤奶/剪毛 {toolReady}，舍内地上产物 {totalFloor} 个，食槽缺干草 {hayMissing} 份，筒仓干草 {farm?.piecesOfHay.Value ?? 0}（照料用 care_animals）");
            foreach (var note in floorNotes)
                sb.AppendLine($"- {note}");
            foreach (var (a, whereLabel) in entries.OrderBy(e => e.whereLabel, StringComparer.Ordinal).ThenBy(e => e.animal.displayName, StringComparer.Ordinal))
            {
                bool hasTool = a.isAdult() && a.currentProduce.Value != null
                    && a.GetHarvestType() == StardewValley.GameData.FarmAnimals.FarmAnimalHarvestType.HarvestWithTool;
                string prodName = hasTool ? Util.ObjectName(ItemRegistry.QualifyItemId(a.currentProduce.Value) ?? a.currentProduce.Value) : null;
                sb.AppendLine(FormatAnimalDetailLine(
                    a.displayName, a.type.Value, whereLabel, a.TilePoint,
                    a.wasPet.Value, a.happiness.Value, a.friendshipTowardFarmer.Value,
                    a.isAdult(), hasTool, prodName, a.hasEatenAnimalCracker.Value));
            }
        }

        internal static bool IsRainWatered(bool isOutdoors, bool isGreenhouse, bool isRainingHere) =>
            isOutdoors && !isGreenhouse && isRainingHere;

        internal static bool IsRainWateredLocation(GameLocation loc) =>
            loc != null && IsRainWatered(loc.IsOutdoors, loc.IsGreenhouse, loc.IsRainingHere());

        internal static string FormatTodayWeather(bool isRaining, bool isLightning, bool isSnowing, bool isGreenRain = false)
        {
            if (isGreenRain)
                return "绿雨";
            if (isRaining)
                return isLightning ? "雷雨" : "下雨";
            if (isSnowing)
                return "下雪";
            return "晴";
        }

        internal static string FormatTomorrowWeather(string code, string locationContextId, bool isGreenhouse)
        {
            string baseName = code switch
            {
                "Sun" => "晴",
                "Rain" => "下雨",
                "Storm" => "雷雨",
                "Snow" => "下雪",
                "Wind" => "刮风",
                "Festival" => "节日",
                "GreenRain" => "绿雨",
                null or "" => "晴",
                _ => code
            };
            if (code is "Rain" or "Storm" or "GreenRain")
            {
                if (isGreenhouse)
                    return baseName + "（温室仍需浇水）";
                if (string.Equals(locationContextId, "Island", StringComparison.OrdinalIgnoreCase))
                    return baseName + "（姜岛户外不用浇）";
                if (string.IsNullOrEmpty(locationContextId) || string.Equals(locationContextId, "Default", StringComparison.OrdinalIgnoreCase))
                    return baseName + "（农场户外不用浇）";
            }
            return baseName;
        }

        internal static string FormatWeatherSummary(
            string locationContextId,
            bool isGreenhouse,
            string hereToday,
            bool hereIsRaining,
            string hereTomorrowCode,
            string valleyToday,
            string islandToday,
            bool islandHasCrops)
        {
            string ctx = string.IsNullOrEmpty(locationContextId) ? "Default" : locationContextId;
            string tomorrow = FormatTomorrowWeather(hereTomorrowCode, ctx, isGreenhouse);

            if (string.Equals(ctx, "Island", StringComparison.OrdinalIgnoreCase))
            {
                string line = $"姜岛天气：{hereToday}，明天：{tomorrow}";
                if (!string.IsNullOrEmpty(valleyToday) && valleyToday != hereToday)
                    line += $"；山谷/农场今天：{valleyToday}";
                return line;
            }

            string todayText = isGreenhouse && hereIsRaining ? $"{hereToday}（温室仍需浇水）" : hereToday;
            string res = $"天气：{todayText}，明天天气：{tomorrow}";
            if (!string.Equals(ctx, "Default", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(valleyToday) && valleyToday != hereToday)
                res += $"；山谷/农场今天：{valleyToday}";
            if (islandHasCrops && !string.IsNullOrEmpty(islandToday))
                res += $"；姜岛今天：{islandToday}";
            return res;
        }

        private static bool HasIslandCrops()
        {
            if ((Game1.currentLocation as IslandWest ?? Game1.getLocationFromName("IslandWest") as IslandWest) is not IslandWest iw)
                return false;
            if (Exits.IslandHouseRestored(iw))
                return true;
            foreach (var tf in iw.terrainFeatures.Values)
            {
                if (tf is HoeDirt hd && hd.crop != null && !hd.crop.dead.Value && !hd.crop.forageCrop.Value)
                    return true;
            }
            return false;
        }

        private static string BuildWeatherSummary(GameLocation loc)
        {
            string ctxId = loc?.GetLocationContextId() ?? "Default";
            var ws = Game1.netWorldState?.Value;
            var hereW = loc != null ? loc.GetWeather() : ws?.GetWeatherForLocation("Default");
            var valleyW = ws?.GetWeatherForLocation("Default");

            bool hereRaining = hereW?.IsRaining ?? Game1.isRaining;
            bool hereLightning = hereW?.IsLightning ?? Game1.isLightning;
            bool hereSnowing = hereW?.IsSnowing ?? Game1.isSnowing;
            bool hereGreenRain = hereW?.IsGreenRain ?? Game1.isGreenRain;
            string hereToday = FormatTodayWeather(hereRaining, hereLightning, hereSnowing, hereGreenRain);

            string hereTomorrowCode = string.Equals(ctxId, "Default", StringComparison.OrdinalIgnoreCase)
                ? (!string.IsNullOrEmpty(valleyW?.WeatherForTomorrow) ? valleyW.WeatherForTomorrow : Game1.weatherForTomorrow)
                : hereW?.WeatherForTomorrow;

            string valleyToday = valleyW != null
                ? FormatTodayWeather(valleyW.IsRaining, valleyW.IsLightning, valleyW.IsSnowing, valleyW.IsGreenRain)
                : FormatTodayWeather(Game1.isRaining, Game1.isLightning, Game1.isSnowing, Game1.isGreenRain);

            bool islandHasCrops = HasIslandCrops();
            string islandToday = null;
            if (islandHasCrops && !string.Equals(ctxId, "Island", StringComparison.OrdinalIgnoreCase) && ws != null)
            {
                var islandW = ws.GetWeatherForLocation("Island");
                if (islandW != null)
                    islandToday = FormatTodayWeather(islandW.IsRaining, islandW.IsLightning, islandW.IsSnowing, islandW.IsGreenRain);
            }

            return FormatWeatherSummary(ctxId, loc?.IsGreenhouse == true, hereToday, hereRaining, hereTomorrowCode, valleyToday, islandToday, islandHasCrops);
        }

        private static bool HasWaterNearby(GameLocation loc, Point pt, int r)
        {
            for (int x = pt.X - r; x <= pt.X + r; x += 2)
                for (int y = pt.Y - r; y <= pt.Y + r; y += 2)
                    if (loc.isTileOnMap(x, y) && loc.isTileFishable(x, y))
                        return true;
            return false;
        }

        /// <summary>矿洞：层数、下楼梯/竖井/出口/电梯的位置。楼梯要先敲石头才会出现。</summary>
        private static void AppendMine(StringBuilder sb, GameLocation loc, Point pt)
        {
            if (loc is not MineShaft mine)
            {
                // 矿洞入口：AI 看得见电梯却不知道怎么坐。电梯就是 explore_mine 的 start_level，列出现在能按的层
                if (loc.Name == "Mine")
                {
                    int top = Math.Min(MineShaft.lowestLevelReached, 120) / 5 * 5;
                    sb.AppendLine(top < 5
                        ? "矿洞入口。电梯要下到第 5 层才解锁，现在用 explore_mine 从第 1 层往下走。"
                        : $"矿洞入口。坐电梯不用自己点电梯：explore_mine start_level=层数 直接到那一层再往下打（不耗体力）。现在能到：{string.Join("、", Enumerable.Range(1, top / 5).Select(i => i * 5))}。"
                          + (top >= 120 ? "120 层是最底层，下面没有了，别再选 120：铜矿 5~35、铁矿 45~75、金矿 85~115，铱矿去骷髅洞穴（explore_mine where=skull）。" : ""));
                }
                return;
            }
            var found = new List<(Point p, string what)>();
            int w = Pathfinder.MapWidth(loc), h = Pathfinder.MapHeight(loc);
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                {
                    string what = MineTile(loc, x, y);
                    if (what != null)
                        found.Add((new Point(x, y), what));
                }
            int monsters = loc.characters.Count(c => c is Monster);
            sb.AppendLine($"矿洞第 {mine.mineLevel} 层，怪物 {monsters} 只。每5层可以坐电梯；敲碎石头有机会出现下楼梯。用 explore_mine 可以自动打怪、找楼梯、往下走；fight 只打附近的怪。");
            if (found.Count == 0)
                sb.AppendLine("这一层还没有出现下楼梯，继续用镐敲石头（clear_area 或 use_tool pickaxe）。");
            foreach (var (p, what) in found.OrderBy(f => Util.Manhattan(f.p, pt)))
                sb.AppendLine($"{what} ({p.X},{p.Y})，用 interact 使用");
        }

        // 夜市的摊位没有 Action 属性，游戏在 BeachNightMarket.checkAction 里按图块编号判断
        private static string NightMarketTile(GameLocation loc, int x, int y)
        {
            if (loc is Submarine sub)
                return loc.getTileIndexAt(x, y, "Buildings", "submarine tiles") == 217
                    ? "潜艇控制台（现在" + GameActions.SubmarineState(sub) + "；" + (GameActions.SubmarineState(sub) switch
                    {
                        GameActions.SubmarineIdle => "interact 后 dialogue choice=0 下潜，然后直接 fish，会自己等到下潜完",
                        GameActions.SubmarineDescending => "正在往下沉，大约半分钟到底，别离开，直接 fish 会自己等",
                        GameActions.SubmarineReady => "对着水 fish 钓深海鱼；钓完 interact 选上浮",
                        _ => "正在回水面"
                    }) + "）"
                    : null;
            if (loc is not BeachNightMarket)
                return null;
            return loc.getTileIndexAt(x, y, "Buildings", "night market") switch
            {
                595 => "装饰品船商店",
                69 or 877 => "免费礼物摊（17:00 后）",
                653 => "深海潜艇钓鱼",
                399 => "旅行商人",
                70 => "魔法船商店",
                68 => "画家（17:00 后卖画）",
                1285 => "传送人",
                _ => null
            };
        }

        private static string MineTile(GameLocation loc, int x, int y)
        {
            if (loc is not MineShaft)
                return null;
            return loc.getTileIndexAt(x, y, "Buildings", "mine") switch
            {
                173 => "下楼梯",
                174 => "竖井（跳下去会连降几层并掉血）",
                115 => "出口梯子（离开矿洞）",
                112 => "电梯",
                194 => "装煤的矿车/煤袋（interact 一下掉出 6 块煤；explore_mine 路过会自己点）",
                _ => null
            };
        }

        private static void Safe(StringBuilder sb, Action section)
        {
            try
            {
                section();
            }
            catch (Exception ex)
            {
                sb.AppendLine($"（这一部分读取失败：{ex.GetType().Name} {ex.Message}）");
            }
        }

        private static T Safe<T>(Func<T> read, T fallback)
        {
            try
            {
                return read();
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>“你的小屋：农场 (74,44)，门口 (76,47)；你的田算门口 10 格内……”。只给联机时的农场工人。</summary>
        internal static string CabinLine(int x, int y, Point door, int radius) =>
            $"你的小屋：农场 ({x},{y})（左上角），门口 ({door.X},{door.Y})。联机时你的田算门口 {radius} 格以内：till_area、plant_seeds 不给坐标就开在、种在这一片，不碰主机和别人的田（要用全农场的田传 shared=true）";

        /// <summary>有暗黑护身符且铁路女巫雕像还在时的提示。纯逻辑，便于单测。</summary>
        internal static string FormatWitchStatueHint(bool hasDarkTalisman, bool statueGone, Point? statueTile)
        {
            if (!hasDarkTalisman || statueGone || statueTile is not Point p)
                return null;
            return $"女巫雕像：带着暗黑护身符去 Railroad ({p.X},{p.Y}) 用 interact 解除封印";
        }

        private static Point? FindWitchStatueTile(Railroad railroad)
        {
            if (railroad?.Map == null)
                return null;
            int w = Pathfinder.MapWidth(railroad), h = Pathfinder.MapHeight(railroad);
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    if (railroad.getTileIndexAt(x, y, "Buildings", "untitled tile sheet") == 287)
                        return new Point(x, y);
            return null;
        }

        private static string WitchStatueHint(Farmer player)
        {
            if (player == null || !player.hasDarkTalisman)
                return null;
            if (Game1.MasterPlayer?.mailReceived.Contains("witchStatueGone") == true
                || player.mailReceived.Contains("witchStatueGone"))
                return null;
            if (Game1.getLocationFromName("Railroad") is not Railroad railroad || railroad.witchStatueGone.Value)
                return null;
            return FormatWitchStatueHint(hasDarkTalisman: true, statueGone: false, FindWitchStatueTile(railroad));
        }

        /// <summary>秘密森林老大师卡诺利雕像：Woods.checkAction 按 Buildings 层 untitled tile sheet 编号 1140/1141 判定，没有 Action 属性。</summary>
        internal static bool IsWoodsStatueTile(Woods woods, int x, int y) =>
            woods != null && (uint)(woods.getTileIndexAt(x, y, "Buildings", "untitled tile sheet") - 1140) <= 1u;

        internal static List<Point> FindWoodsStatueTiles(Woods woods)
        {
            var found = new List<Point>();
            if (woods?.Map == null)
                return found;
            int w = Pathfinder.MapWidth(woods), h = Pathfinder.MapHeight(woods);
            for (int x = 0; x < w; x++)
                for (int y = 0; y < h; y++)
                    if (IsWoodsStatueTile(woods, x, y))
                        found.Add(new Point(x, y));
            return found;
        }

        internal static Point? FindWoodsStatueTile(Woods woods)
        {
            var tiles = FindWoodsStatueTiles(woods);
            return tiles.Count > 0 ? tiles[0] : null;
        }

        /// <summary>在秘密森林（Woods）“位置”段显示的老大师卡诺利雕像状态。纯逻辑，便于单测。</summary>
        internal static string FormatWoodsStatueStatus(Point? statueTile, bool unlocked, bool foundStardrop, bool hasSweetGemBerry, int freeSpots)
        {
            if (statueTile is not Point p)
                return null;
            if (foundStardrop)
                return $"老大师卡诺利雕像：({p.X},{p.Y})（已领取星之果实）";
            if (unlocked)
                return freeSpots > 0
                    ? $"老大师卡诺利雕像：({p.X},{p.Y})（已献上宝石甜莓、眼睛泛红，直接 interact x={p.X} y={p.Y} 即可领取星之果实）"
                    : $"老大师卡诺利雕像：({p.X},{p.Y})（已献上宝石甜莓，可领取星之果实，但背包没有空位：先腾出至少 1 个空位再 interact x={p.X} y={p.Y}）";
            return hasSweetGemBerry
                ? $"老大师卡诺利雕像：({p.X},{p.Y})（背包里有宝石甜莓！用 interact x={p.X} y={p.Y} item=\"宝石甜莓\" 献上，雕像眼睛变红后再 interact x={p.X} y={p.Y} 领取星之果实）"
                : $"老大师卡诺利雕像：({p.X},{p.Y})（未解锁：拿着宝石甜莓对 ({p.X},{p.Y}) 用 interact item=\"宝石甜莓\" 可换取星之果实）";
        }

        /// <summary>未领星之果实且背包有宝石甜莓或雕像已解锁时的全局提示。纯逻辑，便于单测。</summary>
        internal static string FormatWoodsStatueHint(bool hasSweetGemBerry, bool unlocked, bool foundStardrop, Point? statueTile)
        {
            if (foundStardrop || statueTile is not Point p || (!unlocked && !hasSweetGemBerry))
                return null;
            return unlocked
                ? $"秘密森林老大师卡诺利雕像已解锁：去 Woods ({p.X},{p.Y}) 用 interact 领取星之果实（需背包有空位）"
                : $"背包里有宝石甜莓：去秘密森林 Woods ({p.X},{p.Y}) 对老大师卡诺利雕像用 interact item=\"宝石甜莓\"，眼睛变红后再 interact 领取星之果实";
        }

        private static string WoodsStatueHint(Farmer player)
        {
            if (player == null || player.hasOrWillReceiveMail("CF_Statue"))
                return null;
            if (Game1.getLocationFromName("Woods") is not Woods woods)
                return null;
            bool unlocked = woods.hasUnlockedStatue.Value;
            bool hasBerry = player.Items.Any(i => i?.QualifiedItemId == "(O)417");
            return FormatWoodsStatueHint(hasBerry, unlocked, foundStardrop: false, FindWoodsStatueTile(woods));
        }

        internal sealed record SecretNoteDigSpot(int NoteId, string NoteName, string LocationName, Point Tile, string Reward, string DoneMail);

        /// <summary>
        /// 秘密纸条/日记残页的藏宝挖掘点（原版均为纯图片 `!image`，LetterViewerMenu 无文字，且坐标写死在各 Location.checkForBuriedItem 里）。
        /// 注意：日记残页 #2（1002）在 Data/SecretNotes 中是提示海盗湾钓黄貂鱼的纯文字残页，不是藏宝图；
        /// 反编译源码 IslandSecret.cs 里遗留的 (82,83) 属废弃地图（Data/Locations 中不存在 IslandSecret），不可列入此表。
        /// </summary>
        internal static readonly SecretNoteDigSpot[] SecretNoteDigSpots =
        {
            new(16, "秘密纸条 #16", "Railroad", new Point(12, 38), "财宝箱", "SecretNote16_done"),
            new(17, "秘密纸条 #17", "Town", new Point(98, 5), "诡异玩偶（绿）", "SecretNote17_done"),
            new(18, "秘密纸条 #18", "Desert", new Point(40, 55), "诡异玩偶（黄）", "SecretNote18_done"),
            new(1004, "日记残页 #4", "IslandWest", new Point(18, 42), "优质浮标+金核桃", "Island_W_BuriedTreasure"),
            new(1006, "日记残页 #6", "IslandWest", new Point(104, 74), "珍珠+金核桃", "Island_W_BuriedTreasure2"),
            new(1010, "日记残页 #10", "IslandNorth", new Point(27, 28), "鸵鸟蛋+金核桃", "Island_N_BuriedTreasure"),
        };

        /// <summary>阅读纸条后补充图片线索的准确坐标说明（供 use_item 读纸条时直接返回）。</summary>
        internal static string DescribeSecretNoteClue(int noteId)
        {
            var spot = SecretNoteDigSpots.FirstOrDefault(s => s.NoteId == noteId);
            if (spot != null)
                return $"{spot.NoteName}（藏宝图）：去 {spot.LocationName} ({spot.Tile.X},{spot.Tile.Y}) 用锄头（use_tool tool=hoe x={spot.Tile.X} y={spot.Tile.Y}）挖掘，可获得{spot.Reward}";
            return noteId switch
            {
                19 => "秘密纸条 #19（路线图）：按箭头从柳巷 1 号门口走到刘易斯家背后，对屋后雕像 interact 可拿纯金刘易斯雕像",
                20 => "秘密纸条 #20（路线图）：按箭头走到 Joja 超市旁货车驾驶室旁 interact，交 1 个兔子的脚可换特殊魅力（永久提升每日运气）",
                _ => null
            };
        }

        /// <summary>已读且未挖的纸条藏宝点全局提示。纯逻辑，便于单测。</summary>
        internal static string FormatSecretNoteDigHints(IEnumerable<int> seenNotes, Func<string, bool> hasDoneMail)
        {
            if (seenNotes == null || hasDoneMail == null)
                return null;
            var seen = seenNotes as ICollection<int> ?? seenNotes.ToHashSet();
            var pending = SecretNoteDigSpots.Where(s => seen.Contains(s.NoteId) && !hasDoneMail(s.DoneMail)).ToList();
            if (pending.Count == 0)
                return null;
            return "已读纸条藏宝点（带锄头过去用 use_tool tool=hoe 挖掘）："
                + string.Join("；", pending.Select(s => $"{s.NoteName} → {s.LocationName} ({s.Tile.X},{s.Tile.Y})（{s.Reward}）"));
        }

        /// <summary>当前地图上已读且未挖的纸条藏宝点提示。纯逻辑，便于单测。</summary>
        internal static string FormatLocalSecretNoteDigHints(string locationName, IEnumerable<int> seenNotes, Func<string, bool> hasDoneMail)
        {
            if (string.IsNullOrEmpty(locationName) || seenNotes == null || hasDoneMail == null)
                return null;
            var seen = seenNotes as ICollection<int> ?? seenNotes.ToHashSet();
            var pending = SecretNoteDigSpots
                .Where(s => s.LocationName.Equals(locationName, StringComparison.OrdinalIgnoreCase) && seen.Contains(s.NoteId) && !hasDoneMail(s.DoneMail))
                .ToList();
            if (pending.Count == 0)
                return null;
            return "本地纸条藏宝点：" + string.Join("；", pending.Select(s =>
                $"{s.NoteName} → ({s.Tile.X},{s.Tile.Y})（{s.Reward}，用 use_tool tool=hoe x={s.Tile.X} y={s.Tile.Y} 挖掘）"));
        }

        private static string SecretNoteDigHint(Farmer player) =>
            player == null ? null : FormatSecretNoteDigHints(player.secretNotesSeen, player.hasOrWillReceiveMail);

        /// <summary>旅行货车（猪车）的可见提示：周五/周日在森林营业至 20:00。纯逻辑，便于单测。</summary>
        internal static string FormatTravelingCartHint(bool isCartDay, int timeOfDay, bool inForest, Point counterTile)
        {
            if (!isCartDay)
                return null;
            if (timeOfDay < 2000)
                return inForest
                    ? $"旅行货车（猪车）正在营业：柜台在 ({counterTile.X},{counterTile.Y})（20:00 收摊），用 open_shop 打开商店（或 interact x={counterTile.X} y={counterTile.Y}）"
                    : "旅行货车（猪车）今天在森林 Forest 营业（20:00 收摊），去 Forest 后用 open_shop 逛货车";
            return inForest ? "旅行货车（猪车）今天来过，20:00 已经收摊了" : null;
        }

        /// <summary>姜岛度假村酒吧（ResortBar，格斯随机上岛日约 12:10-17:20 在 IslandSouth (14,22) 营业）的提示。学会热带咖喱后图外不再主动催，仅在岛南位置段被动标明。纯逻辑，便于单测。</summary>
        internal static string FormatResortBarHint(bool gusVisitingToday, int timeOfDay, bool inIslandSouth, bool knowsTropicalCurry, Point counterTile)
        {
            if (!gusVisitingToday)
                return null;
            if (!inIslandSouth && knowsTropicalCurry)
                return null;
            string curryNote = knowsTropicalCurry ? "" : "，出售完美度所需的热带咖喱食谱（2000g）";
            if (timeOfDay < 1720)
            {
                string status = timeOfDay < 1200 ? "约 12:10-17:20 营业" : "正在营业，17:20 左右收摊";
                return inIslandSouth
                    ? $"度假村酒吧（ResortBar）今天格斯值班（{status}{curryNote}）：吧台在 ({counterTile.X},{counterTile.Y})，用 open_shop shop_id=ResortBar 打开（或 interact x={counterTile.X} y={counterTile.Y}）"
                    : $"今天格斯去姜岛度假村开酒吧（IslandSouth 吧台 ({counterTile.X},{counterTile.Y})，{status}{curryNote}），去 IslandSouth 后用 open_shop shop_id=ResortBar";
            }
            return inIslandSouth ? "度假村酒吧（ResortBar）今天格斯来过，17:20 后已收摊" : null;
        }

        /// <summary>自己家（主机 FarmHouse、农场工人自己的 Cabin）里未拆开的礼物盒提示。纯逻辑，便于单测。</summary>
        internal static string FormatHomeGiftboxHint(bool isInHome, string homeName, Point tile, string itemsSummary)
        {
            string inside = string.IsNullOrEmpty(itemsSummary) ? "" : $"（里面有：{itemsSummary}）";
            return isInHome
                ? $"屋里 ({tile.X},{tile.Y}) 有一个未打开的礼物盒{inside}，用 interact x={tile.X} y={tile.Y} 打开"
                : $"你家里（{homeName}）的 ({tile.X},{tile.Y}) 还有一个未打开的礼物盒{inside}，先 travel_to 回家（{homeName}）再 interact x={tile.X} y={tile.Y} 打开";
        }

        /// <summary>玩家站立/坐下状态行。纯函数便于单测。</summary>
        internal static string FormatPlayerPositionLine(Point pt, int facingDirection, bool isSitting) => isSitting
            ? $"你正坐在 ({pt.X},{pt.Y})，面朝{Util.DirName(facingDirection)}（再次 interact 当前格或移动即可起身）"
            : $"你站在 ({pt.X},{pt.Y})，面朝{Util.DirName(facingDirection)}";

        /// <summary>把地图自带座位（MapSeat.seatType，例如酒吧椅子/吧台凳/镇上长椅）转成可读名称。纯函数便于单测。</summary>
        internal static string MapSeatLabel(string seatType)
        {
            if (string.IsNullOrWhiteSpace(seatType))
                return "椅子";
            string s = seatType.Trim().ToLowerInvariant();
            if (s.StartsWith("stool"))
                return "凳子";
            if (s.StartsWith("bench") || s.EndsWith("bench") || s.StartsWith("picnic"))
                return "长椅";
            if (s.EndsWith("swings"))
                return "秋千";
            if (s == "playground")
                return "游乐设施座位";
            return "椅子";
        }

        /// <summary>地图/附近物体里礼物盒的显示文字与操作提示（区分自己家与别人的开局礼物盒）。纯逻辑，便于单测。</summary>
        internal static (string name, string hint) FormatGiftboxFeature(bool isStarterGift, bool canOpen, string ownerName, string myHomeName, string itemsSummary)
        {
            string inside = string.IsNullOrEmpty(itemsSummary) ? "" : $"（里面有：{itemsSummary}）";
            if (isStarterGift && !canOpen)
            {
                string who = string.IsNullOrEmpty(ownerName) ? "其他玩家" : ownerName;
                return ($"别人的开局礼物盒{inside}（{who} 的，你打不开；你自己的在 {myHomeName} 里）", "");
            }
            return ($"礼物盒{inside}", "interact 打开");
        }

        private static string HomeGiftboxHint(Farmer player, GameLocation currentLoc)
        {
            var home = Utility.getHomeOfFarmer(player);
            if (home == null)
                return null;
            foreach (var pair in home.Objects.Pairs)
            {
                if (pair.Value is not Chest { giftbox.Value: true } gift)
                    continue;
                string items = string.Join("、", gift.Items.Where(i => i != null).Select(i => $"{Util.ItemDisplayName(i)}x{i.Stack}"));
                return FormatHomeGiftboxHint(
                    currentLoc == home || currentLoc?.NameOrUniqueName == home.NameOrUniqueName,
                    home.NameOrUniqueName,
                    new Point((int)pair.Key.X, (int)pair.Key.Y),
                    items);
            }
            return null;
        }

        /// <summary>“今日：生日 艾米丽（送最爱的礼物好感 8 倍）；节日 无”。天气和运气在上面一行已经写了，这里不重复。</summary>
        internal static string TodayLine(IReadOnlyCollection<string> birthdays, string festival)
        {
            string b = birthdays is { Count: > 0 } ? $"生日 {string.Join("、", birthdays)}（生日当天送最爱的礼物好感 8 倍，不受每周 2 次限制）" : "生日 无";
            return $"今日：{b}；节日 {(string.IsNullOrEmpty(festival) ? "无" : festival)}";
        }

        /// <summary>
        /// “位置”段第一行：地点名、室内还是室外、地图大小（M11 确认室内室外都有，并写明坐标范围）。
        /// 地图大小是格子数，坐标从 (0,0) 到 (宽-1,高-1)，和“你站在 (x,y)”同一套。
        /// </summary>
        internal static string LocationLine(string name, string displayName, bool outdoors, int width, int height)
        {
            string shown = string.IsNullOrEmpty(displayName) || displayName == name ? name : $"{name}（{displayName}）";
            return $"地点：{shown}，{(outdoors ? "室外" : "室内")}，地图大小 {width}x{height}（坐标 x 是 0~{width - 1}，y 是 0~{height - 1}）";
        }

        private void AppendInventory(StringBuilder sb)
        {
            var items = Game1.player.Items;
            int empty = 0;
            var parts = new List<string>();
            Func<Item, string> reserved;
            try
            {
                reserved = GameActions.ReservedChecker();
            }
            catch
            {
                reserved = _ => null;
            }
            for (int i = 0; i < Game1.player.MaxItems && i < items.Count; i++)
            {
                if (items[i] == null)
                {
                    empty++;
                    continue;
                }
                string mark = i == Game1.player.CurrentToolIndex ? "（手持）" : "";
                // 任务、特别订单、收集包要交的：别吃、别卖、别扔
                if (reserved(items[i]) is string why)
                    mark += $"【留着：{why}】";
                parts.Add($"{i}: {Util.ItemLabel(items[i])}{mark}");
            }
            foreach (var p in parts)
                sb.AppendLine(p);
            var here = Game1.currentLocation;
            bool onFarm = here is Farm || here is FarmHouse || here?.ParentBuilding?.GetParentLocation() is Farm;
            sb.AppendLine($"背包空位：{empty} 个（共 {Game1.player.MaxItems} 格）"
                + (onFarm && empty <= 4 ? "。快满了：出农场前先 tidy_backpack purpose=（mine/fish/town）把用不上的存进箱子" : ""));
        }

        /// <summary>
        /// 其他地点的村民现在在哪（按地点分组，一行一个地点），方便规划去认识人、找人送礼。
        /// 只列能社交、在可进入地图上的村民（跳过 SVE 的 *_WarpRoom 后台房间与地图外影子 NPC）；
        /// 用 Once 去重，避免 50+ 模组村民在没人移动时每次 get_state 都重复刷屏占 token。
        /// </summary>
        private void AppendVillagerWhereabouts(StringBuilder sb, GameLocation here, bool record = true, bool compact = false, bool forceFull = false)
        {
            var byLocation = new Dictionary<string, List<string>>();
            int total = 0, unmet = 0, untalked = 0;
            var birthdayElsewhere = new List<string>();
            var seen = new HashSet<string>();
            bool anyEstimated = false;
            Utility.ForEachVillager(n =>
            {
                if (n.CanSocialize && n.currentLocation != null && n.currentLocation != here && !n.IsInvisible
                    && n.TilePoint.X >= 0 && n.TilePoint.Y >= 0
                    && !GameActions.IsShadowVillager(n, seen)
                    && GameActions.SpotOf(n, estimate: false) is var spot && spot.Location != null
                    && !ModSupport.IsWarpRoom(spot.Location))
                {
                    anyEstimated |= !spot.Live;
                    total++;
                    string mark = "";
                    if (!Game1.player.friendshipData.TryGetValue(n.Name, out var f))
                    {
                        mark = "(未认识)";
                        unmet++;
                        untalked++;
                    }
                    else if (f.TalkedToToday)
                        mark = "✓";
                    else
                        untalked++;
                    string key = spot.Known ? spot.Location : "位置不明";
                    if (n.isBirthday())
                    {
                        mark += "【生日】";
                        birthdayElsewhere.Add($"{n.displayName}【生日】在 {key}");
                    }
                    if (!byLocation.TryGetValue(key, out var names))
                        byLocation[key] = names = new List<string>();
                    names.Add(n.displayName + mark);
                }
                return true;
            });
            if (byLocation.Count == 0)
                return;
            if (compact)
            {
                string bPart = birthdayElsewhere.Count > 0 ? $"；{string.Join("、", birthdayElsewhere)}" : "";
                sb.AppendLine($"其他地点村民 {total} 人（未认识 {unmet}，今未聊 {untalked}{bPart}；去向见 section=人物，找人用 interact/give_gift 自动寻路）");
                return;
            }
            var body = new StringBuilder();
            body.AppendLine($"其他地点的村民（✓=今天聊过，未认识的标出来了；interact/give_gift 传名字会自动走过去{(anyEstimated ? "；联机时别的地图看不到实时位置，这里按今天日程推算" : "")}）：");
            foreach (var (location, names) in byLocation.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal))
                body.AppendLine($"  {location}：{string.Join("、", names)}");
            string shown = Once("villagers", body.ToString().TrimEnd(), record: record, forceFull: forceFull);
            sb.AppendLine(shown.StartsWith("（") ? "其他地点的村民：" + shown : shown);
        }

        private void AppendCharacters(StringBuilder sb, GameLocation loc, Point pt, bool compact = false)
        {
            int count = 0;
            int nonBirthdayVillagerRank = 0;
            bool narrowedAny = false;
            foreach (var npc in loc.characters.OrderBy(c => Util.Manhattan(c.TilePoint, pt)))
            {
                if (npc.IsInvisible)
                    continue;
                var t = npc.TilePoint;
                string extra = "";
                if (npc is Monster m)
                    extra = m is StardewValley.Monsters.Mummy { reviveTimer.Value: > 0 } downed
                        ? $" [倒在地上，{(downed.reviveTimer.Value + 999) / 1000} 秒后满血爬起来；武器砍不动，只有炸弹能炸死]"
                        : $" [怪物 HP {m.Health}]";
                else if (npc is Pet)
                    extra = " [宠物]";
                else if (npc is Horse)
                    extra = " [马]";
                else if (npc is StardewValley.Characters.TrashBear)
                    extra = GameActions.TrashBearTag();
                else if (npc.IsVillager)
                {
                    bool isBday = npc.isBirthday();
                    int dist = Util.Manhattan(npc.TilePoint, pt);
                    int rank = isBday ? -1 : nonBirthdayVillagerRank++;
                    bool fullVillager = !compact || ShouldIncludeGiftTable(isBday, rank, dist);
                    if (fullVillager)
                    {
                        string capTag = null;
                        if (Game1.player.friendshipData.TryGetValue(npc.Name, out var f))
                        {
                            capTag = GameActions.ShortFriendshipCapTag(npc, f);
                            extra = $" [好感 {f.Points / 250}心({f.Points}) 今天{(f.TalkedToToday ? "已" : "未")}聊天 本周送礼{f.GiftsThisWeek}/2{(f.GiftsToday > 0 ? " 今天已送礼" : "")}{(capTag != null ? " " + capTag : "")}]";
                        }
                        else
                            extra = " [还没认识]";
                        if (isBday)
                            extra += capTag != null ? " 【今天生日，但好感已封顶】" : " 【今天生日！】";
                        // 背包里对他来说是最爱/喜欢/讨厌的东西，帮助送礼决策（好感已封顶时不再推普通礼物表）
                        if (capTag == null && (dist <= 20 || isBday))
                        {
                            var tastes = Knowledge.InventoryTastes(npc);
                            var parts = new List<string>();
                            foreach (int taste in new[] { NPC.gift_taste_love, NPC.gift_taste_like, NPC.gift_taste_hate })
                                if (tastes.TryGetValue(taste, out var items))
                                    parts.Add($"{Knowledge.TasteName(taste)}:{string.Join("、", items.Take(5))}");
                            if (parts.Count > 0)
                                extra += " 背包礼物[" + string.Join(" ", parts) + "]";
                        }
                    }
                    else
                    {
                        narrowedAny = true;
                    }
                }
                sb.AppendLine($"- {(npc is Monster mon ? GameActions.MonsterName(mon) : npc.displayName)}（{npc.Name}）在 ({t.X},{t.Y}){extra}");
                if (++count >= 20)
                    break;
            }
            if (narrowedAny)
                sb.AppendLine("（其余本地村民好感与送礼喜好见 section=人物 或 gift_info）");
            // 动物由 AppendAnimals 单独列出（带好感和产物状态）
            if (count == 0 && loc.animals.Length == 0)
                sb.AppendLine("无");
        }

        public static void CountCrops(GameLocation loc, out int needWater, out int ready, out int total)
        {
            needWater = ready = total = 0;
            if (loc == null)
                return;
            foreach (var pair in loc.terrainFeatures.Pairs)
            {
                if (pair.Value is HoeDirt hd && hd.crop != null && !hd.crop.dead.Value)
                {
                    total++;
                    if (hd.readyForHarvest())
                        ready++;
                    else if (NeedsWater(hd))
                        needWater++;
                }
            }
            foreach (var pair in loc.Objects.Pairs)
            {
                if (pair.Value is not StardewValley.Objects.IndoorPot pot)
                    continue;
                if (pot.bush.Value is { size.Value: Bush.greenTeaBush } potBush)
                {
                    total++;
                    if (potBush.readyForHarvest())
                        ready++;
                }
                else if (pot.heldObject.Value != null)
                {
                    total++;
                    ready++;
                }
                else if (pot.hoeDirt.Value is { crop: not null } potDirt && !potDirt.crop.dead.Value)
                {
                    total++;
                    if (potDirt.readyForHarvest())
                        ready++;
                    else if (NeedsWater(potDirt))
                        needWater++;
                }
            }
            foreach (var (_, teaBush) in GroundTeaBushes(loc))
            {
                total++;
                if (teaBush.readyForHarvest())
                    ready++;
            }
        }

        /// <summary>地里种的茶树：在 largeTerrainFeatures 里（不在 terrainFeatures），size 3 的 Bush 只占 1 格（Bush.getBoundingBox）。</summary>
        internal static IEnumerable<(Point Tile, Bush Bush)> GroundTeaBushes(GameLocation loc) =>
            loc?.largeTerrainFeatures == null ? Enumerable.Empty<(Point, Bush)>()
                : loc.largeTerrainFeatures.OfType<Bush>().Where(b => b.size.Value == Bush.greenTeaBush)
                    .Select(b => (new Point((int)b.Tile.X, (int)b.Tile.Y), b)).ToList();

        public static bool NeedsWater(HoeDirt hd)
            => hd.crop != null && !hd.crop.dead.Value && !hd.crop.forageCrop.Value && !hd.isWatered() && hd.needsWatering() && !hd.readyForHarvest() && !DiesAtSeasonChange(hd);

        /// <summary>
        /// 季末最后一天、明天换季就会枯死的作物（和 Crop.newDay 一样：室外、不是四季都能种的地方、下个季节不在作物的季节里）。
        /// 浇了也白浇。温室、姜岛（SeedsIgnoreSeasonsHere）和跨季作物不算。
        /// </summary>
        public static bool DiesAtSeasonChange(HoeDirt hd)
        {
            var crop = hd?.crop;
            var loc = hd?.Location;
            if (crop == null || loc == null || Game1.dayOfMonth != 28 || !loc.IsOutdoors || loc.SeedsIgnoreSeasonsHere())
                return false;
            // 有自己季节的地方（比如沙漠以外的特殊地图）不按全局换季推
            if (loc.GetSeason() != Game1.season)
                return false;
            var next = (Season)(((int)Game1.season + 1) % 4);
            var seasons = crop.GetData()?.Seasons;
            return seasons != null && !seasons.Contains(next);
        }

        /// <summary>这块地图上明天换季会枯死、今天还没熟的作物数。</summary>
        public static int DoomedCrops(GameLocation loc)
            => loc == null ? 0 : loc.terrainFeatures.Pairs.Count(p => p.Value is HoeDirt hd && hd.crop != null && !hd.crop.dead.Value
                && !hd.readyForHarvest() && DiesAtSeasonChange(hd));

        public static int DaysLeft(Crop crop)
        {
            if (crop.fullyGrown.Value && crop.dayOfCurrentPhase.Value > 0)
                return crop.dayOfCurrentPhase.Value;
            int days = 0;
            var phases = crop.phaseDays;
            for (int i = crop.currentPhase.Value; i < phases.Count - 1; i++)
                days += phases[i];
            return Math.Max(0, days - crop.dayOfCurrentPhase.Value);
        }

        internal static string FormatFruitTreeLabel(string fruitName, int fruitCount)
        {
            string baseName = string.IsNullOrEmpty(fruitName) ? "果树" : fruitName + "树";
            return fruitCount > 0 ? $"{baseName}（{fruitCount} 个果子）" : baseName;
        }

        internal readonly struct CropTileInfo
        {
            public readonly Point Tile;
            public readonly string Name;
            public readonly int DaysLeft;
            public readonly bool Ready;
            public readonly bool NeedsWater;
            public readonly bool IsWatered;

            public CropTileInfo(Point tile, string name, int daysLeft, bool ready, bool needsWater, bool isWatered)
            {
                Tile = tile;
                Name = name;
                DaysLeft = daysLeft;
                Ready = ready;
                NeedsWater = needsWater;
                IsWatered = isWatered;
            }
        }

        /// <summary>纯逻辑：判断作物是否为姜岛野生姜（Crop.forageCrop &amp;&amp; whichForageCrop == "2"，对照 Crop.cs:37,472、HoeDirt.cs:471,760）。</summary>
        internal static bool IsGingerCrop(bool isForageCrop, string whichForageCrop) =>
            isForageCrop && whichForageCrop == Crop.forageCrop_gingerID;

        internal static bool IsGingerCrop(Crop crop) =>
            crop != null && IsGingerCrop(crop.forageCrop.Value, crop.whichForageCrop.Value);

        /// <summary>纯逻辑：格式化本地点野生姜坐标行（姜岛西/岛北自然刷出，不能用手收，必须用锄头挖）。</summary>
        internal static string FormatWildGingerLine(IReadOnlyList<Point> tiles, Point pt)
        {
            if (tiles == null || tiles.Count == 0)
                return null;
            string coords = Util.Coords(tiles.OrderBy(p => Util.Manhattan(p, pt)), 30);
            return $"野生姜 {tiles.Count} 处（不能用手收，必须用锄头 use_tool tool=hoe 或 clear_area 挖取）：{coords}";
        }

        /// <summary>纯逻辑：耕地（HoeDirt）在附近物体、文字地图与 TileName 中的分类。野生姜必须用锄头挖；采集作物（姜/大葱）不用 indexOfHarvest 以免显示“?”。</summary>
        internal static (char ch, string name, string hint) ClassifyHoeDirt(
            bool hasCrop, bool isWatered, string cropName, bool isDead, bool isGinger, bool isReadyForHarvest, bool needsWater)
        {
            if (!hasCrop)
                return isWatered ? (':', "空耕地(湿)", "") : ('=', "空耕地(干)", "");
            string label = string.IsNullOrEmpty(cropName) ? "未知作物" : cropName;
            if (isDead)
                return ('d', "枯死的" + label, "镰刀");
            if (isGinger)
                return ('?', "野生姜", "锄头（use_tool tool=hoe 或 clear_area 挖取）");
            if (isReadyForHarvest)
                return ('!', label + "(可收获)", "interact 或 harvest_crops");
            if (needsWater)
                return ('v', label + "(需浇水)", "水壶");
            return ('c', label, "");
        }

        internal static string CropDisplayName(Crop crop)
        {
            if (crop == null)
                return "";
            if (crop.forageCrop.Value)
            {
                return crop.whichForageCrop.Value switch
                {
                    "1" => "大葱",
                    "2" => "姜",
                    _ => "采集作物",
                };
            }
            string name = Util.ObjectName(crop.indexOfHarvest.Value);
            return string.IsNullOrEmpty(name) ? "未知作物" : name;
        }

        /// <summary>按作物分组的摘要行（纯函数，便于单测）。紧凑版只输出分组摘要，非紧凑版附逐格详情（最多 60 格）。</summary>
        internal static List<string> FormatCropGroups(IReadOnlyList<CropTileInfo> crops, Point pt, bool compact, int maxDetail = 60)
        {
            var lines = new List<string>();
            if (crops == null || crops.Count == 0)
                return lines;

            foreach (var g in crops.GroupBy(c => c.Name).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                int count = g.Count();
                int readyCount = g.Count(c => c.Ready);
                int needWaterCount = g.Count(c => !c.Ready && c.NeedsWater);
                var growingList = g.Where(c => !c.Ready).ToList();

                var parts = new List<string>();
                if (readyCount == count)
                {
                    parts.Add("全部可收");
                }
                else
                {
                    if (readyCount > 0)
                        parts.Add($"{readyCount} 格可收");
                    int minDays = growingList.Min(c => c.DaysLeft);
                    int maxDays = growingList.Max(c => c.DaysLeft);
                    string dayText = minDays == maxDays ? $"{minDays} 天后熟" : $"{minDays}~{maxDays} 天后熟";
                    parts.Add(readyCount > 0 ? $"其余 {dayText}" : dayText);
                    if (needWaterCount > 0)
                        parts.Add($"{needWaterCount} 格没浇");
                    else
                        parts.Add("已浇水");
                }

                int minX = g.Min(c => c.Tile.X), maxX = g.Max(c => c.Tile.X);
                int minY = g.Min(c => c.Tile.Y), maxY = g.Max(c => c.Tile.Y);
                string range = (minX == maxX && minY == maxY)
                    ? $"坐标 ({minX},{minY})"
                    : $"坐标范围 ({minX},{minY})~({maxX},{maxY})";
                parts.Add(range);

                lines.Add($"作物：{g.Key} {count} 格（{string.Join("，", parts)}）");
            }

            if (compact)
            {
                lines.Add("（逐格作物详情见 section=作物 或 map_info 传 x,y）");
            }
            else
            {
                var ordered = crops.OrderBy(c => Util.Manhattan(c.Tile, pt)).ThenBy(c => c.Tile.Y).ThenBy(c => c.Tile.X).ToList();
                var shown = ordered.Take(maxDetail).Select(c =>
                {
                    string st = c.Ready
                        ? "可收获"
                        : $"{c.DaysLeft}天后熟" + (c.NeedsWater ? "/未浇水" : (c.IsWatered ? "/已浇水" : ""));
                    return $"({c.Tile.X},{c.Tile.Y}){c.Name}[{st}]";
                });
                string extra = ordered.Count > maxDetail ? $" ……还有 {ordered.Count - maxDetail} 格，可用 map_info 传 x,y 查指定格子" : "";
                lines.Add($"逐格详情：{string.Join("、", shown)}{extra}");
            }

            return lines;
        }

        /// <summary>纯逻辑：将花盆中种植的茶树汇总为可读行。</summary>
        internal static string FormatIndoorPotTeaBushes(IReadOnlyList<(Point Tile, int Age, bool Ready)> bushes, Point pt)
            => FormatTeaBushes("花盆茶树", bushes, pt);

        /// <summary>纯逻辑：茶树（地里的或花盆里的）汇总为可读行；可收获的 harvest_crops 会摇下茶叶。</summary>
        internal static string FormatTeaBushes(string label, IReadOnlyList<(Point Tile, int Age, bool Ready)> bushes, Point pt)
        {
            if (bushes == null || bushes.Count == 0)
                return null;
            int readyCount = bushes.Count(b => b.Ready);
            var growing = bushes.Where(b => !b.Ready && b.Age < Bush.daysToMatureGreenTeaBush).ToList();
            int matureIdle = bushes.Count - readyCount - growing.Count;
            var parts = new List<string>();
            if (readyCount > 0)
                parts.Add($"{readyCount} 株可收获茶叶（harvest_crops 会一起摘）");
            if (matureIdle > 0)
                parts.Add($"{matureIdle} 株已成熟（每季 22-28 日产茶叶）");
            if (growing.Count > 0)
            {
                int minLeft = growing.Min(b => Bush.daysToMatureGreenTeaBush - b.Age);
                int maxLeft = growing.Max(b => Bush.daysToMatureGreenTeaBush - b.Age);
                string daysText = minLeft == maxLeft ? $"还差约 {minLeft} 天成熟" : $"还差约 {minLeft}~{maxLeft} 天成熟";
                parts.Add($"{growing.Count} 株成长中（{daysText}）");
            }
            string coords = Util.Coords(bushes.Select(b => b.Tile).OrderBy(p => Util.Manhattan(p, pt)), 30);
            return $"{label} {bushes.Count} 株（{string.Join("，", parts)}，不需浇水）：{coords}";
        }

        private void AppendCrops(StringBuilder sb, GameLocation loc, Point pt, bool compact = false)
        {
            var needWater = new List<Point>();
            var ready = new List<Point>();
            var dead = new List<Point>();
            var emptyDirt = new List<Point>();
            var wildGinger = new List<Point>();
            var cropInfos = new List<CropTileInfo>();
            var fruitTreesReady = new List<Point>();
            var potTeaBushes = new List<(Point Tile, int Age, bool Ready)>();
            var groundTeaBushes = new List<(Point Tile, int Age, bool Ready)>();
            int readyFruits = 0;
            foreach (var (teaTile, teaBush) in GroundTeaBushes(loc))
            {
                bool teaReady = teaBush.readyForHarvest();
                groundTeaBushes.Add((teaTile, teaBush.getAge(), teaReady));
                if (teaReady)
                    ready.Add(teaTile);
            }

            foreach (var pair in loc.terrainFeatures.Pairs)
            {
                if (pair.Value is FruitTree ft && !ft.stump.Value && ft.growthStage.Value >= FruitTree.treeStage && ft.fruit.Count > 0)
                {
                    fruitTreesReady.Add(new Point((int)pair.Key.X, (int)pair.Key.Y));
                    readyFruits += ft.fruit.Count;
                    continue;
                }
                if (pair.Value is not HoeDirt hd)
                    continue;
                var p = new Point((int)pair.Key.X, (int)pair.Key.Y);
                if (hd.crop == null)
                {
                    if (!loc.Objects.ContainsKey(pair.Key))
                        emptyDirt.Add(p);
                    continue;
                }
                if (hd.crop.dead.Value)
                {
                    dead.Add(p);
                    continue;
                }
                if (IsGingerCrop(hd.crop))
                {
                    wildGinger.Add(p);
                    continue;
                }
                string name = CropDisplayName(hd.crop);
                bool isReady = hd.readyForHarvest();
                bool isWatered = hd.isWatered();
                bool needsWater = !isReady && NeedsWater(hd);
                int left = isReady ? 0 : DaysLeft(hd.crop);
                cropInfos.Add(new CropTileInfo(p, name, left, isReady, needsWater, isWatered));
                if (isReady)
                    ready.Add(p);
                else if (needsWater)
                    needWater.Add(p);
            }

            foreach (var pair in loc.Objects.Pairs)
            {
                if (pair.Value is not StardewValley.Objects.IndoorPot pot)
                    continue;
                var p = new Point((int)pair.Key.X, (int)pair.Key.Y);
                if (pot.bush.Value is { size.Value: Bush.greenTeaBush } potBush)
                {
                    bool isReady = potBush.readyForHarvest();
                    potTeaBushes.Add((p, potBush.getAge(), isReady));
                    if (isReady)
                        ready.Add(p);
                    continue;
                }
                if (pot.heldObject.Value != null)
                {
                    string heldName = Util.ItemDisplayName(pot.heldObject.Value) + "(花盆)";
                    cropInfos.Add(new CropTileInfo(p, heldName, 0, true, false, pot.hoeDirt.Value?.isWatered() ?? false));
                    ready.Add(p);
                    continue;
                }
                if (pot.hoeDirt.Value is { crop: not null } potDirt)
                {
                    if (potDirt.crop.dead.Value)
                    {
                        dead.Add(p);
                        continue;
                    }
                    string name = CropDisplayName(potDirt.crop) + "(花盆)";
                    bool isReady = potDirt.readyForHarvest();
                    bool isWatered = potDirt.isWatered();
                    bool needsWater = !isReady && NeedsWater(potDirt);
                    int left = isReady ? 0 : DaysLeft(potDirt.crop);
                    cropInfos.Add(new CropTileInfo(p, name, left, isReady, needsWater, isWatered));
                    if (isReady)
                        ready.Add(p);
                    else if (needsWater)
                        needWater.Add(p);
                }
            }

            int total = cropInfos.Count + dead.Count + potTeaBushes.Count + groundTeaBushes.Count + wildGinger.Count;
            if (total == 0 && emptyDirt.Count == 0 && fruitTreesReady.Count == 0)
            {
                sb.AppendLine("无");
                return;
            }
            Func<List<Point>, string> near = l => Util.Coords(l.OrderBy(p => Util.Manhattan(p, pt)), 30);
            if (FormatWildGingerLine(wildGinger, pt) is string gingerLine)
                sb.AppendLine(gingerLine);
            if (ready.Count > 0)
                sb.AppendLine($"可收获 {ready.Count} 株：{near(ready)}");
            if (fruitTreesReady.Count > 0)
                sb.AppendLine($"果树可收获 {fruitTreesReady.Count} 棵（共 {readyFruits} 个果子，harvest_crops 会一起收）：{near(fruitTreesReady)}");
            if (needWater.Count > 0)
                sb.AppendLine($"需要浇水 {needWater.Count} 株：{near(needWater)}");
            foreach (string line in FormatCropGroups(cropInfos, pt, compact))
                sb.AppendLine(line);
            if (FormatTeaBushes("茶树", groundTeaBushes, pt) is string groundTeaLine)
                sb.AppendLine(groundTeaLine);
            if (FormatIndoorPotTeaBushes(potTeaBushes, pt) is string teaLine)
                sb.AppendLine(teaLine);
            if (dead.Count > 0)
                sb.AppendLine($"枯死作物 {dead.Count} 株（可用镰刀清除）：{near(dead)}");
            if (emptyDirt.Count > 0)
                sb.AppendLine($"空耕地 {emptyDirt.Count} 格（可播种）：{near(emptyDirt)}");
        }

        /// <summary>农场地图类型（Farm.*_layout；7 是 1.6 的草原农场或模组自定义农场；标准农场槽位若被 SVE 农场替换则如实标注）。</summary>
        public static string FarmTypeName()
        {
            if (Game1.whichFarm == Farm.default_layout && ModSupport.SveStandardFarmOverrideName() is string sveFarm)
                return sveFarm;
            return Game1.whichFarm switch
            {
                Farm.default_layout => "标准农场",
                Farm.riverlands_layout => "河边农场（水多地少）",
                Farm.forest_layout => "森林农场（有大树桩和采集品）",
                Farm.mountains_layout => "山顶农场（有矿石）",
                Farm.combat_layout => "荒野农场（晚上有怪）",
                Farm.fourCorners_layout => "四角农场",
                Farm.beach_layout => "海滩农场（沙地上洒水器不起作用）",
                _ => FormatModFarmType(Game1.GetFarmTypeID()),
            };
        }

        internal static string FormatModFarmType(string farmTypeId)
        {
            if (string.IsNullOrWhiteSpace(farmTypeId))
                return "自定义农场";
            if (farmTypeId.Equals("MeadowlandsFarm", StringComparison.OrdinalIgnoreCase))
                return "草原农场（开局有鸡舍和两只鸡）";
            if (farmTypeId.Contains("FrontierFarm", StringComparison.OrdinalIgnoreCase))
                return $"边境农场（{farmTypeId}，SVE 农场）";
            if (farmTypeId.Contains("GrandpasFarm", StringComparison.OrdinalIgnoreCase))
                return $"爷爷的农场（{farmTypeId}，SVE 农场）";
            if (farmTypeId.Contains("ImmersiveFarm2", StringComparison.OrdinalIgnoreCase))
                return $"沉浸式农场2重制版（{farmTypeId}，SVE 超大农场）";
            return farmTypeId;
        }

        public static string ClumpName(ResourceClump rc) => rc is GiantCrop ? "巨型作物（用斧头）" : rc.parentSheetIndex.Value switch
        {
            600 => "大树桩（需要铜斧）",
            602 => "大原木（需要钢斧）",
            622 => "陨石（需要金镐）",
            672 => "大石头（需要钢镐）",
            752 or 754 or 756 or 758 => "矿石巨石（需要镐子）",
            // 44/46 是绿雨长的大草丛（ResourceClump.IsGreenRainBush），任何工具都砍得动，第二天自己消失
            44 or 46 => "绿雨大草丛（镰刀或任何工具挥几下就清掉）",
            _ => "大型障碍物"
        };

        /// <summary>农场上还剩多少杂草、石头、树枝（游戏每天还会在农场上新长杂草和小石头）。少于 15 处不提。</summary>
        private static string FarmClutterHint(GameLocation farm)
        {
            int weeds = 0, stones = 0, twigs = 0;
            foreach (var key in farm.Objects.Keys)
            {
                switch (ClassifyFeature(farm, key).ch)
                {
                    case 'w': weeds++; break;
                    case 'o': stones++; break;
                    case '/': twigs++; break;
                }
            }
            if (weeds + stones + twigs < 15)
                return null;
            return $"农场杂物：杂草 {weeds}、小石头 {stones}、树枝 {twigs}（游戏每天还会新长杂草）。挡路也占地方；"
                + "有空闲体力就用 clear_area all=true 清（每次从离你最近的开始清 60 处，可以多调用几次），清出来的木头、石头、纤维都有用";
        }

        /// <summary>单个格子的分类：地图字符、名称、建议做法。</summary>
        public static (char ch, string name, string hint) ClassifyFeature(GameLocation loc, Vector2 v)
        {
            if (loc.Objects.TryGetValue(v, out SObject o))
            {
                if (o.IsBreakableStone())
                    return ('o', o.DisplayName, "镐子");
                if (o.IsWeeds())
                    return ('w', o.DisplayName, "镰刀");
                if (o.IsTwig())
                    return ('/', o.DisplayName, "斧头");
                if (o.QualifiedItemId == "(O)590" || o.QualifiedItemId == "(O)SeedSpot")
                    return ('?', o.DisplayName, "锄头");
                if (o.IsSpawnedObject || o.isForage())
                    return ('*', o.DisplayName, "forage 一次采完，或 interact 捡这一个");
                if (o is CrabPot pot)
                {
                    if (pot.readyForHarvest.Value && pot.heldObject.Value != null)
                        return ('&', $"蟹笼（有收获：{pot.heldObject.Value.DisplayName}）", "check_crab_pots");
                    if (pot.NeedsBait(Game1.player) && pot.bait.Value == null)
                        return ('X', "蟹笼（没放鱼饵）", "check_crab_pots");
                    return ('X', "蟹笼（等待中）", "");
                }
                if (o is StardewValley.Objects.IndoorPot gardenPot)
                {
                    var potBush = gardenPot.bush.Value;
                    var potDirt = gardenPot.hoeDirt.Value;
                    var potCrop = potDirt?.crop;
                    return ClassifyIndoorPot(
                        bushSize: potBush?.size.Value,
                        bushAge: potBush?.getAge() ?? 0,
                        bushReady: potBush?.readyForHarvest() ?? false,
                        heldObjectName: gardenPot.heldObject.Value != null ? Util.ItemDisplayName(gardenPot.heldObject.Value) : null,
                        hasCrop: potCrop != null,
                        cropName: potCrop != null ? CropDisplayName(potCrop) : null,
                        cropDead: potCrop?.dead.Value ?? false,
                        cropReady: potCrop != null && potDirt.readyForHarvest(),
                        cropNeedsWater: potCrop != null && NeedsWater(potDirt),
                        dirtWatered: potDirt?.isWatered() ?? false);
                }
                if (o.readyForHarvest.Value && o.heldObject.Value != null)
                {
                    var (mCh, mName, mHint) = FormatMachineNearbyFeature(o.DisplayName, readyForHarvest: true, heldName: o.heldObject.Value.DisplayName, minutesUntilReady: 0, isEmptyMachine: false);
                    return (mCh, mName, mHint);
                }
                if (o is Chest { giftbox.Value: true } gift)
                {
                    string items = string.Join("、", gift.Items.Where(i => i != null).Select(i => $"{Util.ItemDisplayName(i)}x{i.Stack}"));
                    bool starter = gift.giftboxIsStarterGift.Value;
                    bool isOtherStarter = starter && loc is FarmHouse fh && !fh.IsOwnedByCurrentPlayer;
                    string ownerName = loc is FarmHouse fh2 ? (fh2.owner?.Name ?? "其他玩家") : null;
                    string myHome = Utility.getHomeOfFarmer(Game1.player)?.NameOrUniqueName ?? "FarmHouse";
                    var (gName, gHint) = FormatGiftboxFeature(starter, !isOtherStarter, ownerName, myHome, items);
                    return ('*', gName, gHint);
                }
                if (o is Chest)
                    return ('X', o.DisplayName, "箱子");
                if (o is StardewValley.Objects.ItemPedestal ped)
                {
                    string held = ped.heldObject.Value != null ? ped.heldObject.Value.DisplayName : "空";
                    return ('X', $"{o.DisplayName}（放着：{held}）", ped.locked.Value ? "已锁定" : "interact 传 item 放宝石，或用 gem_shrine");
                }
                if (o.QualifiedItemId == "(O)464")
                {
                    int pitch = GameActions.ParseFlutePitch(o);
                    return ('X', $"{o.DisplayName}（音高 {pitch}，第 {pitch / 100} 档）", "interact 调音（可传 times=N 连调 N 下）");
                }
                if (o.QualifiedItemId == "(O)463")
                {
                    int sound = GameActions.ParseDrumSound(o);
                    return ('X', $"{o.DisplayName}（音色 {sound}）", "interact 调音（可传 times=N 连调 N 下）");
                }
                if (o.heldObject.Value != null && o.MinutesUntilReady > 0)
                {
                    var (mCh, mName, mHint) = FormatMachineNearbyFeature(o.DisplayName, readyForHarvest: false, heldName: o.heldObject.Value.DisplayName, minutesUntilReady: o.MinutesUntilReady, isEmptyMachine: false);
                    return (mCh, mName, mHint);
                }
                if (o.heldObject.Value == null && o.bigCraftable.Value && o.GetMachineData() != null)
                {
                    var (mCh, mName, mHint) = FormatMachineNearbyFeature(o.DisplayName, readyForHarvest: false, heldName: null, minutesUntilReady: 0, isEmptyMachine: true);
                    return (mCh, mName, mHint);
                }
                return ('X', Util.ItemDisplayName(o), o.bigCraftable.Value ? "机器/设备" : "");
            }

            if (loc.terrainFeatures.TryGetValue(v, out var tf))
            {
                switch (tf)
                {
                    case HoeDirt hd:
                        return ClassifyHoeDirt(
                            hasCrop: hd.crop != null,
                            isWatered: hd.isWatered(),
                            cropName: hd.crop != null ? CropDisplayName(hd.crop) : null,
                            isDead: hd.crop != null && hd.crop.dead.Value,
                            isGinger: IsGingerCrop(hd.crop),
                            isReadyForHarvest: hd.crop != null && hd.readyForHarvest(),
                            needsWater: hd.crop != null && NeedsWater(hd));
                    case Tree tree:
                        if (IsTreeDestroyed(tree.destroy.Value, tree.health.Value))
                            return ('\0', null, null);
                        if (tree.stump.Value)
                            return ('S', "树桩", "斧头");
                        if (tree.growthStage.Value >= 5)
                        {
                            bool tapped = tree.tapped.Value;
                            return ('T', WildTreeName(tree) + (tapped ? "（已挂采集器）" : ""),
                                tapped ? "斧头（砍掉会把采集器弄掉；采集器上的树液用 interact 收）" : "斧头（大树要砍很多下）；橡树、枫树、松树等能挂树液采集器");
                        }
                        return ('t', WildTreeName(tree) + "小树苗", "斧头/镰刀");
                    case FruitTree ft:
                        if (IsTreeDestroyed(ft.destroy, ft.health.Value))
                            return ('\0', null, null);
                        string fruitName = "";
                        try
                        {
                            // GetDisplayName 取不到数据时返回错误物品名，DisplayName 本身也可能带“树”字：改取第一个产出的果实的显示名再拼“树”
                            string fruitId = ft.GetData()?.Fruit?.FirstOrDefault()?.ItemId;
                            if (!string.IsNullOrEmpty(fruitId) && ItemRegistry.GetData(fruitId) is { } fd)
                                fruitName = fd.DisplayName;
                        }
                        catch { }
                        int fruitCount = ft.stump.Value ? 0 : ft.fruit.Count;
                        return ('F', FormatFruitTreeLabel(fruitName, fruitCount), fruitCount > 0 ? "harvest_crops 可收获" : "");
                    case Grass:
                        return ('"', "草", "镰刀");
                    case Flooring:
                        return ('_', "地板", "");
                }
            }
            return ('\0', null, null);
        }

        /// <summary>纯逻辑：花盆（IndoorPot）在附近物体与文字地图里的符号和名称（含茶苗 bush、采集物 heldObject、普通作物 hoeDirt）。</summary>
        internal static (char ch, string name, string hint) ClassifyIndoorPot(
            int? bushSize, int bushAge, bool bushReady, string heldObjectName,
            bool hasCrop, string cropName, bool cropDead, bool cropReady, bool cropNeedsWater, bool dirtWatered)
        {
            if (bushSize.HasValue)
            {
                if (bushSize.Value == Bush.greenTeaBush)
                {
                    if (bushReady)
                        return ('!', "花盆：茶树(可收获)", "interact");
                    if (bushAge < Bush.daysToMatureGreenTeaBush)
                        return ('c', "花盆：茶树(成长中)", "");
                    return ('c', "花盆：茶树(已成熟)", "");
                }
                return ('c', "花盆：灌木", "");
            }
            if (!string.IsNullOrEmpty(heldObjectName))
                return ('!', $"花盆：{heldObjectName}(可收获)", "interact");
            if (hasCrop)
            {
                string label = string.IsNullOrEmpty(cropName) ? "作物" : cropName;
                if (cropDead)
                    return ('d', $"花盆：枯死的{label}", "镰刀");
                if (cropReady)
                    return ('!', $"花盆：{label}(可收获)", "interact");
                if (cropNeedsWater)
                    return ('v', $"花盆：{label}(需浇水)", "水壶");
                return ('c', $"花盆：{label}", "");
            }
            return ('X', dirtWatered ? "花盆(空，湿)" : "花盆(空)", "");
        }

        internal const string ProcessingMachineHint = "剩余时间用 list_machines 看";

        /// <summary>附近物体里机器按“机器名+状态/产物”合组（可收 / 加工中 / 空着），不按剩余分钟拆组，避免多台机器占满 40 组上限。纯函数便于单测。</summary>
        internal static (char ch, string name, string hint) FormatMachineNearbyFeature(
            string machineName, bool readyForHarvest, string heldName, int minutesUntilReady, bool isEmptyMachine)
        {
            if (readyForHarvest && !string.IsNullOrEmpty(heldName))
                return ('&', $"{machineName}（可收：{heldName}）", "collect_machines 批量收，或 interact 收这台");
            if (!string.IsNullOrEmpty(heldName) && minutesUntilReady > 0)
                return ('X', $"{machineName}（加工中：{heldName}）", ProcessingMachineHint);
            if (isEmptyMachine)
                return ('X', $"{machineName}（空着，可以放料：interact 传 item=原料名把原料放进去，收成品直接 interact）", "机器/设备");
            return ('X', machineName, "机器/设备");
        }

        /// <summary>格式化附近物体分组列表：加工中机器的“剩余时间用 list_machines 看”不在每组重复，整段末尾只写一次。纯函数便于单测。</summary>
        internal static string FormatNearbyGroupLines(IEnumerable<(string key, string hint, string coords)> entries)
        {
            var sb = new StringBuilder();
            bool hasProcessingMachine = false;
            foreach (var (key, hint, coords) in entries)
            {
                if (hint == ProcessingMachineHint)
                {
                    hasProcessingMachine = true;
                    sb.AppendLine($"- {key}：{coords}");
                }
                else
                {
                    string h = !string.IsNullOrEmpty(hint) ? $" [{hint}]" : "";
                    sb.AppendLine($"- {key}{h}：{coords}");
                }
            }
            if (hasProcessingMachine)
                sb.AppendLine($"（加工中机器的{ProcessingMachineHint}）");
            return sb.ToString().TrimEnd();
        }

        /// <summary>树桩在树干还在倒下动画期间被砍掉时，游戏把 health 设为 -100f 并留到倒下结束才从 terrainFeatures 移除（Tree.cs:750,1081,1518；FruitTree.cs:256,822）。</summary>
        internal static bool IsTreeDestroyed(bool destroy, float health) => destroy || health <= -99f;

        /// <summary>野树品种名。游戏数据（Data/WildTrees）里没有显示名，按 Tree.cs 里的类型编号对：1 橡树 2 枫树 3 松树 6/9 棕榈 7 蘑菇树 8 桃花心木 10/11/12 绿雨树 13 神秘树；冬天的 4/5 游戏本身会当成 1/2。</summary>
        internal static string WildTreeName(Tree tree)
        {
            return tree.treeType.Value switch
            {
                "1" or "4" => "橡树",
                "2" or "5" => "枫树",
                "3" => "松树",
                "6" or "9" => "棕榈树",
                "7" => "蘑菇树",
                "8" => "桃花心木树",
                "10" or "11" or "12" => "绿雨树",
                "13" => "神秘树",
                _ => "树"
            };
        }

        private void AppendNearby(StringBuilder sb, GameLocation loc, Point pt)
        {
            int r = config.ScanRadius;
            var groups = new Dictionary<string, List<Point>>();
            var hints = new Dictionary<string, string>();

            void Add(string name, string hint, Point p)
            {
                if (!groups.TryGetValue(name, out var l))
                    groups[name] = l = new List<Point>();
                l.Add(p);
                if (!string.IsNullOrEmpty(hint))
                    hints[name] = hint;
            }

            foreach (var pair in loc.Objects.Pairs)
            {
                var p = new Point((int)pair.Key.X, (int)pair.Key.Y);
                if (Util.Manhattan(p, pt) > r * 2 || Math.Abs(p.X - pt.X) > r || Math.Abs(p.Y - pt.Y) > r)
                    continue;
                var (_, name, hint) = ClassifyFeature(loc, pair.Key);
                if (name != null)
                    Add(name, hint, p);
            }
            foreach (var pair in loc.terrainFeatures.Pairs)
            {
                var p = new Point((int)pair.Key.X, (int)pair.Key.Y);
                if (Math.Abs(p.X - pt.X) > r || Math.Abs(p.Y - pt.Y) > r)
                    continue;
                if (pair.Value is Flooring || pair.Value is Grass)
                    continue; // 草和地板太多，只在地图上显示
                if (pair.Value is HoeDirt nhd && !IsGingerCrop(nhd.crop))
                    continue; // 普通作物在“作物”段单独列出；野生姜需用锄头挖，也列在附近物体里
                var (_, name, hint) = ClassifyFeature(loc, pair.Key);
                if (name != null)
                    Add(name, hint, p);
            }
            // 大型障碍物（大树桩、大原木、大石头、陨石等）整张图列出，不按 ScanRadius 截断：
            // 比如秘密森林 60x32，入口 (58,15) 半径 16 格内只有 (46,6) 一个大树桩，砍完站在旁边其余 5 个依然超出 16 格。
            foreach (var rc in loc.resourceClumps)
            {
                var p = new Point((int)rc.Tile.X, (int)rc.Tile.Y);
                Add(ClumpName(rc) + $"（{rc.width.Value}x{rc.height.Value}，坐标是左上角）", "", p);
            }
            // 秘密森林老大师卡诺利雕像：没有 Action 属性（Woods.checkAction 按 Buildings 层图块 1140/1141 判定），
            // 且入口 (58,15) 距雕像 (8,7) 超过 ScanRadius，整张图列出，避免进森林找不到雕像。
            if (loc is Woods nearbyWoods)
            {
                var statueTiles = FindWoodsStatueTiles(nearbyWoods);
                if (statueTiles.Count > 0)
                {
                    bool found = Game1.player != null && nearbyWoods.localPlayerHasFoundStardrop();
                    string hint = found ? "已领过星之果实"
                        : nearbyWoods.hasUnlockedStatue.Value ? "interact 领取星之果实"
                        : "interact item=\"宝石甜莓\" 献给雕像";
                    foreach (var sp in statueTiles)
                        Add("老大师卡诺利雕像（换星之果实）", hint, sp);
                }
            }
            // 已读但尚未挖掘的秘密纸条/日记残页藏宝点：全图列出（不受 ScanRadius 截断），避免进图找不到挖掘坐标
            if (Game1.player != null && !string.IsNullOrEmpty(loc.Name))
            {
                foreach (var spot in SecretNoteDigSpots)
                {
                    if (spot.LocationName.Equals(loc.Name, StringComparison.OrdinalIgnoreCase)
                        && Game1.player.secretNotesSeen.Contains(spot.NoteId)
                        && !Game1.player.hasOrWillReceiveMail(spot.DoneMail))
                        Add($"纸条藏宝点[{spot.NoteName}：{spot.Reward}]", "use_tool tool=hoe 挖掘", spot.Tile);
                }
            }
            // 旅行货车（猪车）在 Forest 时已在“位置”段给出柜台坐标、收摊时间与 open_shop/interact，这里不再重复列出。
            foreach (var b in loc.buildings)
            {
                var p = new Point(b.tileX.Value, b.tileY.Value);
                string name = b is ShippingBin ? "出货箱（站在旁边用 ship_items 出货）"
                    : b is PetBowl bowl ? (bowl.watered.Value ? "宠物水碗（今天有水）" : "宠物水碗（没水：water_crops 会顺便加满，或 use_tool 水壶对着它）")
                    : $"建筑 {b.buildingType.Value}（{b.tilesWide.Value}x{b.tilesHigh.Value}，坐标是左上角）";
                Add(name, "", p);
            }
            foreach (var f in loc.furniture)
            {
                var p = new Point((int)f.TileLocation.X, (int)f.TileLocation.Y);
                if (Math.Abs(p.X - pt.X) > r || Math.Abs(p.Y - pt.Y) > r)
                    continue;
                string fHint = f is TV ? "interact 看电视" : (f.GetSeatCapacity() > 0 ? "interact 可坐" : "");
                Add("家具 " + f.DisplayName, fHint, p);
            }
            // 地图自带座位（酒吧里的椅子/吧台凳、镇上长椅、社区中心椅子等，在 loc.mapSeats 里而非 loc.furniture）
            foreach (var seat in loc.mapSeats)
            {
                if (seat == null)
                    continue;
                var p = new Point((int)seat.tilePosition.X, (int)seat.tilePosition.Y);
                if (Math.Abs(p.X - pt.X) > r || Math.Abs(p.Y - pt.Y) > r)
                    continue;
                Add("座位 " + MapSeatLabel(seat.seatType.Value), "interact 可坐", p);
            }
            var debrisItems = loc.debris
                .Where(d => d.item != null || d.itemId.Value != null)
                .Select(d => (name: GameActions.DebrisName(d), tile: GameActions.DebrisTile(d), canAccept: GameActions.CanAccept(d)))
                .ToList();
            if (FormatDebrisLine(debrisItems, pt) is string debrisLine)
                sb.AppendLine(debrisLine);

            // 可交互的地图格（商店柜台、告示板、邮箱等）
            for (int x = pt.X - r; x <= pt.X + r; x++)
            {
                for (int y = pt.Y - r; y <= pt.Y + r; y++)
                {
                    if (!loc.isTileOnMap(x, y))
                        continue;
                    if (NightMarketTile(loc, x, y) is { } stall)
                    {
                        Add($"夜市[{stall}]", "interact", new Point(x, y));
                        continue;
                    }
                    string action = loc.doesTileHaveProperty(x, y, "Action", "Buildings");
                    if (string.IsNullOrEmpty(action))
                        continue;
                    string kind = action.Split(' ')[0];
                    if (kind is "Warp" or "LockedDoorWarp" or "Door" or "WarpCommunityCenter")
                        continue;
                    if (loc is Forest obsForest && GameActions.ShouldIgnoreFixRaccoonStumpAction(action, GameActions.IsRaccoonStumpFixed(obsForest)))
                        continue;
                    Add($"可交互地图格[{kind}]", "interact", new Point(x, y));
                }
            }

            if (groups.Count == 0)
            {
                sb.AppendLine("无");
                return;
            }
            var ordered = groups.OrderBy(g => g.Value.Min(p => Util.Manhattan(p, pt))).Take(40)
                .Select(g => (
                    key: g.Key,
                    hint: hints.TryGetValue(g.Key, out var h) ? h : "",
                    coords: Util.Coords(g.Value.OrderBy(p => Util.Manhattan(p, pt)), 12)));
            sb.AppendLine(FormatNearbyGroupLines(ordered));
        }

        /// <summary>纯逻辑：格式化当前地图上的掉落物摘要，带名称与坐标（按距离排序，最多列 maxShown 堆），背包放不下时附提醒。</summary>
        internal static string FormatDebrisLine(
            IReadOnlyList<(string name, Point tile, bool canAccept)> items,
            Point playerTile,
            int maxShown = 6)
        {
            if (items == null || items.Count == 0)
                return null;
            int limit = Math.Max(1, maxShown);
            var ordered = items.OrderBy(d => Util.Manhattan(d.tile, playerTile)).ToList();
            var shown = ordered.Take(limit).Select(d => $"{d.name}({d.tile.X},{d.tile.Y})");
            string list = string.Join("、", shown) + (ordered.Count > limit ? $"…等共 {ordered.Count} 堆" : "");
            var stuck = ordered.Where(d => !d.canAccept).Select(d => d.name).Distinct().ToList();
            return $"地上有 {ordered.Count} 堆掉落物（走近会自动捡起）：{list}"
                + (stuck.Count > 0 ? $"；背包满了，其中 {string.Join("、", stuck.Take(5))} 捡不起来，先腾位置" : "");
        }

        private void AppendMap(StringBuilder sb, GameLocation loc, Point pt)
        {
            int rx = config.MapRadiusX, ry = config.MapRadiusY;
            var overlay = new Dictionary<Point, char>();

            foreach (var b in loc.buildings)
            {
                char c = b is ShippingBin ? '$' : 'B';
                for (int x = 0; x < b.tilesWide.Value; x++)
                    for (int y = 0; y < b.tilesHigh.Value; y++)
                        overlay[new Point(b.tileX.Value + x, b.tileY.Value + y)] = c;
            }
            foreach (var rc in loc.resourceClumps)
                for (int x = 0; x < rc.width.Value; x++)
                    for (int y = 0; y < rc.height.Value; y++)
                        overlay[new Point((int)rc.Tile.X + x, (int)rc.Tile.Y + y)] = 'R';
            foreach (var ltf in loc.largeTerrainFeatures)
            {
                var bb = ltf.getBoundingBox();
                for (int x = bb.Left / 64; x <= (bb.Right - 1) / 64; x++)
                    for (int y = bb.Top / 64; y <= (bb.Bottom - 1) / 64; y++)
                        overlay[new Point(x, y)] = 'b';
            }
            foreach (var f in loc.furniture)
            {
                var bb = f.GetBoundingBox();
                if (f.isPassable())
                    continue;
                for (int x = bb.Left / 64; x <= (bb.Right - 1) / 64; x++)
                    for (int y = bb.Top / 64; y <= (bb.Bottom - 1) / 64; y++)
                        overlay[new Point(x, y)] = 'f';
            }
            foreach (var seat in loc.mapSeats)
            {
                if (seat == null)
                    continue;
                var bb = seat.GetSeatBounds();
                for (int x = bb.Left; x < bb.Right; x++)
                    for (int y = bb.Top; y < bb.Bottom; y++)
                        overlay[new Point(x, y)] = 'f';
            }
            foreach (var e in Exits.Get(loc))
                overlay[e.Tile] = 'D';
            foreach (var w in loc.warps)
                overlay[new Point(w.X, w.Y)] = 'D';
            foreach (var a in loc.animals.Values)
                overlay[a.TilePoint] = 'a';
            foreach (var npc in loc.characters)
            {
                if (npc.IsInvisible)
                    continue;
                overlay[npc.TilePoint] = npc is Monster ? 'M' : (npc is Pet || npc is Horse) ? 'p' : 'N';
            }
            if (loc is Forest mapForest && (mapForest.travelingMerchantDay || mapForest.ShouldTravelingMerchantVisitToday()) && Game1.timeOfDay < 2000)
            {
                var cart = mapForest.GetTravelingMerchantCartTile();
                for (int cx = cart.X; cx <= cart.X + 6; cx++)
                    for (int cy = cart.Y; cy <= cart.Y + 1; cy++)
                        overlay[new Point(cx, cy)] = 'B';
                overlay[new Point(cart.X + 4, cart.Y + 1)] = 'N';
            }
            overlay[pt] = '@';

            for (int y = pt.Y - ry; y <= pt.Y + ry; y++)
            {
                var line = new StringBuilder();
                line.Append($"{y,4} ");
                for (int x = pt.X - rx; x <= pt.X + rx; x++)
                    line.Append(TileChar(loc, x, y, overlay));
                sb.AppendLine(line.ToString().TrimEnd());
            }
        }

        private static char TileChar(GameLocation loc, int x, int y, Dictionary<Point, char> overlay)
        {
            var p = new Point(x, y);
            if (overlay.TryGetValue(p, out char oc))
            {
                if (oc == 'D' || oc == '@' || oc == 'N' || oc == 'M' || oc == 'a' || oc == 'p')
                    return oc;
            }
            if (!loc.isTileOnMap(x, y))
                return ' ';
            if (MineTile(loc, x, y) is string mt)
                return mt.StartsWith("下楼梯") ? 'L' : mt.StartsWith("竖井") ? 'H' : mt.StartsWith("装煤") ? 'X' : 'D';
            var (ch, _, _) = ClassifyFeature(loc, new Vector2(x, y));
            if (ch != '\0')
                return ch;
            if (overlay.TryGetValue(p, out oc))
                return oc;
            if (loc.isWaterTile(x, y))
                return '~';
            return Pathfinder.IsPassable(loc, x, y) ? '.' : '#';
        }

        /// <summary>任务排序优先级：即将到期限时任务(0) &lt; 拖了很久的无期限任务(1) &lt; 普通任务(2)。纯函数便于单测。</summary>
        internal static int QuestSortBucket(bool urgentTimed, int overdueDays)
        {
            if (urgentTimed)
                return 0;
            if (overdueDays >= GameActions.QuestOverdueDays)
                return 1;
            return 2;
        }

        private void AppendQuests(StringBuilder sb, bool compact = false)
        {
            GameActions.RecordOpenQuests();
            var quests = Game1.player.questLog;
            var orders = Game1.player.team.specialOrders.Where(order => !order.IsHidden()).ToList();
            if (quests.Count == 0 && orders.Count == 0)
                return;
            sb.AppendLine();
            sb.AppendLine("## 任务");
            var ranked = quests.Select(q => (
                    q,
                    reminder: GameActions.QuestReminder(q),
                    overdueDays: GameActions.QuestOverdueElapsed(q)))
                .OrderBy(e => QuestSortBucket(e.reminder != null && e.q.IsTimedQuest() && e.q.GetDaysLeft() <= 1, e.overdueDays))
                .ThenByDescending(e => e.overdueDays)
                .ToList();
            bool hasOverdue = ranked.Any(e => e.overdueDays >= GameActions.QuestOverdueDays);
            bool omittedHowTo = false;
            foreach (var (q, reminder, overdueDays) in ranked.Take(8))
            {
                string obj = "";
                try
                {
                    obj = q.GetObjectiveDescriptions()?.FirstOrDefault() ?? "";
                }
                catch
                {
                    // 有些任务没有目标描述
                }
                // 布告栏每天刷新，沙漠节钓鱼挑战每天可接；其余按 Data/Quests 识别剧情或信件任务。
                bool? repeatable = q.dailyQuest.Value || q.id.Value == "98765" ? true
                    : q.id.Value is string id && DataLoader.Quests(Game1.content).ContainsKey(id) ? false : null;
                bool isTimed = !q.completed.Value && q.IsTimedQuest();
                int daysLeft = q.GetDaysLeft();
                string labels = GameActions.QuestLabels(isTimed, daysLeft, repeatable, overdueDays);
                bool includeHow = ShouldIncludeQuestHowTo(compact, isTimed, daysLeft, q.completed.Value);
                string rawHow = q.completed.Value ? null : GameActions.QuestHowTo(q);
                string how = includeHow ? rawHow : null;
                if (!includeHow && rawHow != null)
                    omittedHowTo = true;
                if (reminder != null)
                    sb.AppendLine($"- 【任务提醒：{reminder}】{q.GetName()}{labels}：{obj}" + (how != null ? $"。下一步：{how}" : (compact ? "（怎么做见 section=任务）" : "。下一步：先处理任务目标中能完成的一步")));
                else
                    sb.AppendLine($"- {q.GetName()}{labels}：{obj}{(q.completed.Value ? "（已完成）" : "")}{(how != null ? "。怎么做：" + how : "")}");
            }
            if (omittedHowTo)
                sb.AppendLine("（非即将到期任务的“怎么做”已省略，详情见 section=任务 或 full=true）");
            foreach (var order in orders)
            {
                string status = order.questState.Value switch
                {
                    SpecialOrderStatus.Complete => "（已完成）",
                    SpecialOrderStatus.Failed => "（已失败）",
                    _ => ""
                };
                string objPart = "";
                if (order.questState.Value == SpecialOrderStatus.InProgress)
                {
                    var parts = order.objectives
                        .Select(ob => (text: GameActions.FormatOrderObjective(order, ob), ob))
                        .Where(x => !string.IsNullOrEmpty(x.text))
                        .Select(x => $"{x.text}（{x.ob.GetCount()}/{x.ob.GetMaxCount()}）")
                        .ToList();
                    if (parts.Count > 0)
                        objPart = "：" + string.Join("；", parts);
                }
                bool urgent = order.questState.Value == SpecialOrderStatus.InProgress && order.IsTimedQuest() && order.GetDaysLeft() <= 1;
                string next = urgent ? "。快到期，先用 special_orders 查剩余目标和投递位置" : "";
                string specialHint = order.questState.Value == SpecialOrderStatus.InProgress
                    && GameActions.OrderSpecialGuideHint(order.questKey.Value, order.specialRule.Value) is string sHint
                    ? $"（{sHint}）" : "";
                sb.AppendLine($"- 特别订单 {order.GetName()}{GameActions.SpecialOrderLabels(order)}{status}{objPart}{specialHint}{next}");
            }
            if (hasOverdue)
                sb.AppendLine("有任务拖了很久：今天没急事的话，优先推进一步（缺材料就先查怎么拿，比如 get_guide）");
        }

        /// <summary>节日进行中的界面说明（统一放在“当前界面”段，避免与“基本状态”重复）。纯函数便于单测。</summary>
        internal static string FormatFestivalMenuLine(bool mainRunning, bool isMasterGame, string shopSummary, int? starTokens)
        {
            if (mainRunning)
                return "【节日主活动已经开始了】马上用 festival start 加入（会自动过对白、捡彩蛋或钓鱼），大家要一起看完，别 festival leave";
            string shopHint = !string.IsNullOrEmpty(shopSummary)
                ? $"；场内商店：{shopSummary}（open_shop 或 festival shop 打开，buy 购买）"
                : "";
            string tokenHint = starTokens.HasValue ? $"（当前星星币：{starTokens.Value}）" : "";
            return isMasterGame
                ? $"你正在节日里{tokenHint}：时间不走，普通工具不能用（对话框打开时先用 dialogue 说完）。用 festival greet 打招呼、open_shop 逛摊位、festival start 开始主活动、festival leave 离开{shopHint}"
                : $"你正在节日里{tokenHint}：时间不走，普通工具不能用（对话框打开时先用 dialogue 说完）。用 festival greet 打招呼、open_shop 逛摊位；主活动只有主机能开始，用 festival start 做好准备并等主机开始；festival leave 离开{shopHint}";
        }

        /// <summary>节日进行中的界面说明（区分 festival start 是否已经在执行，避免主活动进行中反复提示再次调用 festival start）。纯函数便于单测。</summary>
        internal static string FormatFestivalMenuLineWithRunning(bool mainRunning, bool isMasterGame, string shopSummary, int? starTokens, bool festivalActionRunning)
        {
            if (mainRunning && festivalActionRunning)
                return "【节日主活动进行中】festival start 正在自动参与（会自动过对白、捡彩蛋或钓鱼），请等待完成，不要重复调用 festival start 或 festival leave";
            return FormatFestivalMenuLine(mainRunning, isMasterGame, shopSummary, starTokens);
        }

        /// <summary>非节日剧情里的自由操控阶段（如海莉海边找手镯 haleyBeach / haleyBeach2）给 AI 的明确提示。纯函数便于单测。</summary>
        internal static string FormatEventControlMenuLine(string sequenceId, Point targetTile, bool skippable)
        {
            string skip = skippable ? "（也可以用 skip_event 跳过剧情）" : "";
            if (sequenceId == "haleyBeach")
                return $"【剧情自由互动中（海莉海边找手镯）】现在可以自由移动！海莉丢失的手镯在 ({targetTile.X},{targetTile.Y})，请用 interact(x={targetTile.X}, y={targetTile.Y}) 走过去捡起手镯，也可以先用 move_to 走动{skip}。";
            if (sequenceId == "haleyBeach2")
                return $"【剧情自由互动中（海莉海边找手镯）】已找到手镯！现在去找海莉（({targetTile.X},{targetTile.Y})），用 interact(x={targetTile.X}, y={targetTile.Y}) 或 interact(npc=\"海莉\") 把手镯还给她以继续剧情{skip}。";
            string targetHint = targetTile != Point.Zero
                ? $"目标位置在 ({targetTile.X},{targetTile.Y})，请用 interact(x={targetTile.X}, y={targetTile.Y}) 或 move_to 推进剧情"
                : "请用 move_to / interact 在当前场景中推进剧情";
            return $"【剧情自由互动中】当前剧情允许自由移动与互动，{targetHint}{skip}。";
        }

        public string DescribeMenu()
        {
            var sb = new StringBuilder();
            if (Game1.CurrentEvent is { isFestival: true } festEv)
            {
                bool mainRunning = GameActions.FestivalMainRunning(festEv);
                string shopSummary = null;
                int? starTokens = null;
                if (!mainRunning)
                {
                    var shops = GameActions.ShopsHere(Game1.currentLocation);
                    if (shops.Count > 0)
                        shopSummary = string.Join("、", shops.Select(s => s.Describe()));
                    if (festEv.isSpecificFestival("fall16"))
                        starTokens = Game1.player.festivalScore;
                }
                sb.AppendLine(FormatFestivalMenuLineWithRunning(mainRunning, Game1.IsMasterGame, shopSummary, starTokens, GameActions.IsFestivalActionRunning));
            }
            else if (Game1.eventUp && Game1.CurrentEvent is { } ev)
            {
                if (GameActions.IsInteractiveEventControl(Game1.eventUp, ev.isFestival, ev.playerControlSequence, ev.playerControlSequenceID, Game1.player?.CanMove == true))
                    sb.AppendLine(FormatEventControlMenuLine(ev.playerControlSequenceID, ev.playerControlTargetTile, ev.skippable));
                else
                    sb.AppendLine($"正在播放剧情/节日事件{(ev.skippable ? "（可以用 skip_event 跳过）" : "")}。剧情中出现对话时用 dialogue 推进。");
            }

            if (Game1.currentMinigame is StardewValley.Minigames.Darts darts)
                sb.AppendLine($"正在玩海盗湾投飞镖小游戏（剩余 {darts.points} 分，剩余 {darts.dartCount} 支飞镖，状态 {darts.currentGameState}）：用 darts_game 自动投完，或 close_menu 退出。");
            else if (Game1.currentMinigame != null)
                sb.AppendLine($"正在运行小游戏（{Game1.currentMinigame.minigameId() ?? Game1.currentMinigame.GetType().Name}）：用 close_menu 退出。");

            var menu = Game1.activeClickableMenu;
            if (menu == null)
            {
                if (sb.Length == 0)
                    sb.Append("无（可以自由行动）");
                return sb.ToString().TrimEnd();
            }

            switch (menu)
            {
                case DialogueBox db:
                    string speaker = db.characterDialogue?.speaker?.displayName;
                    sb.AppendLine($"对话框{(speaker != null ? $"（{speaker}）" : "")}：{db.getCurrentString()}");
                    if (db.isQuestion && db.responses != null)
                    {
                        sb.AppendLine("选项（用 dialogue 并传 choice 序号回答）：");
                        for (int i = 0; i < db.responses.Length; i++)
                            sb.AppendLine($"  {i}: {FormatDialogueOptionText(db.responses[i].responseText)}");
                    }
                    else
                        sb.AppendLine("（用 dialogue 不带参数继续/关闭对话）");
                    break;

                case ReadyCheckDialog ready:
                    sb.AppendLine(GameActions.ReadyCheckHint(ready));
                    break;

                case NamingMenu:
                    sb.AppendLine(GameActions.FormatNamingMenuPrompt(GameActions.IsChildBirthNaming()));
                    break;

                case GeodeMenu:
                    sb.AppendLine("铁匠砸晶球的界面。不用点这里，直接用 crack_geodes 砸，开出什么会告诉你；不砸就 close_menu。");
                    break;

                case ShopMenu shop:
                    string unit = GameActions.ShopCurrencyUnit(shop.currency);
                    string curName = GameActions.ShopCurrencyName(shop.currency);
                    int balance = ShopMenu.getPlayerCurrencyAmount(Game1.player, shop.currency);
                    sb.AppendLine($"商店界面（{shop.ShopId}）。你的{curName}：{balance}{unit}。用 buy 购买、sell 出售、close_menu 离开。商品：");
                    int i2 = 0;
                    foreach (var s in shop.forSale)
                    {
                        if (!shop.itemPriceAndStock.TryGetValue(s, out var info))
                            continue;
                        string stock = info.Stock == int.MaxValue ? "" : $" 库存{info.Stock}";
                        string trade = info.TradeItem != null ? $" +{info.TradeItemCount ?? 1}个{Util.ObjectName(info.TradeItem)}" : "";
                        string bookTag = s is SObject bookObj
                            ? GameActions.FormatShopBookTag(bookObj.Category, bookObj.ItemId, Game1.player.stats.Get(bookObj.ItemId) != 0)
                            : "";
                        sb.AppendLine($"  {i2}: {Util.ItemDisplayName(s)} {info.Price}{unit}{trade}{stock}{bookTag}");
                        if (++i2 >= 60)
                            break;
                    }
                    break;

                case LevelUpMenu lvl:
                    if (lvl.isProfessionChooser)
                    {
                        var left = reflection.GetField<List<string>>(lvl, "leftProfessionDescription", false)?.GetValue();
                        var right = reflection.GetField<List<string>>(lvl, "rightProfessionDescription", false)?.GetValue();
                        sb.AppendLine("升级了，需要选择职业（用 choose_profession，left 或 right；按你的玩法或玩家的要求选，攻略“职业”一节有各职业的作用）：");
                        sb.AppendLine("  left: " + (left != null ? string.Join(" ", left) : "?"));
                        sb.AppendLine("  right: " + (right != null ? string.Join(" ", right) : "?"));
                    }
                    else
                        sb.AppendLine("升级提示界面（会自动确认，也可以 close_menu）");
                    break;

                case SpecialOrdersBoard board:
                    sb.AppendLine($"{(board.boardType == "Qi" ? "齐先生的订单板" : "特别订单板")}的界面。别在这里点，用 close_menu 关掉，再用 special_orders{(board.boardType == "Qi" ? " board=qi" : "")} 查看订单内容、accept=left/right 接受。");
                    break;

                case QuestContainerMenu:
                    sb.AppendLine("特别订单投递箱的界面。别在这里点，用 close_menu 关掉，再用 special_order_dropbox 自动把要交的东西放进去。");
                    break;

                case PrizeTicketMenu:
                    sb.AppendLine("奖券机的界面。用 close_menu 关掉，再用 prize_machine 换奖品。");
                    break;

                case JunimoNoteMenu jn when jn.whichArea == CommunityCenter.AREA_Vault:
                    sb.AppendLine("社区中心金库（Vault）收集包界面（交钱的）。用 close_menu 关掉，再用 donate_bundles pay_vault=true 交钱并领奖励（可用 budget 限制最多花多少）。");
                    break;

                case JunimoNoteMenu:
                    sb.AppendLine("收集包/浣熊需求界面。用 close_menu 关掉：社区中心用 bundle_info / donate_bundles（金库交钱传 pay_vault=true），森林浣熊大树桩用 raccoon。");
                    break;

                case ShippingMenu:
                    sb.AppendLine("每日出货结算界面（会自动确认；如果没有，用 menu_click 点 OK 按钮）");
                    break;

                case ItemGrabMenu grab when grab.source != ItemGrabMenu.source_chest && grab.context is not StardewValley.Objects.Chest
                                            && grab.ItemsToGrabMenu?.actualInventory.Any(i => i != null) == true:
                    string kind = grab.source == ItemGrabMenu.source_fishingChest ? "钓鱼宝箱" : "拿取物品的界面";
                    sb.AppendLine($"{kind}，里面有：{string.Join("、", grab.ItemsToGrabMenu.actualInventory.Where(i => i != null).Select(Util.ItemLabel))}。"
                        + $"用 close_menu 全部拿进背包（背包空位 {Game1.player.freeSpotsInInventory()} 个，放不下的会掉在脚边）");
                    break;

                case LetterViewerMenu letter:
                    var msg = reflection.GetField<List<string>>(letter, "mailMessage", false)?.GetValue();
                    string msgText = msg != null ? string.Join(" ", msg).Trim() : null;
                    if (string.IsNullOrWhiteSpace(msgText) && letter.secretNoteImage >= 0)
                        sb.AppendLine("信件：（图片线索纸条，无文字；若为藏宝图可在 get_state 的纸条藏宝点查看准确坐标）");
                    else
                        sb.AppendLine("信件：" + (msg != null ? string.Join(" ", msg) : "(无法读取)"));
                    string guildNoteRaw = null;
                    try { guildNoteRaw = Game1.content?.LoadString("Strings\\Locations:Mountain_AdventurersGuildNote"); } catch { }
                    if (FormatGuildDoorNoticeHint(
                        Game1.currentLocation is StardewValley.Locations.Mountain,
                        Game1.player?.mailReceived?.Contains("guildMember") == true,
                        Game1.player?.hasQuest("16") == true,
                        msgText,
                        guildNoteRaw) is string guildDoorHint)
                        sb.AppendLine(guildDoorHint);
                    var attached = letter.itemsToGrab.Where(c => c.item != null).Select(c => Util.ItemLabel(c.item)).ToList();
                    if (attached.Count > 0)
                        sb.AppendLine("附带物品：" + string.Join("、", attached));
                    if (letter.moneyIncluded > 0)
                        sb.AppendLine($"附带 {letter.moneyIncluded}g");
                    if (!string.IsNullOrEmpty(letter.learnedRecipe))
                        sb.AppendLine("学会了配方：" + letter.learnedRecipe);
                    sb.AppendLine("（读完用 close_menu 关闭，附带物品和任务会自动收下）");
                    break;

                default:
                    sb.AppendLine($"菜单：{menu.GetType().Name}。如果不需要，用 close_menu 关闭。可点击的元素（menu_click 传序号 index，或者传名字 name）：");
                    sb.AppendLine(ListComponents(menu));
                    break;
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// 清理对话选项里的软换行（原版 $y 选项在中文下会被逐字插入 \r\n），合并成单行易读文本；
        /// 英文词间换行补一个空格，中文/全角字符间换行直接拼回。纯函数，便于单测。
        /// </summary>
        internal static string FormatDialogueOptionText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";
            var sb = new StringBuilder(raw.Length);
            bool pendingNewline = false;
            bool pendingSpace = false;
            char lastNonWs = '\0';
            foreach (char ch in raw)
            {
                if (ch is '\r' or '\n')
                {
                    pendingNewline = true;
                    continue;
                }
                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = true;
                    continue;
                }
                if (sb.Length > 0)
                {
                    if (pendingNewline)
                    {
                        // 两侧都是 ASCII 可见字符时（英文单词断行）补空格；任一侧是中文/非 ASCII 则直接拼接
                        if (lastNonWs <= 0x7F && ch <= 0x7F)
                            sb.Append(' ');
                    }
                    else if (pendingSpace)
                    {
                        sb.Append(' ');
                    }
                }
                sb.Append(ch);
                lastNonWs = ch;
                pendingNewline = false;
                pendingSpace = false;
            }
            return sb.ToString();
        }

        /// <summary>
        /// 山区冒险家公会门口弹出的原版告示（Mountain.checkAction 图块 1136）只写“仅限货真价实的冒险者”，
        /// 联机时容易让未解锁农工误以为公会没开或与主机共享；补充说明该告示按个人算以及解锁条件（不绕过原版限制）。
        /// </summary>
        internal static string FormatGuildDoorNoticeHint(bool isMountain, bool isGuildMember, bool hasQuest16, string letterText, string guildNoteResource)
        {
            if (!isMountain || isGuildMember || hasQuest16 || string.IsNullOrWhiteSpace(letterText) || string.IsNullOrWhiteSpace(guildNoteResource))
                return null;
            static string Normalize(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c) && c != '^'));
            string normLetter = Normalize(letterText);
            string normResource = Normalize(guildNoteResource);
            if (normResource.Length == 0 || !normLetter.Contains(normResource, StringComparison.Ordinal))
                return null;
            return "提示：这是冒险家公会门口告示，进入资格按个人计算（联机时主机进过不会共享给农工）。本人下矿到达第 5 层后次日读马龙来信，完成“入门”击杀 10 只史莱姆即可获得进入资格（营业时间 14:00-02:00）。";
        }

        /// <summary>一个可点击元素给 AI 看的名字：name / label / 悬停提示。</summary>
        public static string ComponentLabel(ClickableComponent c) =>
            string.Join(" / ", new[] { c.name, c.label, (c as ClickableTextureComponent)?.hoverText }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());

        /// <summary>界面里可点击的元素，一行一个“序号: 名字”（最多 40 个）。</summary>
        public static string ListComponents(IClickableMenu menu)
        {
            var comps = MenuComponents(menu);
            var lines = new List<string>();
            for (int i = 0; i < comps.Count && i < 40; i++)
                lines.Add($"  {i}: {ComponentLabel(comps[i])}");
            return lines.Count == 0 ? "  （没有可点击的元素）" : string.Join("\n", lines);
        }

        public static List<ClickableComponent> MenuComponents(IClickableMenu menu)
        {
            try
            {
                if (menu.allClickableComponents == null)
                    menu.populateClickableComponentList();
            }
            catch
            {
                // 某些菜单不支持
            }
            return menu.allClickableComponents?.Where(c => c != null && c.visible).ToList() ?? new List<ClickableComponent>();
        }
    }
}
