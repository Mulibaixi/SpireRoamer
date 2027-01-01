using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

public static partial class Panel
{
    // Local PlayerVoteChanged also fires for predictions. Only the action queue orders votes.
    [HarmonyPostfix, HarmonyPatch(typeof(MapSelectionSynchronizer), nameof(MapSelectionSynchronizer.PlayerVotedForMapCoord))]
    static void Confirm(Player player, List<MapVote?> ____votes, bool ____votingClosed)
    {
        if (Mod.State is not { Map: RealmMap map, Players.Count: > 1 } s) return;
        int slot = s.GetPlayerSlotIndex(player);
        var coord = ____votes[slot]?.coord;
        if (map.Votes.Any(v => v.Slot == slot && v.Coord == coord)) return;
        map.Votes.RemoveAll(v => v.Slot == slot);
        if (coord.HasValue) map.Votes.Add((slot, coord.Value));
        map.Locked = ____votingClosed;
        if (map.Locked) map.GateEvent = false;
        if (NMapScreen.Instance is { IsOpen: true } screen && map.View.RefreshVotes?.Invoke() != true) Draw(screen);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(MapSelectionSynchronizer), nameof(MapSelectionSynchronizer.OnLocationChanged))]
    static void ClearVotes()
    {
        if (Mod.State?.Map is not RealmMap map) return;
        map.Votes.Clear();
        map.Locked = false;
    }

    static Color Tint(RunState s, int slot)
    {
        static string Hue(Player p) => p.Character switch
        {
            Ironclad => "dd3945",
            Silent => "299952",
            Necrobinder => "a052ce",
            Defect => "297ce0",
            Regent or Fool => "edc32e",
            _ => "ef8628"
        };
        string hue = Hue(s.Players[slot]);
        var color = new Color(hue);
        return s.Players.Take(slot).Count(p => Hue(p) == hue) switch
        {
            1 => color.Lightened(.38f),
            2 => color.Darkened(.33f),
            3 => color.Lightened(.6f),
            _ => color
        };
    }

    static void Dots(Control target, RunState s, IEnumerable<int> voters, float unit, bool option = false)
    {
        var slots = voters.ToArray();
        if (slots.Length == 0) return;
        var dots = new Control { Name = "Voters", MouseFilter = Control.MouseFilterEnum.Ignore };
        target.AddChild(dots);
        dots.Draw += () =>
        {
            float r = unit * .128f;
            var origin = option ? new Vector2(target.Size.X - 62, target.Size.Y / 2) :
                new Vector2(target.Size.X / 2, target.Size.Y - r * .45f);
            for (int j = 0; j < slots.Length; j++)
            {
                int slot = slots[j];
                var c = origin + Vector2.Right * (2 * j + 1 - slots.Length) * (r + 1);
                var color = Tint(s, slot);
                dots.DrawCircle(c, r + 1, Colors.Black, true, -1, true);
                dots.DrawCircle(c, r, color, true, -1, true);
                if (LocalContext.IsMe(s.Players[slot])) dots.DrawArc(c, r, 0, Mathf.Tau, 28, Colors.White, 2, true);
                int font = (int)(1.55f * r);
                dots.DrawString(ThemeDB.FallbackFont, c + new Vector2(-r, font * .36f), (slot + 1).ToString(),
                    HorizontalAlignment.Center, 2 * r, font, color.Luminance > .38f ? Colors.Black : Colors.White);
            }
        };
    }

    static void TeamControls(Control hud, RunState s, RealmMap map)
    {
        if (s.Players.Count < 2) return;
        var view = map.View;
        var rows = NRun.Instance!.GlobalUi.FindChildren("*", "", true, false).OfType<NMultiplayerPlayerState>().ToList();
        for (int i = 0; i < s.Players.Count; i++)
        {
            int slot = i;
            var row = rows.FirstOrDefault(r => r.Player == s.Players[slot]);
            var portrait = row?.GetNode<TextureRect>("%CharacterIcon");
            var anchor = portrait == null ? new Vector2(26, 42 + i * 68) :
                hud.GetGlobalTransform().AffineInverse() * portrait.GetGlobalRect().GetCenter();
            var face = new TextureRect
            {
                Size = new(48, 48),
                Position = anchor - new Vector2(24, 24),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            if (portrait == null || !portrait.IsVisibleInTree())
            {
                face.Position = new Vector2(22, 26 + i * 68);
                face.Texture = s.Players[slot].Character.IconTexture;
            }
            hud.AddChild(face);
            view.Faces.Add((slot, face));
            var number = new Label { Text = (i + 1).ToString(), Position = new(-6, 21), MouseFilter = Control.MouseFilterEnum.Ignore };
            number.AddThemeColorOverride("font_color", Tint(s, i));
            number.AddThemeConstantOverride("outline_size", 6);
            number.AddThemeFontSizeOverride("font_size", 25);
            face.AddChild(number);
            if (LocalContext.IsMe(s.Players[i])) continue;
            var toggle = new Button { Position = new(238, 4), Size = new(68, 40), FocusMode = Control.FocusModeEnum.None };
            toggle.AddThemeFontSizeOverride("font_size", 20);
            face.AddChild(toggle);
            void Update()
            {
                toggle.Text = view.Hidden.Contains(slot) ? "显示" : "隐藏";
                toggle.TooltipText = $"{toggle.Text} {slot + 1} 号的规划";
                view.Paper.QueueRedraw();
            }
            toggle.Pressed += () =>
            {
                if (!view.Hidden.Remove(slot)) view.Hidden.Add(slot);
                Update();
                RefreshSummary(s, map);
            };
            Update();
        }
    }

    static void DrawPlans(Control paper, RunState s, RealmMap map, Func<int, Vector2> center, float unit)
    {
        var view = map.View;
        var edges = new Dictionary<(int, int), List<int>>();
        int me = s.GetPlayerSlotIndex(LocalContext.GetMe(s)!);
        for (int slot = 0; slot < s.Players.Count; slot++)
        {
            if (view.Hidden.Contains(slot)) continue;
            IEnumerable<int> route = slot == me ? map.Plan.Cells : view.Plans.GetValueOrDefault(slot, []);
            int from = map.Board.Position;
            foreach (int to in route)
            {
                var edge = (Math.Min(from, to), Math.Max(from, to));
                if (!edges.TryGetValue(edge, out var lanes)) edges[edge] = lanes = [];
                lanes.Add(slot);
                from = to;
            }
        }
        foreach (var ((from, to), lanes) in edges)
        {
            var a = center(from);
            var d = center(to) - a;
            for (int j = 0; j < lanes.Count; j++)
            {
                int slot = lanes[j];
                bool focus = view.Focus == slot;
                var ink = Tint(s, slot);
                ink.A = focus ? 1 : view.Focus >= 0 ? .15f : slot == me ? 1 : .64f;
                var shift = d.Normalized().Orthogonal() * unit * .091f * (j - (lanes.Count - 1) * .5f);
                var gap = d.Normalized() * unit * .21f;
                float width = unit * (focus ? .087f : slot == me ? .069f : .046f);
                if (Board.Near(from).Contains(to))
                    paper.DrawLine(a + gap + shift, a + d - gap + shift, ink, width, true);
                else
                {
                    // A jump connects two stops without visiting the rooms in between.
                    ink.A *= .72f;
                    paper.DrawDashedLine(a + gap + shift, a + d - gap + shift, ink, width * .78f, unit * .15f, true);
                }
            }
        }
    }
}
