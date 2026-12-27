using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

public static partial class Panel
{
    static string RoomCounts(RunState s, RealmMap map, IEnumerable<int> cells)
    {
        // Visibility comes only from the real path. The preview has already "visited" every draft cell.
        bool beads = HasBeads(s);
        var counts = new int[Names.Length];
        int unknown = 0;
        int previous = -1;
        foreach (int i in cells)
        {
            if (!Known(map, beads, i)) unknown++;
            else if (!map.Board.Links.TryGetValue(previous, out int exit) || exit != i)
                counts[(int)map.Board.Rooms[i]]++;
            previous = i;
        }
        var text = new List<string>();
        foreach (var k in new[] { Kind.Battle, Kind.Elite, Kind.Rest, Kind.Chest, Kind.Shop, Kind.Event, Kind.Empty, Kind.Gate })
        {
            int n = counts[(int)k];
            if (n > 0) text.Add($"{Names[(int)k]} {n}");
        }
        if (unknown > 0) text.Add($"未探明 {unknown}");
        return string.Join("  ·  ", text);
    }

    static string RouteText(RunState s, RealmMap map, Route route)
    {
        var b = map.Board;
        var end = route.Preview;
        int fare = route.Paid.Count * Board.Fare;
        int budget = s.Players.Min(p => p.Gold);
        var cost = new List<string> { $"用 {b.Left - end.Left} 步" };
        if (fare > 0) cost.Add((s.Players.Count > 1 ? "每人 " : "") + $"{fare} 金币");
        if (route.Used > 0) cost.Add($"飞鞋 {route.Used} 次");
        if (end.Rescued && !b.Rescued) cost.Add("含脱困");
        var parts = new List<string> { string.Join("  ·  ", cost) };
        var rooms = RoomCounts(s, map, route.Cells);
        if (rooms.Length > 0) parts.Add(rooms);
        if (fare > budget) parts.Add((s.Players.Count > 1 ? "队内最多还差 " : "还差 ") + $"{fare - budget} 金币");

        if (b.Hard)
        {
            if (route.OverBudget) parts.Insert(0, "超出预算");
            if (route.Cells.Any(i => !Known(map, HasBeads(s), i))) parts.Add("未探明房间按 1 步估算");
            int danger = route.Remaining.FindIndex(left => left <= 10);
            if (danger >= 0)
            {
                int battles = route.Cells.Skip(danger).Count(i => Known(map, HasBeads(s), i) && b.Rooms[i] is Kind.Battle or Kind.Elite);
                parts.Add((b.Danger ? "危险阶段" : $"第 {danger + 1} 次移动进入危险阶段") + $" · 已知强化 {battles} 场");
            }
        }
        if (end.Left > 0)
        {
            bool walk = end.Choices().Keys.Any(i => Board.Near(end.Position).Contains(i));
            bool goldGate = end.GoldExit >= 0;
            if (!walk)
            {
                var exits = new List<string>();
                if (route.AtRescue) exits.Add("从起点续走（2 步）");
                if (end.GoldExit >= 0 && end.Left >= 2) exits.Add("传送");
                else if (goldGate) exits.Add("金币传送");
                if (Boots(s)?.DisplayAmount > route.Used && end.Flights().Count > 0) exits.Add("飞鞋");
                parts.Add(exits.Count > 0 ? "尽头可选 " + string.Join(" / ", exits) : $"死路，余下 {end.Left} 步无法使用");
            }
            else if (goldGate) parts.Add("Shift + 右键可规划金币传送");
        }
        return string.Join("    |    ", parts);
    }

    static void RefreshSummary(RunState s, RealmMap map)
    {
        if (NMapScreen.Instance?.GetNodeOrNull<Label>(Id + "/RouteSummary") is not { } label) return;
        var view = map.View;
        var plan = map.Plan;
        int slot = view.Focus;
        bool other = slot >= 0 && !view.Hidden.Contains(slot) && !LocalContext.IsMe(s.Players[slot]);
        string text;
        if (other)
        {
            // Teammates share cells only, never infer their choice of gate currency.
            var cells = view.Plans.GetValueOrDefault(slot, []);
            var rooms = RoomCounts(s, map, cells);
            text = $"{slot + 1} 号路线    " + (cells.Length == 0 ? "尚未规划" : rooms);
        }
        else if (plan.Cells.Count > 0)
            text = $"方案 {(plan == map.Routes[0] ? "A" : "B")}    " + RouteText(s, map, plan);
        else
        {
            string help = plan.AtRescue ? "死路可从起点邻格继续" : map.Board.Rescued ? "已脱困" : "脱困共 2 步";
            text = $"金框可走    右键拖动规划或回撤    传送 2 步或 {Board.Fare} 金币 · Shift 规划金币    {help}    * 隐藏资源";
        }
        if (s.Players.Count > 1)
        {
            var sync = RunManager.Instance.MapSelectionSynchronizer;
            string status = map.Locked ? "投票已锁定" : sync.GetVote(LocalContext.GetMe(s)!).HasValue ? "已投票，可改选" : "点击投票";
            text += $"    |    队伍投票 {map.Votes.Count}/{s.Players.Count}  {status}";
        }
        int size = 19;
        var font = label.GetThemeFont("font");
        while (size > 13 && font.GetStringSize(text, fontSize: size).X > label.GetParent<Control>().Size.X - 40) size--;
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", other ? Tint(s, slot).Lightened(.58f) : new Color("fff0cf"));
        label.Text = text;
    }
}
