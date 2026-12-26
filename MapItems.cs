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
    internal static bool Golden(RunState s) => s.Map is GoldenPathActMap or SavedActMap && Mod.Standard(s) && HasCompass(s);
    internal static bool HasCompass(RunState s) =>
        s.Players.SelectMany(p => p.Relics).OfType<GoldenCompass>().Any(g => g.GoldenPathAct == s.CurrentActIndex);

    static bool Active => Mod.State is { } s && MapMode.Current && (s.Map is RealmMap || Golden(s));

    const int Marks = 10;

    [HarmonyPrefix, HarmonyPatch(typeof(FurCoat), "AddMarkedRooms")]
    static void Coat(FurCoat __instance, ActMap map)
    {
        if (map is RealmMap) __instance.DynamicVars["Combats"].BaseValue = Marks;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WingedBoots), nameof(WingedBoots.IsUsedUp), MethodType.Getter)]
    static void Exhausted(WingedBoots __instance, ref bool __result)
    {
        if (Active) __result = __instance.TimesUsed >= 2;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(WingedBoots), nameof(WingedBoots.DisplayAmount), MethodType.Getter)]
    static void Remaining(WingedBoots __instance, ref int __result)
    {
        if (Active) __result = Math.Max(0, 2 - __instance.TimesUsed);
    }

    // Do not construct the hourglass. This also lets Golden Compass own its native map.
    [HarmonyPrefix, HarmonyPatch(typeof(SpoilsMap), nameof(SpoilsMap.ModifyGeneratedMap))]
    static bool KeepLayout(IRunState runState, ActMap map, ref ActMap __result)
    {
        if (runState is not RunState s || !Mod.Standard(s) || !MapMode.Current) return true;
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
        if (__instance.LocTable is not ("relics" or "cards")) return;
        bool zh = LocManager.Instance.Language is "zhs" or "zht";
        string? text = __instance.LocEntryKey switch
        {
            "WINGED_BOOTS.description" or "WINGED_BOOTS.eventDescription" => zh
                ? "每局可飞行[blue]2[/blue]次。沿已走路线免费折返，再花费[blue]1[/blue]步进入相邻的未探索房间。"
                : "Twice per run, backtrack along your route for free, then spend 1 step to enter an adjacent unexplored room.",
            "FUR_COAT.description" or "FUR_COAT.eventDescription" when Mod.State?.Map is RealmMap => zh
                ? $"本幕标记[blue]{Marks}[/blue]处战斗。标记战斗中的敌人以[blue]1[/blue]点生命值登场。"
                : $"Mark [blue]{Marks}[/blue] combats this act. Enemies in marked combats enter with [blue]1[/blue] HP.",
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
