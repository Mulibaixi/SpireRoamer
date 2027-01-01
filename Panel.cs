using MegaCrit.Sts2.addons.mega_text;
using Godot;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace SpireRoamer;

[HarmonyPatch]
public static partial class Panel
{
    const string Id = "SpireRoamerGrid";
    static readonly string[] Names = ["普通战斗", "精英战斗", "宝箱", "商店", "休息点", "传送阵", "空房", "事件", "起点"];
    static readonly Color GateA = new("005454"), GateB = new("802d13");

    static bool regularGrid;
    // Keep selections on the map screen while the room controls are rebuilt.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NMapScreen, HashSet<MapPointType>> Pins = new();

    static Control PinMark(Control item)
    {
        var mark = new Control { Name = "RoamerPin", MouseFilter = Control.MouseFilterEnum.Ignore };
        item.AddChild(mark);
        mark.Draw += () => mark.DrawCircle(new Vector2(8, item.Size.Y / 2), 5, GateB);
        return mark;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(NMapLegendItem), nameof(NMapLegendItem._Ready))]
    static void BindLegend(NMapLegendItem __instance, MapPointType ____pointType)
    {
        __instance.Released += _ =>
        {
            if (Mod.State?.Map is not RealmMap || NMapScreen.Instance is not { } screen) return;
            var pins = Pins.GetOrCreateValue(screen);
            var mark = __instance.GetNodeOrNull<Control>("RoamerPin") ?? PinMark(__instance);
            mark.Visible = !pins.Remove(____pointType);
            if (mark.Visible) pins.Add(____pointType);
            screen.HighlightPointType(____pointType);
        };
    }

    static readonly Vector2[] PaperPoints = Layout();

    static Vector2[] Layout()
    {
        // Neighbouring marks share a local drift, with a smaller offset for each ink stamp.
        var pen = new Random(817);
        Vector2 Offset() => Vector2.FromAngle(pen.NextSingle() * Mathf.Tau);
        var drift = Enumerable.Range(0, 121).Select(_ => Offset()).ToArray();
        var points = new Vector2[121];
        for (int i = 0; i < points.Length; i++)
        {
            int x = i % 11, y = i / 11;
            var local = drift[i] * 2;
            foreach (int j in Board.Near(i)) local += drift[j];
            var delta = (local * .06f + Offset() * .075f).LimitLength(.23f);
            // Leave breathing room along the curled edges and keep the start centred.
            if (x == 0 || x == 10) delta.X *= y == 0 || y == 10 ? 0 : .45f;
            if (y == 0 || y == 10) delta.Y *= .6f;
            if (i == Board.Center) delta = Vector2.Zero;
            points[i] = new Vector2(x + .5f, y + .5f) + delta;
        }
        static bool Fixed(int i) => i is Board.Center or 0 or 10 or 110 or 120;
        // Keep gold travel rings clear of the current marker wherever the player stops.
        for (int pass = 0; pass < 3; pass++)
        for (int i = 0; i < points.Length; i++)
        foreach (int j in Board.Near(i))
        {
            if (i >= j) continue;
            Vector2 d = points[j] - points[i];
            float gap = .91f - d.Length();
            if (gap <= 0) continue;
            Vector2 push = d.Normalized() * gap;
            if (!Fixed(i)) points[i] -= push * (Fixed(j) ? 1 : .5f);
            if (!Fixed(j)) points[j] += push * (Fixed(i) ? 1 : .5f);
        }
        return points;
    }

    public const int GoldGate = -4;
    public const int Boss = -1;
    public const int SecondBoss = -3;
    public const int Camp = -2;
    static WingedBoots? Boots(RunState s) => s.Players.SelectMany(p => p.Relics).OfType<WingedBoots>().FirstOrDefault(x => !x.IsUsedUp && !x.IsMelted);
    static bool HasBeads(RunState s) => s.Players.Any(p => p.Relics.Any(r => r is JuzuBracelet { IsMelted: false }));
    static bool Known(RealmMap map, bool beads, int i) => map.Board.Visible(i) ||
        beads && map.Board.Scouted(i) || map.Cell(i).Quests.Any(q => q is FurCoat { IsMelted: false });
    public record View(int Position, int Steps, int[] Path, Dictionary<int, Kind> Visible,
        Dictionary<int, int> Gates, Dictionary<int, int> Choices);

    // External controllers use the same fog and costs as the player.
    public static View? Read()
    {
        if (Mod.State is not { Map: RealmMap map } s) return null;
        var b = map.Board;
        var choices = b.Choices();
        if (s.VisitedMapCoords.Count == 0) choices = new() { [Board.Center] = 0 };
        else if (s.CurrentMapCoord == map.BossMapPoint.coord)
            choices = map.SecondBossMapPoint == null ? [] : new() { [SecondBoss] = 0 };
        else if (s.CurrentMapCoord == map.SecondBossMapPoint?.coord) choices.Clear();
        else if (s.CurrentMapCoord == map.Camp.coord) choices = new() { [Boss] = 0 };
        else
        {
            if (b.GoldExit >= 0 && s.Players.All(p => p.Gold >= Board.Fare)) choices[GoldGate] = 0;
            if (choices.Count == 0) choices[Camp] = 0;
            if (Boots(s) != null) foreach (int i in b.Flights()) choices[i] = b.Cost(i);
        }
        if (NMapScreen.Instance is not { IsOpen: true, IsTravelEnabled: true } ||
           map.Pending || map.Locked)
            choices.Clear();
        bool beads = HasBeads(s);
        return new(b.Position, b.Left, [.. b.Path],
            Enumerable.Range(0, 121).Where(i => Known(map, beads, i)).ToDictionary(i => i, i => b.Rooms[i]),
            new(b.Links), choices);
    }

    public static bool Select(int i)
    {
        if (Read()?.Choices.ContainsKey(i) != true || Mod.State is not { Map: RealmMap map } s) return false;
        var b = map.Board;
        var screen = NMapScreen.Instance!;
        var player = LocalContext.GetMe(s)!;
        var sync = RunManager.Instance.MapSelectionSynchronizer;
        GD.Print($"[SpireRoamer] act={s.CurrentActIndex + 1} from={b.Position} to={i} stepsBefore={b.Left} hp={player.Creature.CurrentHp} gold={player.Gold}");
        if (s.Players.Count == 1 && i == GoldGate)
        {
            Pay(map, s);
            Draw(screen, animateMove: true);
            return true;
        }
        if (s.Players.Count == 1 && i >= 0 && b.Rooms[i] is Kind.Empty or Kind.Gate)
        {
            Move(s, map, i);
            Draw(screen, animateMove: true);
            return true;
        }
        var point = i switch
        {
            // The occupied gate cannot be revisited, so its coordinate represents a gold vote.
            GoldGate => map.Cell(b.Position),
            SecondBoss => map.SecondBossMapPoint!,
            Boss => map.BossMapPoint,
            Camp => map.Camp,
            Board.Center => map.StartingMapPoint,
            _ => map.Cell(i)
        };
        if (s.Players.Count > 1 && sync.GetVote(player)?.coord == point.coord)
        {
            if (map.GateEvent) { map.GateEvent = false; Draw(screen); }
            return false;
        }
        map.GateEvent = false;
        map.Pending = s.Players.Count == 1;
        sync.OnLocalPlayerVotedFor(point.coord);
        return true;
    }

    // Transit is a team decision, but must not enter a room or increment the floor.
    [HarmonyPrefix, HarmonyPatch(typeof(MoveToMapCoordAction), "ExecuteAction")]
    static bool Transit(MapCoord ____destination, ref Task __result)
    {
        if (Mod.State is not { Map: RealmMap m } s || s.Players.Count < 2) return true;
        var c = ____destination;
        if (c.row is < 1 or > 11 || c.col is < 0 or > 10) return true;
        int i = (c.row - 1) * 11 + c.col;
        if (m.Board.Rooms[i] is not (Kind.Empty or Kind.Gate)) return true;
        var sync = RunManager.Instance.MapSelectionSynchronizer;
        sync.BeforeBeginningMoveToNewMapCoord();
        if (i == m.Board.Position && m.Board.GoldExit >= 0)
        {
            if (s.Players.All(p => p.Gold >= Board.Fare)) Pay(m, s);
        }
        else if (m.Board.Choices().ContainsKey(i) || Boots(s) != null && m.Board.Flights().Contains(i))
            Move(s, m, i);
        sync.OnLocationChanged(s.MapLocation);
        // Transit keeps the same native source. Reject late changes from the previous ballot.
        sync.BeforeMapGenerated();
        if (NMapScreen.Instance is { IsOpen: true } screen) Draw(screen, animateMove: true);
        __result = Task.CompletedTask;
        return false;
    }

    static void Pay(RealmMap m, RunState s)
    {
        int exit = m.Board.GoldExit;
        m.Cell(m.Board.Position).AddChildPoint(m.Cell(exit));
        m.Board.Move(exit, pay: true);
        foreach (var player in s.Players)
            _ = MegaCrit.Sts2.Core.Commands.PlayerCmd.LoseGold(Board.Fare, player, MegaCrit.Sts2.Core.Entities.Gold.GoldLossType.Spent);
        m.GateEvent = false;
        m.Flying = false;
        m.AdvanceRoutes(exit, true);
        SharePlan(s,m);
    }

    static void Move(RunState s, RealmMap m, int i)
    {
        bool fly = !m.Board.Choices().ContainsKey(i);
        m.Board.Move(i, fly);
        if (fly) Boots(s)!.TimesUsed++;
        m.GateEvent = false;
        m.Flying = false;
        m.AdvanceRoutes(i);
        SharePlan(s,m);
    }

    // Commit transit cells only when the game has accepted the next real room vote.
    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterMapCoord))]
    static bool Commit(MapCoord coord)
    {
        if (Mod.State is not { Map: RealmMap map } s) return true;
        map.Pending = false;
        if (s.VisitedMapCoords.Count == 0) return coord == map.StartingMapPoint.coord;
        var b = map.Board;
        if (coord == map.SecondBossMapPoint?.coord) return s.CurrentMapCoord == map.BossMapPoint.coord;
        if (s.CurrentMapCoord?.row >= 12 || coord.row == 0) return false;
        if (coord == map.BossMapPoint.coord) return s.CurrentMapCoord == map.Camp.coord;
        if (s.CurrentMapCoord == map.Camp.coord) return false;
        if (coord == map.Camp.coord)
        {
            if (b.Choices().Count > 0) return false;
            GD.Print($"[SpireRoamer] seed={s.Rng.StringSeed} act={s.CurrentActIndex + 1} path={string.Join(',', b.Path)} stepsLeft={b.Left}");
        }
        else
        {
            int i = (coord.row - 1) * 11 + coord.col;
            if (!b.Choices().ContainsKey(i) && (Boots(s) == null || !b.Flights().Contains(i))) return false;
            if (b.Rooms[i] is Kind.Empty or Kind.Gate) return false;
            Move(s, map, i);
        }
        foreach (int i in b.Path.Skip(s.VisitedMapCoords.Count - 1))
            if (map.Cell(i).coord != coord) s.AddVisitedMapCoord(map.Cell(i).coord);
        return true;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
    [HarmonyPriority(Priority.Last)]
    static void Show(NMapScreen __instance)
    {
        if (Mod.State?.Map is RealmMap realm)
        {
            if (realm.Board.Hard && !MapMode.ReadRules && realm.RulesPage == 0) realm.RulesPage = 1;
            var ui = NRun.Instance!.GlobalUi;
            ui.TopBar.AnimShow();
            ui.RelicInventory.ShowImmediately();
        }
        Draw(__instance);
        if (__instance.GetNodeOrNull<Control>(Id) is { } grid)
        {
            grid.Modulate = new Color(1, 1, 1, 0);
            grid.CreateTween().TweenProperty(grid, "modulate:a", 1f, .25).SetDelay(.1);
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._GuiInput))]
    static bool Scroll() => Mod.State?.Map is not RealmMap;

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), "OnDrawingToolsHotkeyPressed")]
    static bool NativeMapInput() => Mod.State?.Map is not RealmMap;

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
    static void Fade(NMapScreen __instance, bool animateOut)
    {
        if (Mod.State?.Map is RealmMap map)
        {
            map.View.Cancel();
            if (map.View.Zoom > 0 && map.View.Zoom != MapMode.Zoom) MapMode.Zoom = map.View.Zoom;
        }
        if (animateOut && __instance.IsOpen && __instance.GetNodeOrNull<Control>(Id) is { } grid)
        {
            var tween = grid.CreateTween().SetParallel();
            tween.TweenProperty(grid, "modulate:a", 0f, .15);
            tween.TweenProperty(grid, "position:y", grid.Position.Y + 200, .25)
                .SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetTravelEnabled))]
    static void Refresh(NMapScreen __instance) { if (__instance.IsOpen) Draw(__instance); }

    [HarmonyPostfix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
    static void NativeMap(NMapScreen __instance, ActMap map)
    {
        if (map is RealmMap || __instance.GetNodeOrNull<Control>(Id) is not { } old) return;
        __instance.RemoveChild(old);
        old.QueueFree();
        var paper = __instance.GetNode<Control>("TheMap");
        paper.Show();
        __instance.GetNode<Control>("%DrawingTools").Show();
        __instance.GetNode<NMapShareButton>("%ShareButton").Initialize(__instance, paper, __instance.GetNode<Control>("%MapBg"));
        var legend = __instance.GetNode<Control>("MapLegend");
        Pins.Remove(__instance);
        foreach (var item in legend.GetNode("LegendItems").GetChildren())
            item.GetNodeOrNull<Control>("RoamerPin")?.Hide();
        var row = legend.GetNode<Control>("GateLegend");
        legend.RemoveChild(row);
        row.QueueFree();
        legend.Size -= new Vector2(0, 54);
        RefreshEventLegend(legend);
    }

    static void RefreshEventLegend(Control legend)
    {
        var item = legend.GetNode<NMapLegendItem>("LegendItems/UnknownLegendItem");
        item.Call(NMapLegendItem.MethodName.SetLocalizedFields, item.Name.ToString());
    }

    // Only stamp the winning vote when native travel actually starts.
    [HarmonyPostfix, HarmonyPatch(typeof(NNormalMapPoint), nameof(NNormalMapPoint.OnSelected))]
    static void StampSelection(NNormalMapPoint __instance)
    {
        if (Mod.State?.Map is not RealmMap map ||
            NMapScreen.Instance?.GetNodeOrNull<Control>(Id + "/Clip/Paper") is not { } paper) return;
        var coord = __instance.Point.coord;
        if (coord.row is < 1 or > 11 || coord == map.Camp.coord) return;
        int cell = (coord.row - 1) * 11 + coord.col;
        var tile = paper.GetChild<Button>(cell);
        foreach (string state in new[] { "normal", "hover", "pressed", "disabled" })
            tile.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        tile.Scale = Vector2.One;
        if (paper.GetChild<Button>(map.Board.Position).GetNodeOrNull<TextureRect>("CurrentRing") is { } previous)
            previous.Modulate = new Color(1, 1, 1, .4f);
        Stamp(tile, map.View.Unit, cell, false, true);
    }

    static void Stamp(Button tile, float unit, int cell, bool past, bool animate)
    {
        static Texture2D Frame(int n) => ResourceLoader.Load<Texture2D>(
            $"res://images/atlases/compressed_atlas.sprites/map_circle_{n}.tres");
        // The visible stroke fills roughly 64% of the padded atlas frame.
        var size = Vector2.One * (unit * .75f / .64f);
        var ring = new TextureRect
        {
            Name = past ? "HistoryRing" : "CurrentRing",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Size = size, Position = (tile.Size - size) / 2, PivotOffset = size / 2,
            Rotation = cell * 2.4f, SelfModulate = new Color("231912"),
            Modulate = new Color(1, 1, 1, past ? .4f : 1),
            Texture = Frame(animate ? 0 : 4)
        };
        tile.AddChild(ring);
        if (!animate) return;
        var tween = ring.CreateTween();
        for (int frame = 1; frame <= 4; frame++)
        {
            var next = Frame(frame);
            tween.TweenCallback(Callable.From(() => ring.Texture = next)).SetDelay(1.0 / 24);
        }
    }

    static void Draw(NMapScreen screen, bool animateMove = false)
    {
        var old = screen.GetNodeOrNull<Control>(Id);
        if (animateMove && old != null && Mod.State?.Map is RealmMap activeMap &&
            activeMap.View.RefreshTransit?.Invoke() == true) return;
        if (old != null) { screen.RemoveChild(old); old.QueueFree(); }
        if (Mod.State is not { Map: RealmMap map } s) return;
        var b = map.Board;
        bool beads = HasBeads(s);
        bool Revealed(int i) => Known(map, beads, i);
        // Retain the game's animated paper, backstop, legend and back ribbon.
        foreach (string path in new[] { "TheMap", "%DrawingTools" })
            screen.GetNode<CanvasItem>(path).Hide();
        var hud = new Control { Name = Id, MouseFilter = Control.MouseFilterEnum.Ignore };
        screen.AddChild(hud);
        // Keep the grid in the native map layer, below the deck and pause screens.
        var ui = NRun.Instance!.GlobalUi;
        float top = Math.Max(88, ui.RelicInventory.GetBottomOfInventory().Y) + 8;
        hud.Position = new(0, top);
        hud.Size = screen.GetViewportRect().Size - hud.Position;
        // This rectangle frames the initial view. Let the paper scroll behind the HUD.
        var clip = new Control { Name = "Clip", Size = hud.Size - new Vector2(0,96),
            MouseFilter = Control.MouseFilterEnum.Ignore };
        hud.AddChild(clip);
        var bg = new Control { Name = "Paper", Size = hud.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        clip.AddChild(bg);
        var viewport = screen.GetViewport();
        void Resize()
        {
            if (screen.IsOpen && hud.IsInsideTree()) Draw(screen);
        }
        viewport.SizeChanged += Resize;
        hud.TreeExiting += () => viewport.SizeChanged -= Resize;
        screen.MoveChild(hud, screen.GetNode<Control>("MapLegend").GetIndex());
        float unit = Math.Min((clip.Size.Y - 118) / 11, clip.Size.X / 28);
        float left = (bg.Size.X - unit * 11) / 2;
        float margin = (clip.Size.Y - unit * 11) / 2;
        var legend = screen.GetNode<Control>("MapLegend");
        var pins = Pins.GetOrCreateValue(screen);
        if (!legend.HasNode("GateLegend"))
        {
            RefreshEventLegend(legend);
            legend.Size += new Vector2(0, 54);
            var row = new Button { Name = "GateLegend", Flat = true, ToggleMode = true, FocusMode = Control.FocusModeEnum.None,
                Position = new(46, 389), Size = new(260, 50),
                MouseFilter = Control.MouseFilterEnum.Stop, TooltipText = $"点击对端选择消耗 2 步或每人支付 {Board.Fare} 金币。\nShift + 右键点对端可规划金币传送，再点可切换支付方式。" };
            legend.AddChild(row);
            var mark = PinMark(row);
            mark.Hide();
            row.Toggled += on => mark.Visible = on;
            var template = legend.GetNode<MegaLabel>("LegendItems/EliteLegendItem/MegaLabel");
            var title = (MegaLabel)template.Duplicate();
            title.MouseFilter = Control.MouseFilterEnum.Ignore;
            row.AddChild(title);
            title.Position = template.Position;
            title.SetTextAutoSize("传送阵");
            var symbol = new Label { Text = "A", Position = new(20, -7), Size = new(64, 64),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = Control.MouseFilterEnum.Ignore };
            symbol.AddThemeFontSizeOverride("font_size", 16);
            symbol.PivotOffset = symbol.Size / 2;
            symbol.Scale = Vector2.One * 1.38f;
            symbol.AddThemeColorOverride("font_color", GateA);
            symbol.Draw += () => DrawGate(symbol, GateA);
            row.AddChild(symbol);
        }
        // The sheet has transparent padding above and below its curled edges.
        float side = unit * 14.9f;
        float paperHeight = Math.Min(side, clip.Size.Y * 1.06f);
        var origin = new Vector2((bg.Size.X - side) / 2 + unit * .16f, (clip.Size.Y - paperHeight) / 2);
        var upper = screen.GetNode<TextureRect>("%MapBg/MapTop").Texture;
        var lower = screen.GetNode<TextureRect>("%MapBg/MapBot").Texture;
        bg.Draw += () =>
        {
            foreach (var tex in new[] { upper, lower })
            {
                float h = tex.GetWidth() / 2f;
                float y = tex == upper ? 0 : tex.GetHeight() - h;
                var dest = new Rect2(origin + Vector2.Down * (tex == upper ? 0 : paperHeight / 2), new Vector2(side, paperHeight / 2));
                bg.DrawTextureRectRegion(tex, dest, new Rect2(0, y, tex.GetWidth(), h));
            }
        };
        var buttonFont = FontManager.GetSubstituteFont("zhs", FontType.Regular);
        Button Add(string text, Vector2 position, Vector2 size, string color, Action? click = null, bool tile = false, bool border = true)
        {
            var btn = new Button
            {
                Text = text,
                Position = position,
                Size = size,
                Disabled = click == null,
                FocusMode = Control.FocusModeEnum.None,
                ClipText = true
            };
            if (text.Length > 0 && buttonFont != null) btn.AddThemeFontOverride("font", buttonFont);
            btn.AddThemeFontSizeOverride("font_size", tile ? (int)(unit * .34) : 22);
            btn.AddThemeColorOverride("font_disabled_color", new Color(tile ? "49311f" : "e2eced"));
            StyleBoxFlat Style(string fill, bool hover = false)
            {
                var style = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color("ffda84") };
                style.SetCornerRadiusAll(tile ? (int)(unit * .5f) : 6);
                if (tile && click != null)
                {
                    style.BorderColor = new Color(hover ? "ffdf80" : "ffdf80cc");
                    style.SetExpandMarginAll((unit * (hover ? .82f / 1.1f : .72f) - size.X) / 2);
                }
                if (click != null && border) style.SetBorderWidthAll(2);
                return style;
            }
            if (click == null) btn.AddThemeStyleboxOverride("disabled", Style(color));
            else
            {
                btn.AddThemeStyleboxOverride("normal", Style(color));
                btn.AddThemeStyleboxOverride("pressed", Style(tile ? "81432177" : "675333"));
                btn.AddThemeStyleboxOverride("hover", Style(tile ? "ffdd8540" : "927337", hover: true));
            }
            // Selection is dispatched on release only after excluding a pan.
            if (tile) btn.ButtonMask = 0;
            if (click != null) btn.Pressed += click;
            (tile ? bg : hud).AddChild(btn);
            return btn;
        }
        var choices = Read()!.Choices;
        bool gateAvailable = b.GoldExit >= 0 && (choices.ContainsKey(b.GoldExit) || choices.ContainsKey(GoldGate));
        void GateDialog(bool open)
        {
            map.GateEvent = open;
            Draw(screen);
        }
        bool start = s.VisitedMapCoords.Count == 0;
        bool atEnd = s.VisitedMapCoords.Contains(map.Camp.coord);
        var moves = b.Choices();
        bool rescue = false;
        var icons = new Dictionary<MapPointType, Texture2D>();
        Texture2D? questTexture = null;
        Vector2 Center(int i) => new Vector2(left, margin) +
            (regularGrid ? new Vector2(i % 11 + .5f, i / 11 + .5f) : PaperPoints[i]) * unit;
        void Trail(int from, int to, Color ink, float thickness)
        {
            // Use the same strokes in either direction when tracing a route.
            if (from > to) (from, to) = (to, from);
            var a = Center(from);
            var d = Center(to) - a;
            if (regularGrid)
            {
                bg.DrawDashedLine(a + d * .245f, a + d * .755f, ink, unit * thickness, unit * .073f);
                return;
            }
            float length = d.Length() / unit;
            var normal = d.Normalized().Orthogonal() * unit;
            var pen = new Random(1171 * from + to);
            float bend = (pen.NextSingle() - .5f) * .15f;
            Vector2 Point(float t) => a + d * t + normal * (4 * t * (1 - t) * bend);
            float Gap(int i) => Revealed(i) && b.Rooms[i] != Kind.Empty ? .245f : .155f;
            float start = Gap(from) / length, end = 1 - Gap(to) / length;
            int count = Math.Max(2, Mathf.RoundToInt((end - start) * length / .16f));
            float step = (end - start) / count;
            for (int n = 0; n < count; n++)
            {
                float t = start + step * (n + pen.NextSingle() * .18f);
                float size = step * (.36f + pen.NextSingle() * .22f);
                bg.DrawLine(Point(t), Point(t + size), ink, unit * thickness * (.82f + pen.NextSingle() * .36f), true);
            }
        }
        bg.Draw += () =>
        {
            // Short ink strokes leave the paper visible between adjacent rooms.
            for (int i = 0; i < 121; i++)
            {
                var c = Center(i);
                var faint = new Color("56371d58");
                if (i % 11 < 10) Trail(i, i + 1, faint, .023f);
                if (i < 110) Trail(i, i + 11, faint, .023f);
                if (!Revealed(i))
                    bg.DrawArc(c, unit * (regularGrid ? .074f : .074f + .012f * Mathf.Sin(i * 13f)), i, i + (regularGrid ? Mathf.Tau : 5.65f), 24, new Color("5e402775"), unit * .029f, true);
                else if (i != b.Position && !b.Path.Contains(i) && b.Rooms[i] == Kind.Empty)
                    bg.DrawCircle(c, unit * .048f, new Color("50331c88"));
            }
            void Trace(int from, IEnumerable<int> cells, Color ink)
            {
                foreach (int to in cells)
                {
                    if (Board.Near(from).Contains(to)) Trail(from, to, ink, .045f);
                    from = to;
                }
            }
            Trace(Board.Center, b.Path, new Color("583522"));
            DrawPlans(bg, s, map, Center, unit);
        };
        // Number actual visits and planned visits separately. A transfer keeps its entrance number.
        int mine = s.GetPlayerSlotIndex(LocalContext.GetMe(s)!);
        var ownInk = Tint(s,mine);
        var tiles = new Button[b.Rooms.Length];
        var marks = new Dictionary<int, (int Number, int Before, int After, bool Paid, bool Dim, Action Clear)>();
        var badges = new int[b.Rooms.Length];
        void NumberRoute(List<int> cells, int from)
        {
            int number = 0;
            foreach (int to in cells)
            {
                badges[to] = b.Links.TryGetValue(from, out int exit) && exit == to
                    ? badges[from] : ++number;
                from = to;
            }
        }
        NumberRoute(b.Path, Board.Center);
        for (int i = 0; i < 121; i++) BuildTile(i, animateMove);
        void BuildTile(int i, bool animate)
        {
            int cell = i;
            var kind = b.Rooms[i];
            int visit = b.Path.IndexOf(i);
            bool current = !start && !atEnd && i == b.Position;
            bool past = !current && (visit >= 0 || !start && i == Board.Center);
            bool shown = i != Board.Center && Revealed(i);
            bool flight = choices.ContainsKey(i) && !moves.ContainsKey(i) && !start;
            bool active = start ? i == Board.Center && choices.ContainsKey(i) : (choices.ContainsKey(i) && (!flight || map.Flying) || gateAvailable && i == b.GoldExit);
            string color = active ? "ffdb7326" : "00000000";
            if (active && flight) color = "5d408a88";
            map.View.Centers[i] = Center(i);
            var btn = tiles[i] = Add("", map.View.Centers[i] - Vector2.One * ((unit - 4) / 2), Vector2.One * (unit - 4), color, active ? () => { if (cell == b.GoldExit) GateDialog(true); else Select(cell); } : null, true);
            if (!active && !shown && i != b.Position) btn.MouseFilter = Control.MouseFilterEnum.Ignore;
            if (i == Board.Center)
            {
                btn.MouseFilter = Control.MouseFilterEnum.Stop;
                btn.TooltipText = start ? "进入起始房" : "起点";
                btn.Draw += () => DrawCompass(btn, start || current || rescue);
            }
            if (current || past) Stamp(btn, unit, cell, past, current && animate);
            if (active && kind != Kind.Gate)
            {
                Tween? hover = null;
                void Zoom(float scale)
                {
                    hover?.Kill();
                    hover = btn.CreateTween().SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
                    hover.TweenProperty(btn, "scale", Vector2.One * scale, .16);
                }
                btn.PivotOffset = btn.Size / 2;
                btn.MouseEntered += () => Zoom(1.1f);
                btn.MouseExited += () => Zoom(1);
            }
            if (shown)
            {
                btn.TooltipText = Names[(int)kind];
                if (kind == Kind.Gate)
                {
                    bool a = b.Links.Keys.Take(2).Contains(i);
                    btn.Text = a ? "A" : "B";
                    btn.AddThemeFontSizeOverride("font_size", (int)(unit * .22f));
                    var ink = a ? GateA : GateB;
                    if (past) ink.A = .62f;
                    btn.AddThemeColorOverride("font_disabled_color", ink);
                    btn.Draw += () => DrawGate(btn, ink);
                    var key = legend.GetNode<Button>("GateLegend");
                    btn.PivotOffset = btn.Size / 2;
                    Tween? zoom = null;
                    bool overKey = key.IsHovered(), overTile = false;
                    float Scale() => key.ButtonPressed || overKey ? 1.4f : active && overTile ? 1.1f : 1;
                    void RefreshGate()
                    {
                        zoom?.Kill();
                        zoom = btn.CreateTween();
                        zoom.TweenProperty(btn, "scale", Vector2.One * Scale(), .16);
                    }
                    void EnterKey() { overKey = true; RefreshGate(); }
                    void ExitKey() { overKey = false; RefreshGate(); }
                    void ToggleGate(bool _) => RefreshGate();
                    void Bind()
                    {
                        btn.Scale = Vector2.One * Scale();
                        key.MouseEntered += EnterKey;
                        key.MouseExited += ExitKey;
                        key.Toggled += ToggleGate;
                    }
                    btn.MouseEntered += () => { overTile = true; RefreshGate(); };
                    btn.MouseExited += () => { overTile = false; RefreshGate(); };
                    Bind();
                    btn.TreeEntered += Bind;
                    btn.TreeExiting += () =>
                    {
                        key.MouseEntered -= EnterKey;
                        key.MouseExited -= ExitKey;
                        key.Toggled -= ToggleGate;
                    };
                }
                else if (kind != Kind.Empty)
                {
                    var type = map.Cell(i).PointType;
                    if (!icons.TryGetValue(type, out var texture))
                    {
                        string path = NNormalMapPoint.IconPath(NNormalMapPoint.IconName(type));
                        icons[type] = texture = ResourceLoader.Load<Texture2D>(path);
                    }
                    // Ignore the atlas region's native minimum before assigning the texture.
                    var icon = new TextureRect
                    {
                        Name = "RoomIcon",
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                        Texture = texture,
                        MouseFilter = Control.MouseFilterEnum.Ignore
                    };
                    if (past) icon.SelfModulate = new Color(1, 1, 1, .62f);
                    else if (!b.Visible(i) && beads && b.Scouted(i))
                    {
                        icon.SelfModulate = new Color(1, 1, 1, .62f);
                        btn.TooltipText += "（佛珠侦察）";
                    }
                    if (map.Cell(i).Quests.OfType<FurCoat>().FirstOrDefault(c => !c.IsMelted) is { } coat)
                    {
                        btn.TooltipText += " · " + coat.Title.GetFormattedText();
                        questTexture ??= screen.GetNode<Control>("TheMap/Points").GetChildren()
                            .OfType<NNormalMapPoint>().First(n => !n.IsQueuedForDeletion()).GetNode<TextureRect>("%QuestIcon").Texture;
                        var mark = new TextureRect
                        {
                            Name = "QuestIcon",
                            Texture = questTexture,
                            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                            MouseFilter = Control.MouseFilterEnum.Ignore
                        };
                        icon.AddChild(mark);
                        // Native QuestIcon is 48×48 at (+52, -4) relative to the 96×96 room icon.
                        mark.SetAnchorAndOffset(Side.Right, 100f / 96, 0);
                        mark.SetAnchorAndOffset(Side.Bottom, 44f / 96, 0);
                        mark.SetAnchorAndOffset(Side.Left, 52f / 96, 0);
                        mark.SetAnchorAndOffset(Side.Top, -4f / 96, 0);
                    }
                    btn.AddChild(icon);
                    icon.PivotOffset = btn.Size * .34f;
                    if (pins.Contains(type)) icon.Scale = Vector2.One * 1.4f;
                    Tween? highlight = null;
                    void Highlight(MapPointType selected)
                    {
                        highlight?.Kill();
                        highlight = icon.CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
                        highlight.TweenProperty(icon, "scale", Vector2.One * (selected == type || pins.Contains(type) ? 1.4f : 1), .18);
                    }
                    screen.PointTypeHighlighted += Highlight;
                    icon.TreeEntered += () => screen.PointTypeHighlighted += Highlight;
                    icon.TreeExiting += () => screen.PointTypeHighlighted -= Highlight;
                    icon.SetAnchorAndOffset(Side.Right, .84f, 0);
                    icon.SetAnchorAndOffset(Side.Bottom, .84f, 0);
                    icon.SetAnchorAndOffset(Side.Left, .16f, 0);
                    icon.SetAnchorAndOffset(Side.Top, .16f, 0);
                }
            }
            if (current && !start) btn.TooltipText = shown ? $"当前位置 · {btn.TooltipText}" : "当前位置";
            if (badges[i] > 0) Badge(btn, badges[i].ToString(), false);
            if (b.Hard && shown && kind == Kind.Chest)
                btn.TooltipText += " · 进入宝箱需要 2 步";
            else if (active && i == b.GoldExit) Badge(btn, "传", true).Name = "GateCost";
            else if (active && choices[i] == 2) Badge(btn, "-2", true);
            if (shown && b.Hidden.Contains(i))
            {
                var star = Badge(btn, "*", true);
                if (b.Hard && kind is Kind.Chest or Kind.Elite) star.Position = new(btn.Size.X * .68f, 0);
            }
            if (b.Hard && shown && beads && b.InSight(i) && kind is Kind.Battle or Kind.Elite)
                Scout(btn, map, i);
        }
        // Only replace markers whose route number, cost or emphasis changed.
        static StyleBoxFlat Fill(Button btn) => (StyleBoxFlat)btn.GetThemeStylebox(btn.Disabled ? "disabled" : "normal");
        var home = tiles[Board.Center];
        var homeColor = Fill(home).BgColor;
        var homeTip = home.TooltipText;
        void UpdateTiles()
        {
            rescue = map.Plan.AtRescue;
            if (!start && b.Position != Board.Center)
            {
                Fill(home).BgColor = rescue ? new Color("00897665") : homeColor;
                home.TooltipText = rescue ? "起点 · 可从未访问的邻格继续" : homeTip;
                home.QueueRedraw();
            }
            bool dim = map.View.Focus >= 0 && map.View.Focus != mine;
            var plan = map.Plan;
            NumberRoute(plan.Cells, b.Position);
            foreach (int i in marks.Keys.Except(plan.Cells).ToArray())
            {
                marks[i].Clear();
                marks.Remove(i);
            }
            for (int step = 0; step < plan.Cells.Count; step++)
            {
                int i = plan.Cells[step];
                int before = step == 0 ? b.Left : plan.Remaining[step - 1];
                int after = plan.Remaining[step];
                bool paid = plan.Paid.Contains(i);
                if (marks.TryGetValue(i, out var old))
                {
                    if (old.Number == badges[i] && old.Before == before && old.After == after &&
                        old.Paid == paid && old.Dim == dim) continue;
                    old.Clear();
                }
                var btn = tiles[i];
                var fill = Fill(btn);
                var original = fill.BgColor;
                string tip = btn.TooltipText;
                fill.BgColor = new Color(ownInk, dim ? 22 / 255f : 112 / 255f);
                var number = Badge(btn, badges[i].ToString(), false);
                number.AddThemeColorOverride("font_color", ownInk.Lightened(.78f));
                number.AddThemeFontSizeOverride("font_size", (int)(unit * .27f));
                if (dim) number.Modulate = new Color(1,1,1,.25f);
                Label? tag = null;
                Label? fare = null;
                Label? gate = null;
                if (paid)
                {
                    gate = btn.GetNodeOrNull<Label>("GateCost");
                    gate?.Hide();
                    fare = Badge(btn, "金", true);
                }
                if (b.Hard)
                {
                    bool shown = Revealed(i);
                    var kind = b.Rooms[i];
                    bool danger = before > 10 && after <= 10;
                    bool enhanced = after <= 10 && shown && kind is Kind.Battle or Kind.Elite;
                    if (before <= 0 || after < 0 || danger || enhanced)
                    {
                        string marker = before <= 0 || after < 0 ? "超支" : danger ? "危险" : "强化";
                        tag = Badge(btn, marker, false);
                        tag.Position = new(0, btn.Size.Y * .68f);
                        tag.AddThemeFontSizeOverride("font_size", (int)(unit * .23f));
                        tag.AddThemeColorOverride("font_color", new Color("ff957c"));
                        btn.TooltipText += danger ? " · 危险阶段开始" : "";
                        if (enhanced) btn.TooltipText += " · 预计强化";
                    }
                }
                marks[i] = (badges[i], before, after, paid, dim, () =>
                {
                    fill.BgColor = original;
                    btn.TooltipText = tip;
                    number.Free();
                    tag?.Free();
                    fare?.Free();
                    gate?.Show();
                });
            }
        }
        // The final rooms sit on a separate slip tucked under the square sheet.
        var exits = new Dictionary<int, Button>();
        float radius = unit * .78f;
        var firstBoss = new Vector2(bg.Size.X / 2 + unit * 6.42f + radius * 1.6f, margin + radius * 1.8f);
        bool twice = map.SecondBossMapPoint != null;
        var camp = firstBoss + Vector2.Down * radius * 3.1f;
        if (twice) camp.Y += radius * 2.9f;
        // On narrow screens the legend fits below the boss portrait and camp.
        float legendX = bg.Size.X * .8f;
        float legendY = legend.Position.Y;
        if (legendX < firstBoss.X + radius * 1.6f)
            legendY = Math.Max(legendY, top + camp.Y + radius * 1.35f);
        var oldPosition = legend.Position;
        var oldScale = legend.Scale;
        legend.Position = new(legendX, legendY);
        legend.Scale = Vector2.One * Math.Min(1, Math.Min((bg.Size.X - legendX - 12) / legend.Size.X,
            (top + clip.Size.Y - legendY) / legend.Size.Y));
        hud.TreeExiting += () =>
        {
            legend.Position = oldPosition;
            legend.Scale = oldScale;
        };
        bool warning = b.Hard && b.Left == 11 && !atEnd;
        if (warning || b.Danger) FlameBorder(bg, new Rect2(origin, new Vector2(side, paperHeight)), upper, lower, b.Danger);
        var slip = new Control
        {
            Position = firstBoss - new Vector2(2.9f, 1.7f) * radius,
            Size = new Vector2(4.7f, twice ? 9.25f : 6.35f) * radius,
            MouseFilter = Control.MouseFilterEnum.Ignore, ShowBehindParent = true
        };
        slip.Name = "BossPaper";
        bg.AddChild(slip);
        if (warning || b.Danger)
            FlameBorder(slip, new Rect2(Vector2.Zero, slip.Size), upper, lower, b.Danger, .36f);
        slip.Draw += () =>
        {
            foreach (var tex in new[] { upper, lower })
            {
                float h = tex.GetWidth() * .5f;
                slip.DrawTextureRectRegion(tex, new Rect2(0, tex == upper ? 0 : slip.Size.Y / 2,
                    slip.Size.X, slip.Size.Y / 2), new Rect2(0, tex == upper ? 0 : tex.GetHeight() - h, tex.GetWidth(), h));
            }
        };
        void FinalRoom(int id, MapPoint point, Vector2 pos, string title, Control art, float scale)
        {
            bool enabled = choices.ContainsKey(id);
            bool done = s.VisitedMapCoords.Contains(point.coord);
            var node = Add("", pos - Vector2.One * radius, Vector2.One * radius * 2, "00000000",
                enabled ? () => Select(id) : null, true);
            exits[id] = node;
            node.Name = id == Camp ? "FinalCamp" : id == Boss ? "Boss" : "SecondBoss";
            node.TooltipText = title + (done ? " · 已访问" : enabled ? " · 点击进入" : "");
            node.PivotOffset = node.Size / 2;
            foreach (string style in new[] { "normal", "hover", "pressed", "disabled" })
                node.AddThemeStyleboxOverride(style, new StyleBoxEmpty());
            var icon = new Control { Size = node.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
            node.AddChild(icon);
            icon.AddChild(art);
            art.MouseFilter = Control.MouseFilterEnum.Ignore;
            art.FocusMode = Control.FocusModeEnum.None;
            art.PivotOffset = art.Size / 2;
            art.Position = (node.Size - art.Size) / 2;
            art.Scale = Vector2.One * (node.Size.X * scale / art.Size.X);
            icon.Modulate = new Color(1, 1, 1, done ? .5f : id == Camp && !enabled ? .52f : 1);
            float progress = enabled ? 0 : 1;
            node.Draw += () =>
            {
                var c = node.Size / 2;
                if (id != Camp)
                    for (int n = 0; n < 4; n++)
                    {
                        var a = c + new Vector2(Mathf.Sin(n * 1.2f) * .055f, 1.94f - n * .22f) * radius;
                        node.DrawLine(a, a + Vector2.Up * radius * .13f,
                            new Color(done || enabled && n < progress * 4 ? "763222" : "58352270"), 3, true);
                    }
                if (enabled)
                {
                    node.DrawCircle(c, radius, new Color("ffdd7755"));
                    node.DrawArc(c, radius, -.5f, -.5f + 6.6f * progress, 48, new Color("81291b"), 3, true);
                    node.DrawArc(c + new Vector2(2,-1), radius * .94f, 2, 2 + 4 * progress, 32, new Color("81291b"), 2, true);
                }
                if (done) node.DrawLine(c + new Vector2(-.7f,.7f)*radius, c + new Vector2(.7f,-.7f)*radius, new Color("67251e"), 3, true);
            };
            if (enabled)
            {
                icon.Modulate = new Color(1,1,1,.55f);
                var reveal = node.CreateTween();
                reveal.TweenMethod(Callable.From<float>(t => { progress = t; node.QueueRedraw(); }), 0f, 1f, .42);
                reveal.Parallel().TweenProperty(icon, "modulate:a", 1f, .3);
                reveal.Parallel().TweenProperty(node, "scale", Vector2.One * 1.1f, .32);
                reveal.TweenProperty(node, "scale", Vector2.One, .18);
            }
            Tween? zoom = null;
            void Hover(float amount)
            {
                zoom?.Kill();
                zoom = icon.CreateTween().SetTrans(Tween.TransitionType.Sine);
                zoom.TweenProperty(icon, "scale", Vector2.One * amount, .14);
            }
            node.MouseEntered += () => Hover(1.1f);
            node.MouseExited += () => Hover(1);
            icon.PivotOffset = icon.Size / 2;
        }
        var fire = new TextureRect
        {
            Texture = ResourceLoader.Load<Texture2D>(NNormalMapPoint.IconPath(NNormalMapPoint.IconName(MapPointType.RestSite))),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Size = Vector2.One * 100,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        FinalRoom(Camp, map.Camp, camp, "首领前休息 · 探索结束后开放，不消耗步数", fire, .68f);
        void Portrait(int id, MapPoint point, Vector2 pos, MegaCrit.Sts2.Core.Models.EncounterModel encounter)
        {
            var portrait = NBossMapPoint.Create(point, screen, encounter, s);
            FinalRoom(id, point, pos, (id == SecondBoss ? "第二首领 · " : "首领 · ") +
                encounter.Title.GetFormattedText(), portrait, .86f);
            // This paper stays warm across acts. Tint only our copy of the map illustration.
            var ink = new Color(choices.ContainsKey(id) ? "422016" : "583825");
            var paper = new Color("b69770");
            if (encounter.BossNodeSpineResource != null)
            {
                var sprite = new MegaCrit.Sts2.Core.Bindings.MegaSpine.MegaSprite(portrait.GetNode<Node2D>("%SpineSprite"));
                var material = (ShaderMaterial)sprite.GetNormalMaterial()!.Duplicate();
                material.SetShaderParameter("black_layer_color", ink);
                material.SetShaderParameter("map_color", paper);
                sprite.SetNormalMaterial(material);
            }
            else
            {
                portrait.GetNode<TextureRect>("%PlaceholderImage").SelfModulate = ink;
                portrait.GetNode<TextureRect>("%PlaceholderOutline").SelfModulate = paper;
            }
            foreach (var child in portrait.FindChildren("*", "Control", true, false).OfType<Control>())
                child.MouseFilter = Control.MouseFilterEnum.Ignore;
        }
        Portrait(Boss, map.BossMapPoint, twice ? camp - Vector2.Down * radius * 3.1f : firstBoss, s.Act.BossEncounter);
        if (map.SecondBossMapPoint is { } second) Portrait(SecondBoss, second, firstBoss, s.Act.SecondBossEncounter!);
        var view = map.View;
        int location = !atEnd ? b.Position : s.CurrentMapCoord == map.Camp.coord ? Camp :
            s.CurrentMapCoord == map.BossMapPoint.coord ? Boss : SecondBoss;
        view.Attach(bg, unit, location, atEnd ? exits[location].GetRect().GetCenter() : Center(b.Position));
        AddTools(hud, s, map, screen, Add);
        // Keep planning controls where the native drawing tools normally sit.
        float toolWidth = Math.Min(108, (left - 48) / 3.4f);
        float toolY = bg.Size.Y - 89;
        void Trim(int count)
        {
            map.Plan.Reset(count);
            SharePlan(s,map);
            view.UpdatePlan();
        }
        var undo = Add("撤回", new(28, toolY), new(toolWidth, 48), "14212bd9",
            () => Trim(map.Plan.Cells.Count - 1), border: false);
        var clear = Add("清规划", new(32 + toolWidth, toolY), new(toolWidth, 48), "14212bd9",
            () => Trim(0), border: false);
        var layout = Add(regularGrid ? "手绘布局" : "规则布局", new(36 + 2 * toolWidth, toolY),
            new(1.4f * toolWidth, 48), "14212bd9", () =>
            {
                regularGrid = !regularGrid;
                Draw(screen);
            }, border: false);
        layout.TooltipText = $"切换到{layout.Text}，保留已规划路线";
        undo.TooltipText = "撤回最后一步规划";
        clear.TooltipText = "只清空当前路线，保留另一条方案";
        foreach (var tool in new[] { undo, clear })
        {
            tool.AddThemeColorOverride("font_disabled_color", new Color("859197"));
            tool.AddThemeStyleboxOverride("disabled", tool.GetThemeStylebox("normal"));
        }
        var footer = new List<Button>();
        Route? footerRoute = null;
        string Title(Route route, string name) => route.OverBudget ? $"{name} 超出预算" : route.Cells.Count > 0
            ? $"{name} 余 {route.Preview.Left} 步" : route == map.Plan ? $"{name} 待规划" : $"复制到 {name}";
        string Tip(Route route, string name) => route.Cells.Count == 0
            ? route == map.Plan ? "右键画路线" : $"将当前路线存为方案 {name}，可从任意岔路改画。原方案会保留。"
            : (route == map.Plan ? $"当前方案 {name}" : $"点击切换到方案 {name}") + "\n" + RouteText(s, map, route);
        void UpdatePlan()
        {
            UpdateTiles();
            bg.QueueRedraw();
            RefreshSummary(s, map);
            undo.Disabled = clear.Disabled = map.Plan.Cells.Count == 0;
            bool comparing = map.Routes.Any(r => r.Cells.Count > 0);
            if (comparing && footerRoute == map.Plan)
            {
                int index = map.Plan == map.Routes[0] ? 0 : 1;
                string name = index == 0 ? "A" : "B";
                footer[index + 1].Text = Title(map.Plan, name);
                footer[index + 1].TooltipText = Tip(map.Plan, name);
                return;
            }
            footerRoute = comparing ? map.Plan : null;
            foreach (var item in footer)
            {
                hud.RemoveChild(item);
                item.QueueFree();
            }
            footer.Clear();
            var actions = new List<(string text, string color, Action? run)>();
            string stepLabel = b.Danger ? $"危险阶段 · {b.Left} 步" : warning ? "危险将至 · 11 步" : $"剩余 {b.Left} 步";
            actions.Add((stepLabel, b.Danger ? "53191a" : warning ? "593719" : "213346", null));
            if (comparing)
            {
                foreach (var route in map.Routes)
                {
                    string name = route == map.Routes[0] ? "A" : "B";
                    bool selected = route == map.Plan;
                    actions.Add((Title(route, name), selected ? "145650" : "273641", selected ? null : () =>
                    {
                        map.SelectRoute(route);
                        SharePlan(s, map);
                        UpdatePlan();
                    }));
                }
            }
            if (Boots(s) is { } boots && !start && choices.Keys.Any(i => i >= 0 && !moves.ContainsKey(i)))
            {
                var owner = s.Players.Count > 1 ? $"P{s.GetPlayerSlotIndex(boots.Owner) + 1} " : "";
                actions.Add((map.Flying ? "取消飞行" : $"{owner}飞鞋 × {boots.DisplayAmount}", "5d408a", () => { map.Flying = !map.Flying; Draw(screen); }));
            }
            if (gateAvailable) actions.Add(("使用传送阵", "815019", () => GateDialog(true)));
            float width = Math.Min(comparing ? 174 : 220, (bg.Size.X - 2 * (44 + 3.4f * toolWidth)) / actions.Count);
            for (int j = 0; j < actions.Count; j++)
            {
                var a = actions[j];
                var button = Add(a.text, new((bg.Size.X - width * actions.Count) / 2 + j * width + 4, bg.Size.Y - 91), new(width - 8, 45), a.color, a.run);
                footer.Add(button);
                if (width < 150) button.AddThemeFontSizeOverride("font_size", Math.Min(18, (int)((width - 22) / 5)));
                if (j == 0 && (warning || b.Danger))
                {
                    button.AddThemeColorOverride("font_disabled_color", new Color(warning ? "ffcf78" : "ff9084"));
                    button.AddThemeFontSizeOverride("font_size", Math.Min(21, (int)((width - 16) / 8)));
                }
                if (comparing && j is 1 or 2)
                {
                    var route = map.Routes[j - 1];
                    string name = j == 1 ? "A" : "B";
                    button.Name = "Route" + name;
                    if (route == map.Plan)
                    {
                        var selected = (StyleBoxFlat)button.GetThemeStylebox("disabled");
                        selected.SetBorderWidthAll(2);
                        selected.BorderColor = new Color("80e3c6");
                    }
                    else ((StyleBoxFlat)button.GetThemeStylebox("normal")).BorderColor = new Color("637d90");
                    button.TooltipText = Tip(route, name);
                }
                if (a.text.Contains("飞鞋") || a.text == "取消飞行")
                    button.TooltipText = b.Hard ? "沿已走路线免费折返。消耗 1 次飞鞋和目标房间的步数（宝箱 2 步，其余 1 步）。" : "沿已走路线免费折返。进入沿途相邻的新格消耗 1 步和 1 次飞鞋。";
            }
        }
        view.UpdatePlan = UpdatePlan;
        var voteTargets = new List<Control>();
        void ClearDots()
        {
            foreach (var target in voteTargets) target.GetNode<Control>("Voters").Free();
            voteTargets.Clear();
        }
        void UpdateVotes()
        {
            ClearDots();
            foreach (var group in map.Votes.GroupBy(v => v.Coord == map.Cell(b.Position).coord && b.GoldExit >= 0
                ? map.Cell(b.GoldExit).coord : v.Coord))
            {
                var c = group.Key;
                var target = c == map.Camp.coord ? exits[Camp] : c == map.BossMapPoint.coord ? exits[Boss] :
                    c == map.SecondBossMapPoint?.coord ? exits[SecondBoss] :
                    bg.GetChild<Button>(c.row == 0 ? Board.Center : (c.row - 1) * 11 + c.col);
                Dots(target, s, group.Select(v => v.Slot), unit);
                voteTargets.Add(target);
            }
        }
        if (s.Players.Count > 1) UpdateVotes();
        bool dialog = map.GateEvent;
        bool danger = b.Danger;
        view.RefreshVotes = () =>
        {
            // A locked vote changes which buttons can be selected.
            if (map.Locked || dialog || map.GateEvent || !hud.IsInsideTree()) return false;
            UpdateVotes();
            RefreshSummary(s, map);
            return true;
        };
        view.RefreshTransit = () =>
        {
            // Only a change of phase needs a new boss panel or paper effects.
            if (start || atEnd || dialog || !hud.IsInsideTree() || b.Danger != danger ||
                warning != (b.Hard && b.Left == 11) || view.Location == b.Position) return false;
            var next = Read()!.Choices;
            if (next.ContainsKey(Camp)) return false;

            foreach (var mark in marks.Values) mark.Clear();
            marks.Clear();
            Array.Clear(badges);
            NumberRoute(b.Path, Board.Center);
            var changed = new HashSet<int> { view.Location, b.Position };
            changed.UnionWith(choices.Keys);
            changed.UnionWith(next.Keys);
            changed.UnionWith(Board.Near(b.Position));
            if (beads)
                foreach (int near in Board.Near(b.Position)) changed.UnionWith(Board.Near(near));
            choices = next;
            moves = b.Choices();
            gateAvailable = b.GoldExit >= 0 && (choices.ContainsKey(b.GoldExit) || choices.ContainsKey(GoldGate));
            ClearDots();
            foreach (int i in changed)
            {
                if (i < 0 || i >= tiles.Length) continue;
                var previous = tiles[i];
                bg.RemoveChild(previous);
                previous.QueueFree();
                BuildTile(i, true);
                bg.MoveChild(tiles[i], i);
            }
            if (changed.Contains(Board.Center))
            {
                home = tiles[Board.Center];
                homeColor = Fill(home).BgColor;
                homeTip = home.TooltipText;
            }
            view.Follow(b.Position, Center(b.Position));
            footerRoute = null;
            UpdatePlan();
            return true;
        };
        var rules = new Label
        {
            Name = "RouteSummary",
            Position = new(0, bg.Size.Y - 41),
            Size = new(bg.Size.X, 36),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        rules.AddThemeConstantOverride("outline_size", 6);
        rules.AddThemeColorOverride("font_outline_color", new Color("211609"));
        hud.AddChild(rules);
        UpdatePlan();

        if (b.Hard)
        {
            Add("困难规则", new(28, toolY - 106), new(134, 44), "713528",
                () => { map.RulesPage = 1; Draw(screen); }, border: false).Name = "HardRules";
            if (map.RulesPage != 0) Rules(hud, map, screen);
        }
        if (map.GateEvent && gateAvailable)
        {
            var shade = new ColorRect { Size = bg.Size, Color = new Color("100d0ac9"), Name = "GateEvent" };
            hud.AddChild(shade);
            var mid = bg.Size / 2;
            var box = new Vector2(Math.Min(520, bg.Size.X * .8f), 56);
            var dialogTop = mid - new Vector2(box.X / 2, 143);
            bool team = s.Players.Count > 1;
            int exit = b.GoldExit;
            bool steps = choices.ContainsKey(exit), gold = choices.ContainsKey(GoldGate);
            string letter = b.Links.Keys.Take(2).Contains(exit) ? "A" : "B";
            Add($"传送阵 {letter}   ·   选择{(team ? "全队" : "")}通行代价", dialogTop, box, "30241a");
            Add((steps ? "消耗 2 步" : "步数不足 2 步"), dialogTop + new Vector2(0, 70), box,
                steps ? "235755" : "453e36", steps ? () => Select(exit) : null).Name = "GateSteps";
            string fare = team ? $"每人支付 {Board.Fare} 金币" : $"支付 {Board.Fare} 金币";
            Add((gold ? fare + "   ·   不耗步数" : team ? $"有队员不足 {Board.Fare} 金币" : $"不足 {Board.Fare} 金币"),
                dialogTop + new Vector2(0, 136), box, gold ? "80501d" : "453e36", gold ? () => Select(GoldGate) : null).Name = "GateGold";
            if (team)
            {
                Dots(hud.GetNode<Button>("GateSteps"), s, map.Votes.Where(v => v.Coord == map.Cell(exit).coord).Select(v => v.Slot), 88, true);
                Dots(hud.GetNode<Button>("GateGold"), s, map.Votes.Where(v => v.Coord == map.Cell(b.Position).coord).Select(v => v.Slot), 88, true);
            }
            Add("返回地图", dialogTop + new Vector2(0, 218), box, "36302a", () => GateDialog(false)).Name = "GateCancel";
        }

        // Native sharing temporarily reparents and resizes the map in a SubViewport.
        var panelSize = bg.Size;
        float header = ui.RelicInventory.GetBottomOfInventory().Y;
        var bounds = new Control
        {
            Position = origin + Vector2.Down * header,
            Size = new(side, paperHeight - header),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        bg.AddChild(bounds);
        bg.TreeEntered += () =>
        {
            bg.Size = panelSize;
            bool sharing = bg.GetParent() != clip;
            if (sharing) { bg.Scale = Vector2.One; bg.Position = -origin; }
            else view.Apply();
            // Keep the 121 rooms and their route badges, omit the toolbar.
            foreach (var control in bg.GetChildren().OfType<Control>().Skip(121))
                control.Visible = !sharing || control == view.Ink;
        };
        screen.GetNode<NMapShareButton>("%ShareButton").Initialize(screen, bg, bounds);
    }

    static void DrawCompass(Button button, bool bright)
    {
        var c = button.Size / 2;
        float r = c.X * .48f;
        var ink = new Color(bright ? "512817" : "583522bb");
        button.DrawArc(c, r * .64f, -.2f, 6.2f, 40, ink, 1.6f, true);
        for (int i = 0; i < 4; i++)
        {
            var dir = Vector2.Up.Rotated(i * Mathf.Pi / 2 - .12f);
            var tip = c + dir * r;
            var basePoint = c + dir * r * .2f;
            var wing = dir.Orthogonal() * r * .2f;
            button.DrawColoredPolygon([c, basePoint + wing, tip], ink);
            button.DrawPolyline([tip, basePoint - wing, c], ink, 1.4f, true);
        }
        button.DrawCircle(c, r * .11f, ink);
    }

    static Label Badge(Button btn, string text, bool right)
    {
        float side = btn.Size.X * .36f;
        var tag = new Label
        {
            Text = text,
            Position = new(right ? btn.Size.X - side : 1, right ? btn.Size.Y - side : 1),
            Size = Vector2.One * side,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        tag.AddThemeFontSizeOverride("font_size", (int)(side * .7f));
        tag.AddThemeConstantOverride("outline_size", 4);
        tag.AddThemeColorOverride("font_outline_color", new Color("101923"));
        btn.AddChild(tag);
        return tag;
    }

    static void DrawGate(Control btn, Color ink)
    {
        var c = btn.Size / 2;
        float r = c.X * .39f;
        foreach (float f in new[] { 1f, .72f }) btn.DrawArc(c, r * f, 0, Mathf.Tau, 48, ink, 1.5f, true);
        for (int j = 0; j < 8; j++)
        {
            var dir = Vector2.Up.Rotated(j * Mathf.Tau / 8);
            btn.DrawLine(c + dir * r * .72f, c + dir * r, ink, 1.5f, true);
            if (j % 2 == 0) btn.DrawCircle(c + dir * r, 1.25f, ink);
        }
    }
}
