using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 联机躺床歇体力 ─────────────────────────
        // 原版 Farmer.Update（Farmer.cs 约 7637 行）：isInBed && Game1.IsMultiplayer && Game1.shouldTimePass() 时
        // 每 500 毫秒体力 +1、生命 +1；单人没有这个回复。isInBed 由站的格子有没有 Back 层 "Bed" 属性决定（Farmer.cs 约 7553 行，
        // 床家具的整排床格都有，BedFurniture.DoesTileHaveProperty）。只有其中一格带 TouchAction "Sleep"，踩上去弹“要睡觉吗”，答“否”就只是躺着。

        /// <summary>这个钟点以后不再歇（快到凌晨 2 点，该 sleep 了）。</summary>
        internal const int RestLatestTime = 2500;
        /// <summary>联机调用 sleep 时，早于这个钟点且别人没睡、体力低时自动改为躺床回体力。</summary>
        internal const int SleepRestCutoffTime = 2200;
        /// <summary>自动由 sleep 转 rest 时的默认目标体力比例（80%）。</summary>
        internal const float SleepRestStaminaRatio = 0.8f;
        /// <summary>一次最多歇多少游戏分钟。</summary>
        internal const int MaxRestMinutes = 240;
        /// <summary>原版躺床回复间隔（毫秒）：每次体力、生命各 +1。</summary>
        internal const int RestRegenIntervalMs = 500;

        /// <summary>
        /// 联机时 AI 调 sleep，是不是该先改为躺床回体力（不直接睡觉）：
        /// 仅联机、未传 force、其他玩家还没睡、早于 22:00 且当前体力低于 80% 时返回 true；单机永远 false。
        /// </summary>
        internal static bool ShouldRestInsteadOfSleep(bool multiplayer, bool force, int timeOfDay,
            float stamina, int maxStamina, bool anyOtherPlayerInBed)
        {
            if (!multiplayer || force || anyOtherPlayerInBed)
                return false;
            if (timeOfDay >= SleepRestCutoffTime)
                return false;
            if (maxStamina <= 0 || stamina >= maxStamina * SleepRestStaminaRatio)
                return false;
            return true;
        }

        internal static int DefaultSleepRestTarget(int maxStamina)
            => Math.Max(1, (int)Math.Ceiling(maxStamina * SleepRestStaminaRatio));

        /// <summary>联机时是否有其他在线玩家已经躺床或进入睡觉确认。</summary>
        private static bool AnyOtherOnlineFarmerInBed()
        {
            if (!Context.IsMultiplayer)
                return false;
            try
            {
                if (Game1.getOnlineFarmers().Any(f => f != null && f != Player && f.isInBed.Value))
                    return true;
                int ready = Game1.netReady?.GetNumberReady("sleep") ?? 0;
                if (ready > (Player.isInBed.Value ? 1 : 0))
                    return true;
            }
            catch { }
            return false;
        }

        /// <summary>躺下前和起来时在聊天或 HUD 说一句。</summary>
        private static void AnnounceRest(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            if (!AiSay(text))
                Game1.addHUDMessage(new HUDMessage(text));
        }

        /// <summary>能不能歇；不能时返回原因（给 AI 看）。</summary>
        internal static string RestRefusal(bool multiplayer, int timeOfDay, float stamina, int maxStamina, int health, int maxHealth)
        {
            if (!multiplayer)
                return "单人躺床不回体力（原版只有联机时躺在床上才会慢慢回体力）。没体力就吃东西（eat），或者 sleep 结束这一天";
            if (timeOfDay >= RestLatestTime)
                return $"现在 {Util.TimeString(timeOfDay)}，快到凌晨 2 点了，别歇了，直接 sleep";
            if (stamina >= maxStamina && health >= maxHealth)
                return $"体力 {(int)stamina}/{maxStamina}、生命 {health}/{maxHealth} 都是满的，不用歇";
            return null;
        }

        /// <summary>
        /// 要歇多久。target：歇到多少体力（体力已满、只缺生命时就是满值，歇到生命满为止）；
        /// minutes：最多歇多少游戏分钟（不超过 MaxRestMinutes，也不过 RestLatestTime）；estimate：按原版回复速度估计要多少分钟。
        /// msPerGameMinute 是 Game1.realMilliSecondsPerGameMinute（原版 700，即每游戏分钟回 1.4 点）。
        /// </summary>
        internal static (int target, int minutes, int estimate) RestPlan(int? staminaArg, int? minutesArg, float stamina, int maxStamina,
            int health, int maxHealth, int timeOfDay, int msPerGameMinute)
        {
            int cur = (int)Math.Floor(stamina);
            bool healthOnly = stamina >= maxStamina;
            int target = healthOnly ? maxStamina : Math.Clamp(staminaArg ?? maxStamina, Math.Min(cur + 1, maxStamina), maxStamina);
            int missing = healthOnly ? Math.Max(0, maxHealth - health) : Math.Max(0, target - cur);
            int perMinuteMs = Math.Max(1, msPerGameMinute);
            int estimate = (int)Math.Ceiling(missing * (double)RestRegenIntervalMs / perMinuteMs);
            int minutes = minutesArg ?? estimate + 10;
            minutes = Math.Clamp(minutes, 10, MaxRestMinutes);
            int left = ToMinutes(RestLatestTime) - ToMinutes(timeOfDay);
            minutes = Math.Max(0, Math.Min(minutes, left));
            return (target, minutes, estimate);
        }

        /// <summary>歇完返回的文字：为什么起来、歇了多久、体力和生命从多少到多少、现在几点。</summary>
        internal static string RestResultText(string reason, int t0, int t1, float s0, float s1, int maxStamina, int h0, int h1, int maxHealth, bool stillInBed)
        {
            int minutes = Math.Max(0, ToMinutes(t1) - ToMinutes(t0));
            string len = minutes >= 60 ? $"{minutes / 60} 小时" + (minutes % 60 > 0 ? $" {minutes % 60} 分" : "") : $"{minutes} 分钟";
            return $"{reason}。在床上歇了 {len}（{Util.TimeString(t0)} → {Util.TimeString(t1)}），"
                + $"体力 {(int)s0} → {(int)s1}/{maxStamina}，生命 {h0} → {h1}/{maxHealth}，现在 {Util.TimeString(t1)}"
                + (stillInBed ? "。人还躺在床上（不会睡着，也不结束这一天），接着干活直接用别的工具" : "。已经起床");
        }

        /// <summary>get_state 里的一句提示：联机、体力低、还没到深夜时才有。</summary>
        internal static string RestHintText(bool multiplayer, float stamina, int maxStamina, int timeOfDay)
        {
            if (!multiplayer || timeOfDay >= RestLatestTime || stamina >= maxStamina * 0.3f)
                return null;
            return "体力低：联机时可以用 rest 回床上躺一会儿回体力（不结束这一天）";
        }

        internal static string RestHint() =>
            Context.IsWorldReady ? RestHintText(HasOtherOnlinePlayers(), Player.Stamina, Player.MaxStamina, Game1.timeOfDay) : null;

        public IEnumerable<object> Rest(int? staminaArg, int? minutesArg)
        {
            string refuse = RestRefusal(HasOtherOnlinePlayers(), Game1.timeOfDay, Player.Stamina, Player.MaxStamina, Player.health, Player.maxHealth);
            if (refuse != null)
            {
                yield return ActionResult.Fail(refuse);
                yield break;
            }
            if (Blocked(out string blocked))
            {
                yield return ActionResult.Fail(blocked);
                yield break;
            }
            AnnounceRest("我先去床上躺会儿回体力~");
            if (!Player.isInBed.Value)
            {
                var o = new Outcome();
                foreach (var s in WalkToRestBed(o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail("没能上床歇着：" + o.Message);
                    yield break;
                }
            }
            // 走回家花了时间，重新判断一次
            refuse = RestRefusal(HasOtherOnlinePlayers(), Game1.timeOfDay, Player.Stamina, Player.MaxStamina, Player.health, Player.maxHealth);
            if (refuse != null)
            {
                yield return ActionResult.Fail("已经躺到床上了，但" + refuse);
                yield break;
            }

            var plan = RestPlan(staminaArg, minutesArg, Player.Stamina, Player.MaxStamina, Player.health, Player.maxHealth,
                Game1.timeOfDay, Game1.realMilliSecondsPerGameMinute);
            bool healthOnly = Player.Stamina >= Player.MaxStamina;
            int t0 = Game1.timeOfDay, h0 = Player.health;
            float s0 = Player.Stamina;
            int endMin = ToMinutes(t0) + plan.minutes;
            uint day = Game1.stats.DaysPlayed;
            int lastTime = t0, lastStamina = (int)s0, stillTicks = 0;
            bool getUp = false;
            string reason = null;
            MainThread.Progress = $"在床上歇着，目标体力 {plan.target}，最多到 {Util.TimeString(FromMinutes(endMin))}";
            while (reason == null)
            {
                int now = Game1.timeOfDay;
                if (healthOnly ? Player.health >= Player.maxHealth : Player.Stamina >= plan.target)
                {
                    reason = healthOnly ? "生命回满了，起来了" : $"体力歇到 {plan.target} 了，起来了";
                    getUp = true;
                }
                else if (Game1.stats.DaysPlayed != day)
                    reason = "已经到第二天了";
                else if (now >= RestLatestTime)
                    reason = "快到凌晨 2 点了，现在就 sleep（人在床上，马上能睡）";
                else if (ToMinutes(now) >= endMin)
                {
                    reason = $"歇满 {plan.minutes} 分钟了，起来了";
                    getUp = true;
                }
                else if (ChatWantsAttention())
                    reason = "有人说话了，先停下听（还躺在床上，想接着歇就再 rest）";
                else if ((Game1.eventUp && Game1.CurrentEvent != null) || Game1.activeClickableMenu != null)
                    reason = "出现了剧情或界面，先处理它：\n" + observer.DescribeMenu();
                else if (!Player.isInBed.Value)
                    reason = "人不在床上了，没法接着歇";
                else
                {
                    // 联机暂停时时间不走、也不回体力：干等没用
                    if (now != lastTime || (int)Player.Stamina != lastStamina)
                    {
                        lastTime = now;
                        lastStamina = (int)Player.Stamina;
                        stillTicks = 0;
                    }
                    else if (++stillTicks >= 30 * 60)
                        reason = "游戏时间停住了（可能有人暂停了），躺着也不回体力";
                }
                if (reason == null)
                    yield return null;
            }
            if (getUp)
            {
                foreach (var s in GetOutOfBed())
                    yield return s;
                AnnounceRest("体力回得差不多了，起来接着干活！");
            }
            yield return ActionResult.Success(RestResultText(reason, t0, Game1.timeOfDay, s0, Player.Stamina, Player.MaxStamina,
                h0, Player.health, Player.maxHealth, Player.isInBed.Value));
        }

        /// <summary>走回睡觉的房子，躺到床格上；踩到床弹出“要睡觉吗”时答“否”，只躺着不睡。</summary>
        private IEnumerable<object> WalkToRestBed(Outcome o)
        {
            var house = ResolveSleepHome().house;
            if (house == null)
            {
                o.Fail("找不到自己的家");
                yield break;
            }
            if (Loc != house)
            {
                foreach (var s in TravelInner(house.NameOrUniqueName, o, exactName: true))
                    yield return s;
                if (!o.Ok || Loc != house)
                {
                    o.Fail("回不了家：" + o.Message);
                    yield break;
                }
            }
            for (int attempt = 0; attempt < 3; attempt++)
            {
                foreach (var s in DeclineSleepPrompt(house))
                    yield return s;
                if (Blocked(out string why))
                {
                    o.Fail(why);
                    yield break;
                }
                var path = FindAiBedPath(house, Player.TilePoint);
                if (path == null && house is FarmHouse fh)
                    path = Pathfinder.FindPath(house, Player.TilePoint, new[] { fh.GetPlayerBedSpot() });
                if (path == null)
                {
                    o.Fail("从屋里当前位置走不到床");
                    yield break;
                }
                var walk = new Outcome();
                if (path.Count > 1)
                    foreach (var s in WalkPath(path, walk))
                        yield return s;
                // 走到睡觉那格时游戏会弹“要睡觉吗”，WalkPath 会当成被界面打断：答“否”以后接着走
                foreach (var s in DeclineSleepPrompt(house))
                    yield return s;
                foreach (var s in WaitTicks(10))
                    yield return s;
                if (Loc == house && BedFurniture.IsBedHere(house, Player.TilePoint.X, Player.TilePoint.Y) && Player.isInBed.Value)
                {
                    o.Succeed();
                    yield break;
                }
                if (!walk.Ok && Game1.activeClickableMenu != null)
                {
                    o.Fail(walk.Message);
                    yield break;
                }
            }
            o.Fail("走到床边了但没躺上去");
        }

        /// <summary>原版踩床弹出的“要睡觉吗”选“否”：不睡，只躺着。</summary>
        private IEnumerable<object> DeclineSleepPrompt(GameLocation house)
        {
            if (Game1.activeClickableMenu is not DialogueBox { isQuestion: true } db || house.lastQuestionKey != "Sleep")
                yield break;
            int no = Array.FindIndex(db.responses, r => r.responseKey == "No");
            if (no < 0)
                no = db.responses.Length - 1;
            foreach (var s in Dialogue(no))
                if (s is not ActionResult)
                    yield return s;
        }

        /// <summary>从床上下来，站到旁边不是床的空格上。</summary>
        private IEnumerable<object> GetOutOfBed()
        {
            var loc = Loc;
            var me = Player.TilePoint;
            var goals = new List<Point>();
            for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                {
                    var p = new Point(me.X + dx, me.Y + dy);
                    if (p != me && loc.isTileOnMap(p.X, p.Y) && Pathfinder.IsPassable(loc, p.X, p.Y)
                        && !BedFurniture.IsBedHere(loc, p.X, p.Y) && !Pathfinder.IsTouchWarp(loc, p.X, p.Y))
                        goals.Add(p);
                }
            if (goals.Count == 0 || Pathfinder.FindPath(loc, me, goals) is not { Count: > 1 } path)
                yield break;
            var o = new Outcome();
            foreach (var s in WalkPath(path, o))
                yield return s;
        }
    }
}
