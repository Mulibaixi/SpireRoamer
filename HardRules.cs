using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;

namespace SpireRoamer;

public static partial class Panel
{
    static Font MapFont(NMapScreen screen) =>
        screen.GetNode<Label>("MapLegend/LegendItems/EliteLegendItem/MegaLabel").GetThemeFont("font");

    internal static void Announce(string effect)
    {
        if (NRun.Instance is not {} run || NMapScreen.Instance is not {} screen) return;
        var text = new Label { Text = "敌人强化   ·   " + effect, MouseFilter = Control.MouseFilterEnum.Ignore,
            Position = new(0, 152), Size = new(screen.GetViewportRect().Size.X, 56), HorizontalAlignment = HorizontalAlignment.Center };
        text.AddThemeFontOverride("font", MapFont(screen));
        text.AddThemeFontSizeOverride("font_size", 32);
        text.AddThemeColorOverride("font_color", new Color("ffba8b"));
        text.AddThemeConstantOverride("outline_size", 8);
        text.AddThemeColorOverride("font_outline_color", new Color("32181b"));
        run.GlobalUi.AddChild(text);
        var tween = text.CreateTween();
        tween.TweenProperty(text, "modulate:a", 0f, .6).SetDelay(3);
        tween.Finished += text.QueueFree;
    }

    // Trace the same cropped parchment textures as Panel so the embers follow the torn edges.
    static Shader? flameShader;
    static void FlameBorder(Control paper, Rect2 bounds, Texture2D upper, Texture2D lower, bool danger, float scale = 1f)
    {
        flameShader ??= new Shader { Code = """
            shader_type canvas_item;
            uniform bool danger;
            uniform float scale;
            uniform sampler2D top_sheet : filter_linear, repeat_disable;
            uniform sampler2D bottom_sheet : filter_linear, repeat_disable;
            uniform vec2 crop;

            float sheet(vec2 p) {
                if (p.x < 0.0 || p.x > 1.0 || p.y < 0.0 || p.y > 1.0) return 0.0;
                if (p.y < 0.5) return texture(top_sheet, vec2(p.x, p.y * crop.x)).a;
                return texture(bottom_sheet, vec2(p.x, 1.0 - (1.0 - p.y) * crop.y)).a;
            }

            float hash(vec2 p) {
                vec3 q = fract(p.xyx * vec3(0.1031, 0.1030, 0.0973));
                q += dot(q, q.yzx + 33.33);
                return fract((q.x + q.y) * q.z);
            }

            float noise2d(vec2 p) {
                vec2 i = floor(p), f = fract(p);
                f = f * f * (3.0 - 2.0 * f);
                return mix(mix(hash(i), hash(i + vec2(1,0)), f.x),
                    mix(hash(i + vec2(0,1)), hash(i + vec2(1)), f.x), f.y);
            }

            void fragment() {
                vec2 uv = UV * 1.12 - 0.06;
                vec2 delta = uv - 0.5;
                if (max(abs(delta.x), abs(delta.y)) < 0.335) discard;
                vec2 outward = normalize(delta);
                float lo = -0.10, hi = 0.10;
                for (int i = 0; i < 7; i++) {
                    float mid = (lo + hi) * 0.5;
                    if (sheet(uv + outward * mid) > 0.66) lo = mid;
                    else hi = mid;
                }
                // Positive distances lie on the paper. Break up the burn line with fixed grain.
                vec2 pattern = uv * scale;
                float grain = noise2d(pattern * 220.0);
                float d = lo * scale * 500.0 + (grain - 0.5) * 3.0;
                float t = TIME;
                float heat = smoothstep(0.26, 0.78, noise2d(pattern * 8.0 + vec2(0.0, t * 0.09))
                    + (danger ? 0.22 : 0.0));
                vec2 p = pattern * vec2(62.0, 24.0) + vec2(0.0, t * 2.0);
                float flicker = noise2d(p + noise2d(p * 0.55)) * 0.68 + noise2d(p * 2.4) * 0.32;
                float rim = d - heat * (danger ? 5.0 : 2.5);
                float glow = exp(-abs(rim) * 0.16);
                float charred = smoothstep(-1.0, 1.0, d) * (1.0 - smoothstep(0.0, 13.0, rim));
                // Let tongues rise above the glowing seam, with a thin charred band inside it.
                float rise = -outward.y * sign(-rim);
                float reach = clamp(0.74 + rise * 0.65 - smoothstep(0.0, 9.0, rim) * 0.45, 0.20, 1.4);
                float flame = heat * reach * (danger ? 38.0 : 13.0) * max(0.0, flicker - 0.31);
                float fire = smoothstep(-2.0, 1.0, flame - abs(rim)) * heat;
                fire *= 1.0 - 0.62 * smoothstep(0.0, flame + 1.0, abs(rim));
                float core = (1.0 - smoothstep(0.0, 2.4, abs(rim))) * (0.32 + heat * 0.8);
                vec3 coal = vec3(0.14, 0.043, 0.019);
                vec3 hot = mix(vec3(0.98, 0.15, 0.015), vec3(1.0, 0.85, 0.32),
                    clamp(core + fire * flicker * 0.73, 0.0, 1.0));
                float light = max(core, max(fire, glow * 0.43));
                COLOR *= vec4(mix(coal, hot, smoothstep(0.08, 0.55, light)),
                    max(charred * 0.93, light) * (danger ? 0.98 : 0.84));
            }
            """ };
        var material = new ShaderMaterial { Shader = flameShader };
        material.SetShaderParameter("danger", danger);
        material.SetShaderParameter("scale", scale);
        material.SetShaderParameter("top_sheet", upper);
        material.SetShaderParameter("bottom_sheet", lower);
        material.SetShaderParameter("crop", new Vector2((float)upper.GetWidth() / upper.GetHeight(),
            (float)lower.GetWidth() / lower.GetHeight()));
        paper.AddChild(new ColorRect { Name = "Flames", Position = bounds.Position - bounds.Size * .06f,
            Size = bounds.Size * 1.12f, Material = material, MouseFilter = Control.MouseFilterEnum.Ignore });
    }

    static void Scout(Button button, RealmMap map, int i)
    {
        int effect = HardCombat.Roll(map.Seed, map.Act, i);
        int value = HardCombat.Values[effect, map.Act - 1, map.Board.Rooms[i] == Kind.Elite ? 1 : 0];
        button.TooltipText += $" · 潜在强化：{HardCombat.Names[effect]} +{value}" + (effect == 3 ? "%" : "");
        if (effect == 3)
        {
            var heart = Badge(button, "♥", true);
            heart.Name = "Scout";
            heart.AddThemeColorOverride("font_color", new Color("ff4646"));
            return;
        }
        var mark = new TextureRect { Name = "Scout", Position = button.Size * .71f, Size = button.Size * .22f,
            MouseFilter = Control.MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Texture = effect switch { 0 => ModelDb.Power<StrengthPower>().Icon, 1 => ModelDb.Power<PlatingPower>().Icon,
                _ => ModelDb.Power<RegenPower>().Icon } };
        button.AddChild(mark);
    }

    static void Rules(Control hud, RealmMap map, NMapScreen screen)
    {
        screen.MoveChild(hud, -1);
        var shade = new ColorRect { Name = "Rules", Color = new Color("090e17c9"), Size = hud.Size };
        hud.AddChild(shade);
        float scale = Math.Min(1, Math.Min((hud.Size.X - 36) / 940, (hud.Size.Y - 24) / 626));
        var box = new PanelContainer { Size = new(940,626), Scale = Vector2.One * scale,
            Position = (hud.Size - new Vector2(940,626) * scale) / 2 };
        var style = new StyleBoxFlat { BgColor = new Color("14212b"), BorderColor = new Color("bc9361") };
        style.SetBorderWidthAll(2);
        style.SetCornerRadiusAll(16);
        box.AddThemeStyleboxOverride("panel", style);
        shade.AddChild(box);
        var page = new Control { Name = "Page" };
        box.AddChild(page);
        var font = MapFont(screen);
        void Line(int y, string text, string color = "f2eee1", int size = 25, int x = 0, int width = 936)
        {
            var label = new Label { Position = new(x,y), Size = new(width,44), Text = text,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            label.AddThemeFontOverride("font", font);
            label.AddThemeFontSizeOverride("font_size", size);
            label.AddThemeColorOverride("font_color", new Color(color));
            page.AddChild(label);
        }
        void Nav(string name, string title, int x, int target)
        {
            var button = new Button { Name = name, Text = title, Position = new(x,536), Size = new(212,58) };
            button.AddThemeFontOverride("font", font);
            button.AddThemeFontSizeOverride("font_size", 25);
            button.Pressed += () =>
            {
                if (target == 0) MapMode.MarkRead();
                map.RulesPage = target;
                Draw(screen);
            };
            page.AddChild(button);
        }
        const string gold = "ffd790", red = "ff9989";
        if (map.RulesPage == 1)
        {
            Line(34, "探索与危险阶段    1 / 2", gold, 36);
            Line(121, "每幕仍有 23 步。进入任何宝箱都需 2 步，包括隐藏宝箱。");
            Line(173, "飞鞋不减免步数。规划时，未探明房间按 1 步估算。");
            Line(248, "进入房间后剩余 10 步或更少，本场及之后的战斗都会强化。", red);
            Line(300, "例如，剩余 11 步进入精英，本场立即强化。首领始终强化。");
            Line(389, "宝箱和休息点的分布有所调整，隐藏资源的平均数量减少。");
            Line(441, "剩余 11 步时，地图边缘会出现火焰，提示危险将至。");
            Nav("Next", "下一页", 362, 2);
        }
        else
        {
            Line(29, "敌人强化与佛珠侦察    2 / 2", gold, 34);
            Line(98, "每场战斗敌方随机获得一种强化效果，召唤物不叠加。");
            Line(143, "强化效果在开战时揭晓，战斗奖励不变。", "f2eee1", 23);
            Line(202, "基础值依次为普通 / 精英 / 首领，金色为当前幕。联机沿用原版缩放。", gold, 21);
            for (int col = 0; col < 4; col++)
            {
                string color = col == map.Act ? gold : "f2eee1";
                Line(244, new[] { "强化", "第一幕", "第二幕", "第三幕" }[col], color, 22, 24 + 222 * col, 222);
                for (int row = 0; row < 4; row++)
                {
                    string value = col == 0 ? HardCombat.Names[row] : string.Join(" / ", Enumerable.Range(0,3)
                        .Select(t => HardCombat.Values[row,col-1,t] + (row == 3 ? "%" : "")));
                    Line(283 + 39 * row, value, color, 22, 24 + 222 * col, 222);
                }
            }
            Line(445, "佛珠可侦察两步内的普通战斗、已发现的精英战斗及其强化效果。", "f2eee1", 22);
            Line(485, "首领无法侦察，双首领的强化效果可能相同。", red, 22);
            Nav("Previous", "上一页", 230, 1);
            Nav("Done", "知道了", 494, 0);
        }
    }
}
