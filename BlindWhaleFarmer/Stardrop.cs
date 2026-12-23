using StardewValley;

namespace BlindWhaleFarmer
{
    /// <summary>
    /// 星之果实不进背包，拿到就当场吃。游戏先记“领过了”，等约 3.3 秒的动画放完（Farmer.doneEating）才加 34 点体力上限；
    /// 中途走路、换层会打断动画，这 34 点就永远没了（真名 12-22 反馈：矿井 100 层的箱子）。
    /// </summary>
    internal static class Stardrop
    {
        internal const string Id = "(O)434";
        private const int BaseStamina = 270, Boost = 34;

        /// <summary>吃动画最多等 10 秒，后面那句话最多再等 10 秒，免得哪里卡住就一直不动。</summary>
        private const int MaxEatTicks = 600, MaxTotalTicks = 1200;

        /// <summary>从开始吃算起等了几帧；0 = 没在吃。</summary>
        private static int ticks;

        /// <summary>每帧问一次：正在吃星之果实，所有动作都先停住。</summary>
        internal static bool Holding()
        {
            var p = Game1.player;
            if (p == null)
                return false;
            return Hold(p.isEating && p.itemToEat?.QualifiedItemId == Id, Game1.activeClickableMenu != null, p.freezePause, ref ticks);
        }

        /// <summary>吃完 6 秒后游戏还会弹一句话，等它弹出来（或者定身结束）再接着做事。纯逻辑，便于单测。</summary>
        internal static bool Hold(bool eating, bool menuOpen, int freezePause, ref int ticks)
        {
            if (eating)
                return ++ticks <= MaxEatTicks;
            if (ticks == 0)
                return false;
            if (menuOpen || freezePause <= 0 || ++ticks > MaxTotalTicks)
            {
                ticks = 0;
                return false;
            }
            return true;
        }

        /// <summary>告诉 AI 这颗已经吃了，不用再去背包里找。</summary>
        internal static string EatenNote(float before, float now) =>
            now > before ? $"（当场就吃掉了，体力上限 {(int)before} → {(int)now}，不在背包里）" : "（当场就吃掉了，不在背包里）";

        /// <summary>
        /// 按领过的星之果实算，体力上限少了多少。只认差整颗的：差别的数多半是别的模组改的。纯逻辑，便于单测。
        /// </summary>
        internal static int LostBoost(int maxStamina, int claimed)
        {
            int lost = BaseStamina + Boost * claimed - maxStamina;
            return lost > 0 && lost % Boost == 0 ? lost : 0;
        }

        /// <summary>
        /// 新的一天开始时把以前被打断丢掉的上限补回来。这五处都是开始吃的那一刻记的；
        /// 钓鱼大师那颗（CF_Fish）是寄信时就记，可能还没吃，不算进来。
        /// </summary>
        internal static string RepairLost()
        {
            var p = Game1.player;
            if (p == null || p.isEating)
                return null;
            int claimed = 0;
            foreach (string mail in new[] { "CF_Mines", "CF_Sewer", "CF_Fair", "CF_Statue", "CF_Spouse" })
                if (p.mailReceived.Contains(mail))
                    claimed++;
            int before = (int)p.maxStamina.Value;
            int lost = LostBoost(before, claimed);
            if (lost == 0)
                return null;
            p.maxStamina.Value += lost;
            p.Stamina += lost;
            return $"领过的星之果实有 {lost / Boost} 颗没加上体力上限（以前吃到一半被打断），已补上：{before} → {before + lost}";
        }
    }
}
