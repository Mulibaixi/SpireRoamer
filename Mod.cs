using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace SpireRoamer;

public sealed class RealmMap : ActMap
{
    public readonly Board Board;
    internal readonly string Seed;
    internal readonly int Act;
    internal int RulesPage;
    public Route Plan;
    internal readonly Route[] Routes;

    // Only the selected draft is shared. Keep both while walking their common prefix.
    internal void SelectRoute(Route target)
    {
        if (target.Cells.Count == 0)
        {
            target.Cells.AddRange(Plan.Cells);
            target.Paid.UnionWith(Plan.Paid);
            target.Reset(target.Cells.Count);
        }
        Plan = target;
    }

    internal void AdvanceRoutes(int cell, bool paid = false)
    {
        foreach (var route in Routes) route.Advance(cell, paid);
        if (Routes.All(r => r.Cells.Count == 0)) Plan = Routes[0];
    }

    public MapPoint Camp => Cell(Board.Center);
    internal readonly MapView View = new();
    internal readonly List<(int Slot, MapCoord Coord)> Votes = [];
    internal bool Locked;
    internal bool GateEvent;
    internal bool Flying;
    internal bool Pending;
    public override MapPoint StartingMapPoint { get; } = new(5, 0) { PointType = MapPointType.Ancient };
    public override MapPoint BossMapPoint { get; } = new(5, 12) { PointType = MapPointType.Boss };
    public override MapPoint? SecondBossMapPoint { get; }
    protected override MapPoint?[,] Grid { get; } = new MapPoint?[11, 12];
    public MapPoint Cell(int i) => Grid[i % 11, i / 11 + 1]!;
    public RealmMap(string seed, bool doubleBoss = false, int act = 1, bool hard = false)
    {
        Board = new Board(seed, act, hard);
        Seed = seed;
        Act = act;
        if (doubleBoss)
        {
            SecondBossMapPoint = new MapPoint(5, 13) { PointType = MapPointType.Boss };
            BossMapPoint.AddChildPoint(SecondBossMapPoint);
        }
        Routes = [new Route(Board), new Route(Board)];
        Plan = Routes[0];
        for (int i = 0; i < 121; i++)
        {
            Grid[i % 11, i / 11 + 1] = new MapPoint(i % 11, i / 11 + 1)
            {
                PointType = Board.Rooms[i] switch
                {
                    Kind.Battle => MapPointType.Monster,
                    Kind.Elite => MapPointType.Elite,
                    Kind.Chest => MapPointType.Treasure,
                    Kind.Shop => MapPointType.Shop,
                    Kind.Rest => MapPointType.RestSite,
                    _ => MapPointType.Unknown
                }
            };
        }
        Camp.PointType = MapPointType.RestSite;
        Camp.AddChildPoint(BossMapPoint);
        foreach (int i in Board.Near(Board.Center))
        {
            StartingMapPoint.AddChildPoint(Cell(i));
            startMapPoints.Add(Cell(i));
        }
    }
}

[ModInitializer(nameof(Init))]
[HarmonyPatch]
public static class Mod
{
    public static void Init()
    {
        var harmony = new Harmony("SpireRoamer.Map");
        harmony.PatchAll(typeof(Mod).Assembly);
    }
    internal static RunState? State => RunManager.Instance.DebugOnlyGetState();

    internal static bool SupportsMap(RunState s) => (s.GameMode is GameMode.Standard or GameMode.Dread) && !s.IsCustomGame &&
        RunManager.Instance.NetService?.Type is NetGameType.Singleplayer or NetGameType.Host or NetGameType.Client or NetGameType.Replay;

    // GenerateMap passes the original map here even after the setter replaced it.
    // Golden Compass can regenerate mid-act, when the starting cell is already visited.
    [HarmonyPrefix, HarmonyPatch(typeof(RunState), nameof(RunState.RemoveStaleVisitedMapCoords))]
    static void CheckVisited(RunState __instance, ref ActMap map)
    {
        if (__instance.Map is RealmMap realm) map = realm;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunState), nameof(RunState.Map), MethodType.Setter)]
    static void Replace(RunState __instance, ref ActMap __0)
    {
        var s = __instance;
        if (__0 is RealmMap or NullActMap || !SupportsMap(s) || !MapMode.Current) return;
        if (__0 is GoldenPathActMap golden)
        {
            // Keep the visited ancient's address so pending location messages and votes stay valid.
            if (s.Map is RealmMap old && s.CurrentMapCoord == old.StartingMapPoint.coord)
                golden.StartingMapPoint.coord = old.StartingMapPoint.coord;
            return;
        }
        if (__0 is SavedActMap && (__0.GetColumnCount() != 11 || __0.GetRowCount() != 12)) return;
        var seed = s.CurrentActIndex == 0 ? s.Rng.StringSeed : $"{s.Rng.StringSeed}/act/{s.CurrentActIndex + 1}";
        var map = new RealmMap(seed, __0.SecondBossMapPoint != null, s.CurrentActIndex + 1, MapMode.Hard);
        map.StartingMapPoint.PointType = __0.StartingMapPoint.PointType;
        foreach (var c in s.VisitedMapCoords)
        {
            if (c.row is < 1 or > 11 || c == map.Camp.coord) continue;
            int i = (c.row - 1) * 11 + c.col;
            // Only gold travel records a directed gate edge. Replay without charging again.
            int from = map.Board.Position;
            bool paid = map.Board.GoldExit == i && __0.GetPoint(map.Cell(from).coord)?.Children.Any(p => p.coord == c) == true;
            map.Board.RestoreMove(i, paid);
            if (paid) map.Cell(from).AddChildPoint(map.Cell(i));
        }
        // Saved maps receive quest markers before this setter replaces their grid.
        if (__0 is SavedActMap)
            foreach (var point in __0.GetAllMapPoints())
                foreach (var coat in point.Quests.OfType<FurCoat>())
                    map.GetPoint(point.coord)?.AddQuest(coat);
        foreach (var route in map.Routes) route.Reset();
        __0 = map;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(WingedBoots), nameof(WingedBoots.AfterRoomEntered))]
    static bool Boots(WingedBoots __instance, ref Task __result)
    {
        if (__instance.Owner.RunState.Map is not RealmMap) return true;
        __result = Task.CompletedTask;
        return false;
    }

    // The async entry wrapper can be inlined. Set the floor on the actual state machine.
    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterMapPointInternal), MethodType.Async)]
    static void Floor(ref int ___actFloor)
    {
        if (State is { Map: RealmMap m } s) ___actFloor = RoomCoords(s, m).Count();
    }

    // Vanilla assumes that a map row is also a chronological history index.
    static IEnumerable<MapCoord> RoomCoords(RunState s, RealmMap m) =>
        s.VisitedMapCoords.Where(c => c.row is 0 or 12 or 13 ||
            m.Board.Rooms[(c.row - 1) * 11 + c.col] is not (Kind.Empty or Kind.Gate));

    [HarmonyPrefix, HarmonyPatch(typeof(RunState), nameof(RunState.GetHistoryEntryFor))]
    static bool History(RunState __instance, MapLocation location, ref MapPointHistoryEntry? __result)
    {
        if (__instance.Map is not RealmMap m || location.actIndex != __instance.CurrentActIndex) return true;
        int index = RoomCoords(__instance, m).ToList().FindIndex(c => c == location.coord);
        __result = index < 0 ? null : __instance.MapPointHistory.ElementAtOrDefault(location.actIndex)?.ElementAtOrDefault(index);
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), "RollRoomTypeFor")]
    static bool Event(MapPointType pointType, ref RoomType __result)
    {
        if (State?.Map is not RealmMap || pointType != MapPointType.Unknown) return true;
        __result = RoomType.Event;
        return false;
    }
}
