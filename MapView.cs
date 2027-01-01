using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

enum Gesture { None, Click, Pan, Plan, Pen, Eraser }

sealed class MapView
{
    // 1920×1080, 162 header, 96 footer, 64 pixels per room at 100%.
    internal static readonly Vector2 Half = new Vector2(1920, 822) / (2 * 64 * .8f);
    internal Control Paper = null!, Ink = null!, Cursor = null!;
    internal Vector2 Center, Pan, Press, Last;
    internal float Unit, Zoom;
    internal int Focus = -1, Location = int.MinValue;
    internal Gesture Tool, Drag;
    internal MouseButton Button;
    internal bool Allowed;
    internal readonly Vector2[] Centers = new Vector2[121];
    internal Action UpdatePlan = null!;
    internal Func<bool>? RefreshTransit, RefreshVotes;
    internal readonly Dictionary<int, int[]> Plans = [];
    internal readonly HashSet<int> Hidden = [];
    internal readonly List<(int Slot, Control Face)> Faces = [];
    internal readonly Dictionary<int, List<(Vector2 A, Vector2 B)>> Lines = [];
    internal void Cancel()
    {
        Drag = Gesture.None;
        if (GodotObject.IsInstanceValid(Cursor)) Cursor.Hide();
    }

    internal void Attach(Control paper, float unit, int location, Vector2 current)
    {
        if (Zoom == 0) Zoom = MapMode.Zoom;
        Faces.Clear();
        Paper = paper;
        Unit = unit;
        Center = paper.GetParent<Control>().Size / 2;
        Follow(location, current);
    }

    internal void Follow(int location, Vector2 current)
    {
        Apply();
        if (Location != location && !new Rect2(Vector2.Zero, Center * 2).Grow(-Unit * .45f * Zoom)
            .HasPoint(Center + Pan + (current - Center) * Zoom))
        {
            Pan = (Center - current) * Zoom;
            Apply();
        }
        Location = location;
    }

    internal void Apply()
    {
        var limit = (Half * Unit * Zoom - Center).Max(Vector2.Zero);
        Pan = Pan.Clamp(-limit, limit);
        Paper.Scale = Vector2.One * Zoom;
        Paper.Position = Center * (1 - Zoom) + Pan;
    }

    internal void ScaleAt(Vector2 pos, float zoom)
    {
        zoom = Mathf.Clamp(zoom, .8f, 2);
        Pan = pos - Center - (pos - Center - Pan) * (zoom / Zoom);
        Zoom = zoom;
        Apply();
    }

    internal Vector2 MapPoint(Vector2 pos) => (pos - Center - Pan) / (Zoom * Unit);

    internal void ApplyNote(int slot, MapNote note)
    {
        if (note.Kind == NoteKind.Plan)
        {
            if (note.Cells.Any(i => i is < 0 or >= 121)) return;
            Plans[slot] = note.Cells;
            if (GodotObject.IsInstanceValid(Paper)) Paper.QueueRedraw();
            return;
        }
        if (!Lines.TryGetValue(slot, out var lines)) Lines[slot] = lines = [];
        if (note.Kind == NoteKind.Clear) lines.Clear();
        else if (note.A == note.A.Clamp(-Half, Half) && note.B == note.B.Clamp(-Half, Half))
        {
            if (note.Kind == NoteKind.Draw)
            {
                // Split long segments locally so the eraser removes only the touched part.
                int count = Math.Max(1, Mathf.CeilToInt(note.A.DistanceTo(note.B) / .09f));
                for (int i = 0; i < count; i++)
                    lines.Add((note.A.Lerp(note.B, (float)i / count), note.A.Lerp(note.B, (float)(i + 1) / count)));
            }
            else
            {
                bool Near(Vector2 p, Vector2 a, Vector2 b) =>
                    p.DistanceSquaredTo(a == b ? a : Geometry2D.GetClosestPointToSegment(p, a, b)) < .19f * .19f;
                lines.RemoveAll(l => Near(l.A, note.A, note.B) || Near(l.B, note.A, note.B) ||
                    Near(note.A, l.A, l.B) || Near(note.B, l.A, l.B));
            }
        }
        if (GodotObject.IsInstanceValid(Ink)) Ink.QueueRedraw();
    }
}

public static partial class Panel
{
    delegate Button AddButton(string text, Vector2 position, Vector2 size, string color, Action? click = null, bool tile = false, bool border = true);

    static void AddTools(Control hud, RunState s, RealmMap map, NMapScreen screen, AddButton add)
    {
        var v = map.View;
        var ink = v.Ink = new Control
        {
            Name = "Ink",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Position = v.Center - MapView.Half * v.Unit,
            Size = MapView.Half * v.Unit * 2,
            ClipContents = true
        };
        v.Paper.AddChild(ink);
        ink.Draw += () =>
        {
            foreach (var (slot, lines) in v.Lines)
            {
                var color = Tint(s, slot);
                foreach (var (a, b) in lines)
                {
                    var start = (a + MapView.Half) * v.Unit;
                    ink.DrawCircle(start, v.Unit * .032f, color, true, -1, true);
                    if (a != b) ink.DrawLine(start, (b + MapView.Half) * v.Unit, color, v.Unit * .064f, true);
                }
            }
        };
        TeamControls(hud, s, map);
        float y = hud.Size.Y - 142;
        var tools = new Dictionary<Gesture, Button>();
        void UpdateTools()
        {
            foreach (var (mode, btn) in tools)
            {
                bool active = v.Tool == mode;
                ((StyleBoxFlat)btn.GetThemeStylebox("normal")).BgColor = new Color(active ? "95702f" : "14212be8");
                foreach (string state in new[] { "normal", "pressed", "hover" })
                    ((StyleBoxFlat)btn.GetThemeStylebox(state)).SetBorderWidthAll(active ? 2 : 0);
            }
        }
        void Tool(string name, string native, int x, string tip, Action click, Gesture mode = Gesture.None)
        {
            var button = add("", new(x, y), new(85, 43), "14212be8", click, border: false);
            if (mode != Gesture.None) tools[mode] = button;
            button.Name = name;
            button.Icon = screen.GetNode<TextureRect>(native).Texture;
            button.ExpandIcon = true;
            button.IconAlignment = HorizontalAlignment.Center;
            button.TooltipText = $"{name} · {tip}";
        }
        void Toggle(Gesture tool)
        {
            v.Tool = v.Tool == tool ? Gesture.None : tool;
            UpdateTools();
        }
        Tool("画笔", "%DrawButton/Icon", 28, "右键绘制 · 临时使用 Ctrl + 右键或侧键 1",
            () => Toggle(Gesture.Pen), Gesture.Pen);
        Tool("橡皮擦", "%EraseButton/Icon", 117, "右键擦除自己的笔迹 · 临时使用侧键 2",
            () => Toggle(Gesture.Eraser), Gesture.Eraser);
        UpdateTools();
        Tool("清笔迹", "%ClearButton/Icon", 206, "仅清空自己的笔迹",
            () => SendNote(s, map, new() { Kind = NoteKind.Clear }));
        var reset = add("复位", new(295, y), new(89, 43), "14212be8", () =>
        {
            v.Pan = Vector2.Zero;
            v.ScaleAt(v.Center, 1);
        }, border: false);
        reset.TooltipText = "恢复 100% 并居中 · 滚轮缩放，左键或中键拖动平移";
        var cursor = v.Cursor = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        hud.AddChild(cursor);
        cursor.Draw += () =>
        {
            var color = v.Allowed ? Tint(s, s.GetPlayerSlotIndex(LocalContext.GetMe(s)!)) : Colors.Gray;
            float r = v.Drag == Gesture.Eraser || v.Drag == Gesture.None && v.Tool == Gesture.Eraser ? .19f * v.Unit * v.Zoom : 6;
            cursor.DrawArc(Vector2.Zero, r, 0, Mathf.Tau, 32, Colors.Black, 4, true);
            cursor.DrawArc(Vector2.Zero, r, 0, Mathf.Tau, 32, color, 2.5f, true);
        };
    }

    static IEnumerable<Rect2> Obstacles(NMapScreen screen, Control hud, MapView v)
    {
        foreach (var node in hud.GetChildren().OfType<Button>().Concat<Control>(
            new[] { screen.GetNode<Control>("MapLegend"), screen.GetNode<Control>("Back"), screen.GetNode<Control>("%ShareButton") }))
            if (node.IsVisibleInTree()) yield return new Rect2(node.GlobalPosition - hud.GlobalPosition, node.GetGlobalRect().Size);
        foreach (var (_, face) in v.Faces) yield return new Rect2(face.Position - new Vector2(12, 5), new(324, 60));
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen._Input))]
    static bool PlanInput(NMapScreen __instance, InputEvent inputEvent)
    {
        var screen = __instance;
        if (!screen.IsOpen || inputEvent is not InputEventMouse mouse || Mod.State is not { Map: RealmMap map } s ||
            screen.GetNodeOrNull<Control>(Id) is not { } hud) return true;
        var v = map.View;
        if (map.RulesPage != 0 || map.GateEvent || MegaCrit.Sts2.Core.Nodes.Screens.Capstones.NCapstoneContainer.Instance?.InUse == true ||
            MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal != null)
        {
            v.Cancel();
            return true;
        }
        var pos = hud.GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;
        var obstacles = Obstacles(screen, hud, v).ToArray();
        bool Free(Vector2 p) => new Rect2(Vector2.Zero, 2 * v.Center).HasPoint(p) && !obstacles.Any(rect => rect.HasPoint(p));
        bool free = Free(pos);
        int focus = v.Faces.Where(f => f.Face.GetRect().HasPoint(pos)).Select(f => f.Slot).FirstOrDefault(-1);
        if (v.Focus != focus)
        {
            v.Focus = focus;
            if (map.Plan.Cells.Count > 0) v.UpdatePlan();
            else
            {
                v.Paper.QueueRedraw();
                RefreshSummary(s, map);
            }
        }
        void Cursor()
        {
            v.Cursor.Visible = v.Drag is Gesture.Pen or Gesture.Eraser || v.Drag == Gesture.None && (v.Tool != Gesture.None || mouse.CtrlPressed);
            v.Cursor.Position = pos;
            v.Allowed = free && new Rect2(-MapView.Half, 2 * MapView.Half).HasPoint(v.MapPoint(pos));
            v.Cursor.QueueRedraw();
        }
        Cursor();
        if (mouse is InputEventMouseButton button)
        {
            var key = button.ButtonIndex;
            if (!button.Pressed)
            {
                if (v.Drag == Gesture.None || v.Button != key) return true;
                bool click = free && v.Drag == Gesture.Click && v.Press.DistanceTo(pos) < 7;
                v.Cancel();
                Cursor();
                if (click)
                {
                    var local = (pos - v.Paper.Position) / v.Zoom;
                    var hit = v.Paper.GetChildren().OfType<Button>().Where(b => !b.Disabled && b.GetRect().HasPoint(local))
                        .MinBy(b => b.GetRect().GetCenter().DistanceSquaredTo(local));
                    hit?.EmitSignal(BaseButton.SignalName.Pressed);
                }
                screen.GetViewport().SetInputAsHandled();
                return false;
            }
            if (v.Drag != Gesture.None)
            {
                screen.GetViewport().SetInputAsHandled();
                return false;
            }
            if (!free) return true;
            if (key is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                v.ScaleAt(pos, Mathf.Round(v.Zoom * 10 + (key == MouseButton.WheelUp ? 1 : -1)) / 10);
                screen.GetViewport().SetInputAsHandled();
                return false;
            }
            v.Drag = key switch
            {
                MouseButton.Left => Gesture.Click,
                MouseButton.Middle => Gesture.Pan,
                MouseButton.Xbutton1 => Gesture.Pen,
                MouseButton.Xbutton2 => Gesture.Eraser,
                MouseButton.Right when mouse.CtrlPressed => Gesture.Pen,
                MouseButton.Right => v.Tool == Gesture.None ? Gesture.Plan : v.Tool,
                _ => Gesture.None
            };
            v.Button = key;
            v.Press = v.Last = pos;
            Cursor();
        }
        if (v.Drag == Gesture.None) return true;
        if (v.Drag == Gesture.Click && v.Press.DistanceTo(pos) >= 7) v.Drag = Gesture.Pan;
        if (v.Drag == Gesture.Pan)
        {
            v.Pan += pos - v.Last;
            v.Apply();
        }
        else if (v.Drag is Gesture.Pen or Gesture.Eraser)
        {
            // Clip each motion to the canvas, subtracting every fixed control. Send one
            // segment per visible interval, independent of mouse speed and zoom.
            var canvas = new Rect2(v.Center + v.Pan - MapView.Half * v.Unit * v.Zoom, 2 * MapView.Half * v.Unit * v.Zoom)
                .Intersection(new Rect2(Vector2.Zero, 2 * v.Center));
            var delta = pos - v.Last;
            (float start, float end) Clip(Rect2 rect)
            {
                float start = 0, end = 1;
                for (int axis = 0; axis < 2; axis++)
                {
                    float d = delta[axis], origin = v.Last[axis];
                    if (d == 0)
                    {
                        if (origin < rect.Position[axis] || origin >= rect.End[axis]) return (1, 0);
                        continue;
                    }
                    float a = (rect.Position[axis] - origin) / d, b = (rect.End[axis] - origin) / d;
                    start = Math.Max(start, Math.Min(a, b));
                    end = Math.Min(end, Math.Max(a, b));
                }
                return (start, end);
            }
            Vector2 Point(float t) => v.MapPoint(v.Last + delta * t).Clamp(-MapView.Half, MapView.Half);
            void Stroke(float from, float to)
            {
                if (from >= to) return;
                SendNote(s, map, new()
                {
                    Kind = v.Drag == Gesture.Pen ? NoteKind.Draw : NoteKind.Erase,
                    A = Point(from),
                    B = Point(to)
                });
            }
            var (start, end) = Clip(canvas);
            foreach (var cut in obstacles.Select(r => Clip(r.Grow(3))).Where(c => c.start < c.end).OrderBy(c => c.start))
            {
                Stroke(start, Math.Min(end, cut.start));
                start = Math.Max(start, cut.end);
            }
            Stroke(start, end);
        }
        else if (v.Drag == Gesture.Plan && free && !map.Pending && s.CurrentMapCoord != map.Camp.coord && s.CurrentMapCoord?.row is not >= 12)
        {
            var local = (pos - v.Paper.Position) / v.Zoom;
            int cell = 0;
            float nearest = float.MaxValue;
            for (int i = 0; i < v.Centers.Length; i++)
            {
                float distance = v.Centers[i].DistanceSquaredTo(local);
                if (distance >= nearest) continue;
                nearest = distance;
                cell = i;
            }
            bool hit = nearest < Mathf.Pow(v.Unit * .69f, 2);
            if (hit && mouse is InputEventMouseButton { ShiftPressed: true } && map.Plan.IsTransferExit(cell))
            {
                v.Cancel();
                if (map.Plan.SwitchFare(cell)) v.UpdatePlan();
                else hud.GetNode<Label>("RouteSummary").Text = "剩余步数不足，请先缩短路线再切换为步数传送";
            }
            else if (hit && map.Plan.Drag(cell, map.Flying ? Boots(s)?.DisplayAmount ?? 0 : 0, mouse.ShiftPressed))
            {
                SharePlan(s, map);
                v.UpdatePlan();
            }
        }
        if (v.Drag != Gesture.Click) v.Last = pos;
        screen.GetViewport().SetInputAsHandled();
        return false;
    }
}
