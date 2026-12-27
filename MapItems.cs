using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

[HarmonyPatch]
static class MapItems
{
    internal static bool Golden(RunState s) => s.Map is GoldenPathActMap or SavedActMap && Mod.SupportsMap(s) && HasCompass(s);
    internal static bool HasCompass(RunState s) =>
        s.Players.SelectMany(p => p.Relics).OfType<GoldenCompass>().Any(g => g.GoldenPathAct == s.CurrentActIndex);

    static bool Active => Mod.State is { } s && MapMode.Current && (s.Map is RealmMap || Golden(s));

    const int Marks = 10;

    [HarmonyPrefix, HarmonyPatch(typeof(FurCoat), "AddMarkedRooms")]
    static void Coat(FurCoat __instance, ActMap map)
    {
        if (map is RealmMap) __instance.DynamicVars["Combats"].BaseValue = Marks;
    }

    // Do not construct the hourglass. This also lets Golden Compass own its native map.
    [HarmonyPrefix, HarmonyPatch(typeof(SpoilsMap), nameof(SpoilsMap.ModifyGeneratedMap))]
    static bool KeepLayout(IRunState runState, ActMap map, ref ActMap __result)
    {
        if (runState is not RunState s || !Mod.SupportsMap(s) || !MapMode.Current) return true;
        __result = map;
        return false;
    }

    // Run inside the original per-player chest reward, after normal gold, without a fixed coordinate.
    [HarmonyPrefix, HarmonyPatch(typeof(OneOffSynchronizer), "TryHandleSpoilsMap")]
    static bool Treasure(Player player, ref Task<int> __result)
    {
        var run = player.RunState;
        if (run.Map is not RealmMap || run.CurrentMapPoint?.PointType != MapPointType.Treasure) return true;
        var cards = player.Deck.Cards.OfType<SpoilsMap>().Where(c => c.SpoilsActIndex == run.CurrentActIndex).ToArray();
        __result = Complete(cards);
        return false;
    }

    static async Task<int> Complete(SpoilsMap[] cards)
    {
        int total = 0;
        foreach (var card in cards) total += await card.OnQuestComplete();
        return total;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
    static void Description(LocString __instance, ref string __result)
    {
        if (__instance.LocTable is not ("relics" or "cards" or "map")) return;
        bool zh = LocManager.Instance.Language is "zhs" or "zht";
        string? text = __instance.LocEntryKey switch
        {
            "LEGEND_UNKNOWN.title" or "LEGEND_UNKNOWN.hoverTip.title" when Mod.State?.Map is RealmMap =>
                zh ? "事件" : "Event",
            "LEGEND_UNKNOWN.hoverTip.description" when Mod.State?.Map is RealmMap => zh
                ? "问号代表事件。空心圈表示尚未探明的房间，实心点表示空房。"
                : "A question mark means an event. Hollow circles are unexplored rooms, solid dots are empty rooms.",
            "WINGED_BOOTS.description" or "WINGED_BOOTS.eventDescription" when Mod.State?.Map is RealmMap { Board.Hard: true } => zh
                ? "剩余[blue]{Rooms}[/blue]次飞行。沿已走路线免费折返，进入相邻新房间需 1 步，宝箱需 2 步。"
                : "[blue]{Rooms}[/blue] flights left. Backtrack for free, then spend 1 step to enter an adjacent new room (2 for treasure).",
            "WINGED_BOOTS.description" or "WINGED_BOOTS.eventDescription" => zh
                ? "剩余[blue]{Rooms}[/blue]次飞行。沿已走路线免费折返，再花费[blue]1[/blue]步进入相邻的未探索房间。"
                : "[blue]{Rooms}[/blue] flights left. Backtrack along your route for free, then spend 1 step to enter an adjacent unexplored room.",
            "FUR_COAT.description" or "FUR_COAT.eventDescription" when Mod.State?.Map is RealmMap => zh
                ? $"本幕标记[blue]{Marks}[/blue]处战斗。标记战斗中的敌人以[blue]1[/blue]点生命值登场。"
                : $"Mark [blue]{Marks}[/blue] combats this act. Enemies in marked combats enter with [blue]1[/blue] HP.",
            "JUZU_BRACELET.description" when Mod.State?.Map is RealmMap { Board.Hard: true } => zh
                ? "侦察两步内的普通战斗、已发现的精英战斗及其强化效果。侦察结果保留至幕末。"
                : "Reveal normal fights within 2 steps and scout potential buffs of known normal and elite fights in range for this act.",
            "JUZU_BRACELET.description" => zh
                ? "在漫游地图上，提前发现两步以内的普通战斗。"
                : "On roaming maps, reveal normal combats within 2 steps.",
            "SPOILS_MAP.description" => zh
                ? "在第二幕首次打开宝箱时，额外获得[blue]{Gold}[/blue]金币，并从牌组中移除此牌。"
                : "The first chest you open in Act 2 grants [blue]{Gold}[/blue] extra Gold. Remove this card from your Deck then.",
            "GOLDEN_COMPASS.description" or "GOLDEN_COMPASS.eventDescription" => zh
                ? "本幕改走一条固定的黄金路线。所有问号房均为事件。"
                : "Follow a single golden path this act. All ? rooms are events.",
            _ => null
        };
        if (text != null && Active) __result = text;
    }
}
