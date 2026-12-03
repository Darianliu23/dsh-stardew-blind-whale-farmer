using System;
using System.Reflection;

partial class Program
{
    static void TestLocationWeather(Assembly asm)
    {
        var tObs = asm.GetType("BlindWhaleFarmer.Observer");
        var isRainWatered = tObs.GetMethod("IsRainWatered", BindingFlags.NonPublic | BindingFlags.Static);
        var fmtToday = tObs.GetMethod("FormatTodayWeather", BindingFlags.NonPublic | BindingFlags.Static);
        var fmtTomorrow = tObs.GetMethod("FormatTomorrowWeather", BindingFlags.NonPublic | BindingFlags.Static);
        var fmtSummary = tObs.GetMethod("FormatWeatherSummary", BindingFlags.NonPublic | BindingFlags.Static);

        bool RainWaters(bool outdoors, bool greenhouse, bool raining) =>
            (bool)isRainWatered.Invoke(null, new object[] { outdoors, greenhouse, raining });
        string Today(bool rain, bool storm, bool snow, bool green = false) =>
            (string)fmtToday.Invoke(null, new object[] { rain, storm, snow, green });
        string Tomorrow(string code, string ctx, bool greenhouse) =>
            (string)fmtTomorrow.Invoke(null, new object[] { code, ctx, greenhouse });
        string Summary(string ctx, bool gh, string hereToday, bool hereRain, string hereTomorrow, string valleyToday, string islandToday, bool islandHasCrops) =>
            (string)fmtSummary.Invoke(null, new object[] { ctx, gh, hereToday, hereRain, hereTomorrow, valleyToday, islandToday, islandHasCrops });

        // 1. IsRainWatered：仅户外、非温室且当地正在下雨才算雨水自动浇水
        Check(RainWaters(true, false, true), "户外非温室下雨：雨水自动浇水");
        Check(!RainWaters(true, false, false), "户外晴天：需要浇水");
        Check(!RainWaters(false, true, true), "温室（室内）下雨：永远需要浇水");
        Check(!RainWaters(true, true, true), "温室（即使标记户外）下雨：永远需要浇水");
        Check(!RainWaters(false, false, true), "普通室内下雨：不算雨水浇水");

        // 2. FormatTodayWeather
        Check(Today(false, false, false) == "晴", "今日天气：晴");
        Check(Today(true, false, false) == "下雨", "今日天气：下雨");
        Check(Today(true, true, false) == "雷雨", "今日天气：雷雨");
        Check(Today(false, false, true) == "下雪", "今日天气：下雪");
        Check(Today(true, false, false, true) == "绿雨", "今日天气：绿雨优先于普通下雨");

        // 3. FormatTomorrowWeather：按地点和温室区分“不用浇水”范围
        Check(Tomorrow("Rain", "Default", false) == "下雨（农场户外不用浇）", "山谷明天预报下雨标明农场户外");
        Check(Tomorrow("Storm", "Island", false) == "雷雨（姜岛户外不用浇）", "姜岛明天预报雷雨标明姜岛户外");
        Check(Tomorrow("GreenRain", "Default", false) == "绿雨（农场户外不用浇）", "山谷明天预报绿雨标明农场户外");
        Check(Tomorrow("Rain", "Default", true) == "下雨（温室仍需浇水）", "温室明天预报下雨提醒仍需浇水");
        Check(Tomorrow("Storm", "Default", true) == "雷雨（温室仍需浇水）", "温室明天预报雷雨提醒仍需浇水");
        Check(Tomorrow("Rain", "Desert", false) == "下雨", "沙漠不带农场不用浇后缀");
        Check(Tomorrow("Sun", "Island", false) == "晴", "姜岛明天晴天");

        // 4. FormatWeatherSummary：山谷下雨 + 姜岛晴天（在姜岛）
        string sIslandSunValleyRain = Summary("Island", false, "晴", false, "Sun", "下雨", null, true);
        Check(sIslandSunValleyRain == "姜岛天气：晴，明天：晴；山谷/农场今天：下雨",
            "姜岛晴、山谷雨（在姜岛）：" + sIslandSunValleyRain);

        // 5. FormatWeatherSummary：山谷晴天 + 姜岛下雨（在姜岛）
        string sIslandRainValleySun = Summary("Island", false, "下雨", true, "Storm", "晴", null, true);
        Check(sIslandRainValleySun == "姜岛天气：下雨，明天：雷雨（姜岛户外不用浇）；山谷/农场今天：晴",
            "姜岛雨、山谷晴（在姜岛）：" + sIslandRainValleySun);

        // 6. FormatWeatherSummary：姜岛和山谷一样时不重复补山谷
        string sIslandSame = Summary("Island", false, "晴", false, "Sun", "晴", null, true);
        Check(sIslandSame == "姜岛天气：晴，明天：晴", "姜岛与山谷同天气不冗余：" + sIslandSame);

        // 7. FormatWeatherSummary：在山谷，姜岛有作物时补姜岛天气
        string sValleyRainIslandSun = Summary("Default", false, "下雨", true, "Sun", "下雨", "晴", true);
        Check(sValleyRainIslandSun == "天气：下雨，明天天气：晴；姜岛今天：晴",
            "山谷雨、姜岛晴且有作物（在农场）：" + sValleyRainIslandSun);

        string sValleySunIslandRain = Summary("Default", false, "晴", false, "Rain", "晴", "下雨", true);
        Check(sValleySunIslandRain == "天气：晴，明天天气：下雨（农场户外不用浇）；姜岛今天：下雨",
            "山谷晴、姜岛雨且有作物（在农场）：" + sValleySunIslandRain);

        // 8. FormatWeatherSummary：在山谷，姜岛没作物时不补姜岛天气
        string sValleyNoIsland = Summary("Default", false, "下雨", true, "Sun", "下雨", "晴", false);
        Check(sValleyNoIsland == "天气：下雨，明天天气：晴",
            "山谷雨、姜岛无作物不补姜岛天气：" + sValleyNoIsland);

        // 9. FormatWeatherSummary：温室下雨永远提醒温室仍需浇水
        string sGreenhouseRain = Summary("Default", true, "下雨", true, "Rain", "下雨", "晴", true);
        Check(sGreenhouseRain == "天气：下雨（温室仍需浇水），明天天气：下雨（温室仍需浇水）；姜岛今天：晴",
            "温室下雨提醒仍需浇水：" + sGreenhouseRain);

        // 10. FormatWeatherSummary：沙漠天气与山谷不同时补山谷今天
        string sDesertDiff = Summary("Desert", false, "晴", false, "Sun", "下雨", null, false);
        Check(sDesertDiff == "天气：晴，明天天气：晴；山谷/农场今天：下雨",
            "沙漠晴、山谷雨：" + sDesertDiff);
    }
}
