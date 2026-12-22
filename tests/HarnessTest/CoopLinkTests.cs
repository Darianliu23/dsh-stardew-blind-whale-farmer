using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;

partial class Program
{
    /// <summary>一键联机：AI 用哪个角色、什么时候能加入、环境变量怎么读。</summary>
    static void TestCoopLink(Assembly asm)
    {
        var link = asm.GetType("BlindWhaleFarmer.CoopLink");
        const BindingFlags S = BindingFlags.NonPublic | BindingFlags.Static;
        var slotType = link.GetNestedType("Slot", BindingFlags.NonPublic);
        (int index, string problem, bool ask) Pick((long id, string name, bool made, bool locked)[] slots, long[] known = null, string farmhand = "", string newName = "")
        {
            var arr = Array.CreateInstance(slotType, slots.Length);
            for (int i = 0; i < slots.Length; i++)
                arr.SetValue(Activator.CreateInstance(slotType, slots[i].id, slots[i].name, slots[i].made, slots[i].locked), i);
            var r = link.GetMethod("PickSlot", S).Invoke(null, new object[] { arr, new List<long>(known ?? Array.Empty<long>()), farmhand, newName });
            object Get(string n) => r.GetType().GetProperty(n).GetValue(r);
            return ((int)Get("Index"), (string)Get("Problem"), (bool)Get("NeedChoice"));
        }
        var blank = (1L, "", false, false);
        var xiaoYu = (2L, "小鱼", true, false);
        var friend = (3L, "朋友", true, false);
        Check(Pick(new[] { blank }).index == 0, "联机选角色：只有空小屋，新建一个");
        Check(Pick(new[] { blank, friend, xiaoYu }, known: new[] { 2L }).index == 2, "联机选角色：以前用过的优先，不占空小屋也不动朋友的");
        var ask = Pick(new[] { blank, friend });
        Check(ask.index < 0 && ask.ask && ask.problem.Contains("朋友") && ask.problem.Contains("新建"), "联机选角色：有不认识的角色时让玩家来定");
        Check(Pick(new[] { blank, friend }, farmhand: "朋友").index == 1, "联机选角色：点名就用点名的");
        Check(Pick(new[] { blank, friend }, farmhand: "小虾") is { index: < 0, ask: true } miss && miss.problem.Contains("朋友"), "联机选角色：点名的不在，说现在有谁");
        Check(Pick(new[] { friend, blank }, newName: "小虾").index == 1, "联机选角色：指定新名字就新建");
        Check(Pick(new[] { blank, xiaoYu }, newName: "小鱼").index == 1, "联机选角色：同名角色已经有了就用它，不再占一间小屋");
        Check(Pick(new[] { friend }, newName: "小虾") is { index: < 0, ask: true }, "联机选角色：没有空小屋时不能新建");
        Check(Pick(new[] { (4L, "别人", true, true) }) is { index: < 0, ask: false } locked && locked.problem.Contains("罗宾"), "联机选角色：绑着别的账号的不能用");
        Check(Pick(Array.Empty<(long, string, bool, bool)>()).problem.Contains("小屋"), "联机选角色：没有小屋时说去找罗宾");

        string Why(string json) => (string)link.GetMethod("WhyNotJoin", S).Invoke(null, new object[] { json == null ? null : JsonNode.Parse(json) });
        Check(Why(null).Contains("窗口打开"), "联机等待：玩家窗口没开");
        Check(Why("{\"screen\":\"title\"}").Contains("读档"), "联机等待：玩家还没读档");
        Check(Why("{\"screen\":\"world\",\"main\":false}").Contains("客人"), "联机等待：玩家在别人农场做客");
        Check(Why("{\"screen\":\"world\",\"main\":true,\"hosting\":true,\"freeSlots\":0}").Contains("罗宾"), "联机等待：没有空小屋");
        Check(Why("{\"screen\":\"world\",\"main\":true,\"hosting\":true,\"freeSlots\":0,\"online\":2}").Contains("有人在用"), "联机等待：小屋都有人在用，不说成没有小屋");
        Check(Why("{\"screen\":\"world\",\"main\":true,\"hosting\":true,\"freeSlots\":1}") == null, "联机等待：农场开好了就加入");

        string Clean(string s) => (string)link.GetMethod("CleanName", S).Invoke(null, new object[] { s });
        Check(Clean(" 大[74]肥\n鱼 ") == "大74肥鱼" && Clean(null) == "" && Clean(new string('鱼', 30)).Length == 12, "联机新角色名：去掉方括号和换行，最多 12 个字");
        int? Port(string s) => (int?)link.GetMethod("ParsePort", S).Invoke(null, new object[] { s });
        Check(Port("18081") == 18081 && Port("0") == null && Port("70000") == null && Port(null) == null, "联机端口环境变量：不对的当没给");
        string Role(string s) => link.GetMethod("ParseRole", S).Invoke(null, new object[] { s }).ToString();
        Check(Role("AI") == "Ai" && Role("player") == "Player" && Role(null) == "None" && Role("x") == "None", "联机角色环境变量");
    }
}
