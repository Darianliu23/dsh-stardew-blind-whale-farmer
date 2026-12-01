using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Menus;

namespace BlindWhaleFarmer
{
    internal sealed partial class GameActions
    {
        // ───────────────────────── 读信 ─────────────────────────

        /// <summary>记录当前存档中邮箱里每封未读信件首次看到的 TotalDays（读档时已在邮箱里的记为 null，表示收件日期未知）。</summary>
        private static readonly Dictionary<string, int?> mailArrivalDay = new(StringComparer.Ordinal);

        internal static void ResetMailTracking() => mailArrivalDay.Clear();

        /// <summary>同步邮箱快照：读档时已有信件记 null（无法确定是不是今天刚到），之后每天新进邮箱的记当天 TotalDays。</summary>
        internal static void RecordMailboxSnapshot(bool isNewDay)
        {
            var box = Game1.player?.mailbox;
            if (box == null)
                return;
            int today = Game1.Date.TotalDays;
            var present = new HashSet<string>(box, StringComparer.Ordinal);
            foreach (var key in mailArrivalDay.Keys.Where(k => !present.Contains(k)).ToList())
                mailArrivalDay.Remove(key);
            foreach (string id in box)
            {
                if (!mailArrivalDay.ContainsKey(id))
                    mailArrivalDay[id] = isNewDay ? today : null;
            }
        }

        private static string SeasonZh(int seasonIndex) => seasonIndex switch
        {
            0 => "春",
            1 => "夏",
            2 => "秋",
            3 => "冬",
            _ => "?"
        };

        private static int ParseSeasonIndex(string s) => s?.ToLowerInvariant() switch
        {
            "spring" => 0,
            "summer" => 1,
            "fall" => 2,
            "winter" => 3,
            _ => -1
        };

        /// <summary>从原版按日期派发的信件 ID 解析寄出日期（如 spring_12、spring_2_1、DesertFestival）。纯逻辑，便于单测。</summary>
        internal static bool TryParseMailDate(string mailId, out int? year, out int seasonIndex, out int day)
        {
            year = null;
            seasonIndex = -1;
            day = 0;
            if (string.IsNullOrWhiteSpace(mailId))
                return false;
            string id = mailId.Trim();
            // Game1.cs:8304 沙漠节预告信固定在春 14 发出
            if (id.Equals("DesertFestival", StringComparison.OrdinalIgnoreCase))
            {
                seasonIndex = 0;
                day = 14;
                return true;
            }
            string[] parts = id.Split('_');
            if (parts.Length is not (2 or 3))
                return false;
            seasonIndex = ParseSeasonIndex(parts[0]);
            if (seasonIndex < 0 || !int.TryParse(parts[1], out day) || day < 1 || day > 28)
                return false;
            if (parts.Length == 3)
            {
                if (!int.TryParse(parts[2], out int y) || y < 1)
                    return false;
                year = y;
            }
            return true;
        }

        /// <summary>生成单封信件的时效标签（今日来信 / 旧信+已过天数 / 收件日期未知）。纯逻辑，便于单测。</summary>
        internal static string FormatMailAgeTag(string mailId, int curYear, int curSeasonIndex, int curDay, int? trackedDaysAgo)
        {
            if (TryParseMailDate(mailId, out int? mailYear, out int mailSeason, out int mailDay))
            {
                if (mailYear is int y)
                {
                    int curTotal = (curYear - 1) * 112 + curSeasonIndex * 28 + curDay;
                    int mailTotal = (y - 1) * 112 + mailSeason * 28 + mailDay;
                    int diff = curTotal - mailTotal;
                    if (diff == 0)
                        return "[今日来信]";
                    if (diff > 0)
                        return $"[旧信：第{y}年{SeasonZh(mailSeason)}{mailDay}日寄出，已过{diff}天]";
                    return $"[第{y}年{SeasonZh(mailSeason)}{mailDay}日信件]";
                }
                int curDoy = curSeasonIndex * 28 + curDay;
                int mailDoy = mailSeason * 28 + mailDay;
                int ago = (curDoy - mailDoy + 112) % 112;
                return ago == 0 ? "[今日来信]" : $"[旧信：{SeasonZh(mailSeason)}{mailDay}日寄出，已过{ago}天]";
            }
            if (trackedDaysAgo is int d)
                return d <= 0 ? "[今日来信]" : $"[旧信：已过{d}天]";
            return "[收件日期未知，可能是旧信]";
        }

        /// <summary>组装 read_mail 的返回文本，附带当前日期与时效提醒。纯逻辑，便于单测。</summary>
        internal static string FormatReadMailSummary(
            int curYear, int curSeasonIndex, int curDay,
            IReadOnlyList<string> taggedLetters, IReadOnlyList<string> dropped, int remainingUnread)
        {
            string msg = $"今天是第 {curYear} 年{SeasonZh(curSeasonIndex)} {curDay} 日。读了 {taggedLetters.Count} 封信：\n"
                + string.Join("\n", taggedLetters.Select((l, i) => $"{i + 1}. {l}"))
                + "\n（注意：信里说的“明天/今晚/一周后”按寄出当天算，旧信里的日期可能已过期；节日和日程以 get_state 的日历为准）";
            if (dropped != null && dropped.Count > 0)
                msg += $"\n背包满了，{string.Join("、", dropped)} 掉在脚边（空出位置走过去能捡回来）";
            if (remainingUnread > 0)
                msg += $"\n还有 {remainingUnread} 封没读完，再 read_mail 一次";
            return msg;
        }

        /// <summary>
        /// 走到信箱把未读的信一封封读完：每封的内容、附带的物品/钱/配方/任务都记下来，附带的东西收进背包（装不下的掉在脚边）。
        /// 交互信箱一次只开一封，AI 常常读完第一封就去干别的，后面的信（任务、剧情）一直没看。
        /// </summary>
        public IEnumerable<object> ReadMail()
        {
            if (Player.mailbox.Count == 0)
            {
                yield return ActionResult.Success("信箱里没有未读的信");
                yield break;
            }
            if (Blocked(out string why))
            {
                yield return ActionResult.Fail(why);
                yield break;
            }
            var o = new Outcome();
            if (Loc is not Farm)
            {
                foreach (var s in TravelInner("Farm", o))
                    yield return s;
                if (!o.Ok)
                {
                    yield return ActionResult.Fail("回农场失败：" + o.Message);
                    yield break;
                }
            }
            var box = Player.getMailboxPosition();
            foreach (var s in GoAdjacent(box, o))
                yield return s;
            if (!o.Ok)
            {
                yield return ActionResult.Fail($"走不到信箱 ({box.X},{box.Y})：{o.Message}");
                yield break;
            }

            var letters = new List<string>();
            var dropped = new List<string>();
            int curYear = Game1.year;
            int curSeason = Game1.seasonIndex;
            int curDay = Game1.dayOfMonth;
            int todayTotal = Game1.Date.TotalDays;
            int guard = 0;
            while (Player.mailbox.Count > 0 && guard++ < 30)
            {
                string mailId = Player.mailbox[0];
                int? trackedAgo = mailArrivalDay.TryGetValue(mailId, out int? arrived) && arrived.HasValue
                    ? todayTotal - arrived.Value
                    : (int?)null;
                string ageTag = FormatMailAgeTag(mailId, curYear, curSeason, curDay, trackedAgo);
                mailArrivalDay.Remove(mailId);

                Face(box);
                Loc.mailbox();
                LetterViewerMenu letter = null;
                for (int t = 0; t < 60 && letter == null; t++)
                {
                    letter = Game1.activeClickableMenu as LetterViewerMenu;
                    if (letter == null)
                        yield return null;
                }
                if (letter == null)
                    continue; // 只是个标记、没有正文的“信”，游戏不开信纸
                string text = (observer.DescribeMenu() ?? "").Replace("^", " ");
                text = string.Join("\n", text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && !l.StartsWith("（读完用 close_menu")));
                if (text.Length > 600)
                    text = text.Substring(0, 600) + "…";
                letters.Add($"{ageTag} {text}");
                // 关信时游戏会把附带的东西收进背包、把任务加进日志；背包满了会弹“拿走物品”的界面
                letter.exitThisMenu(playSound: false);
                for (int t = 0; t < 60 && Game1.activeClickableMenu == letter; t++)
                    yield return null;
                if (Game1.activeClickableMenu is ItemGrabMenu grab)
                    dropped.AddRange(GrabAll(grab));
                foreach (var s in WaitTicks(10))
                    yield return s;
            }

            if (letters.Count == 0)
            {
                yield return ActionResult.Success("信箱里的都是没有正文的通知，已经收掉了");
                yield break;
            }
            yield return ActionResult.Success(FormatReadMailSummary(curYear, curSeason, curDay, letters, dropped, Player.mailbox.Count));
        }
    }
}
