using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

// Keep native coordinates, votes, rewards and saves. The last camp and boss use separate actions.
[HarmonyPatch]
static class GoldenRoute
{
    const string Id = "RoamerGoldenExit";

    [HarmonyPostfix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
    static void Layout(NMapScreen __instance, ActMap map,
        Dictionary<MapCoord, NMapPoint> ____mapPointDictionary,
        Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>> ____paths)
    {
        RemoveButton(__instance);
        if (Mod.State is not { } s || !MapItems.Golden(s)) return;
        int camp = map.BossMapPoint.coord.row - 1;
        foreach (var (coord, node) in ____mapPointDictionary)
            if (coord.row >= camp) node.Hide();
        foreach (var (edge, dots) in ____paths)
            if (edge.Item2.row >= camp)
                foreach (var dot in dots) dot.Hide();
    }

    static void RemoveButton(NMapScreen screen)
    {
        if (screen.GetNodeOrNull<Button>(Id) is not { } button) return;
        screen.RemoveChild(button);
        button.QueueFree();
    }

    internal static MapPoint? Exit(RunState s)
    {
        if (!MapItems.Golden(s) || s.CurrentMapPoint is not { } current) return null;
        var next = current.Children.SingleOrDefault();
        return next != null && next.coord.row >= s.Map.BossMapPoint.coord.row - 1 ? next : null;
    }

    internal static void Refresh(NMapScreen screen)
    {
        RemoveButton(screen);
        if (Mod.State is not { } s || Exit(s) is not { } next) return;
        var button = new Button
        {
            Name = Id,
            Text = next.PointType == MapPointType.RestSite ? "前往首领前休息点" : "挑战首领",
            Disabled = !screen.IsTravelEnabled
        };
        screen.AddChild(button);
        button.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        button.Size = new(300, 56);
        button.Position = new((screen.Size.X - 300) / 2, screen.Size.Y - 88);
        button.Pressed += () =>
        {
            if (!screen.IsTravelEnabled || Exit(s) != next) return;
            button.Disabled = true;
            RunManager.Instance.MapSelectionSynchronizer.OnLocalPlayerVotedFor(next.coord);
        };
    }
}
