using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

namespace SpireRoamer;

[HarmonyPatch]
static class ModeMenu
{
    static bool Chinese => LocManager.Instance.Language is "zhs" or "zht";
    static string T(string zh, string en) => Chinese ? zh : en;

    // Reuse the original textures and font without copying the reset action.
    static NButton MakeButton(Control template, string name, string text, float width, Action click)
    {
        var b = new NButton { Name = name, CustomMinimumSize = new(width, 64),
            Size = new(width, 64), SizeFlagsHorizontal = Control.SizeFlags.ShrinkEnd,
            FocusMode = Control.FocusModeEnum.All, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        foreach (string child in new[] { "Image", "Label" })
        {
            var item = (Control)template.GetNode(child).Duplicate((int)Node.DuplicateFlags.Scripts);
            b.AddChild(item);
            item.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            item.MouseFilter = Control.MouseFilterEnum.Ignore;
        }
        var label = b.GetNode<MegaLabel>("Label");
        if (width < 300)
        {
            label.OffsetLeft = 20;
            label.OffsetRight = -20;
        }
        label.SetTextAutoSize(text);
        b.Released += _ => click();
        b.PivotOffset = b.Size / 2;
        b.MouseEntered += () => { if (b.IsEnabled) b.Scale = Vector2.One * 1.04f; };
        b.MouseExited += () => b.Scale = Vector2.One;
        return b;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NSettingsPanel), nameof(NSettingsPanel._Ready))]
    static void AddSetting(NSettingsPanel __instance)
    {
        var content = __instance.GetNode<VBoxContainer>("VBoxContainer");
        if (content.GetNodeOrNull<Control>("ResetGameplay") is not {} reset) return;
        var template = reset.GetNode<Control>("ResetGameplayButton");
        var row = new MarginContainer { Name = "SpireRoamer", CustomMinimumSize = reset.CustomMinimumSize };
        row.AddThemeConstantOverride("margin_left", 12);
        row.AddThemeConstantOverride("margin_right", 12);
        var title = (MegaRichTextLabel)reset.GetNode("Label").Duplicate((int)Node.DuplicateFlags.Scripts);
        row.AddChild(title);
        row.AddChild(MakeButton(template, "Open", T("打开", "Open"), 320, () => Show(template, content.GetNode<Control>("%FeedbackButton"))));
        content.AddChild(content.GetNode("ResetGameplayDivider").Duplicate((int)Node.DuplicateFlags.Scripts));
        content.AddChild(row);
        title.Text = T("Mod开关（尖塔漫游）", "Mod toggle (Spire Roamer)");
    }

    static void Show(Control template, Control green)
    {
        if (NModalContainer.Instance is not { OpenModal: null } container || NGenericPopup.Create() is not {} popup) return;
        container.Add(popup);
        var panel = popup.GetNode<NVerticalPopup>("VerticalPopup");
        panel.SetText(T("尖塔漫游", "Spire Roamer"), "");
        panel.YesButton.Hide();
        panel.GetNode<Control>("Description").Hide();
        panel.InitNoButton(new LocString("main_menu_ui", "GENERIC_POPUP.cancel"), _ => {});
        panel.NoButton.SetText(T("返回", "Back"));
        panel.NoButton.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
        panel.NoButton.Position = new(196, 514);

        MegaLabel Line(string name, int top)
        {
            var line = (MegaLabel)template.GetNode("Label").Duplicate((int)Node.DuplicateFlags.Scripts);
            line.Name = name;
            panel.AddChild(line);
            line.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
            line.Position = new(42, top);
            line.Size = new(489, 48);
            line.AddThemeFontSizeOverride("font_size", 25);
            return line;
        }
        var current = Line("Current", 110);
        var pending = Line("Pending", 152);
        var hint = Line("Hint", 449);
        hint.AddThemeFontSizeOverride("font_size", 21);
        string Mode(bool enabled) => enabled ? T("漫游地图", "Roaming") : T("原版地图", "Original");
        var difficulty = Line("Difficulty", 336);
        var toggle = MakeButton(green, "Hard", "", 232, () => MapMode.ChooseHard(!MapMode.NextHard));
        panel.AddChild(toggle);
        toggle.Position = new(170, 385);
        if (MapMode.Locked) toggle.Disable();
        void Refresh()
        {
            string Level(bool hard) => hard ? T("困难", "Hard") : T("普通", "Normal");
            difficulty.SetTextAutoSize(MapMode.InRun ? T("本局难度：", "Current difficulty: ") + Level(MapMode.Hard) : T("困难模式", "Hard mode"));
            toggle.GetNode<MegaLabel>("Label").SetTextAutoSize(MapMode.Locked ? T("由房主决定", "Host decides") :
                T("下局难度：", "Next run: ") + Level(MapMode.NextHard));
            current.SetTextAutoSize(T("当前模式：", "Current: ") + Mode(MapMode.Current));
            bool act = MapMode.HasNextAct && MapMode.Next != MapMode.Current;
            string change = act ? Mode(MapMode.Next) + T("（下一幕）", " (next act)") :
                MapMode.Default != MapMode.Current ? Mode(MapMode.Default) + T("（下一局）", " (next run)") : T("无", "None");
            pending.SetTextAutoSize(T("待生效模式：", "Pending: ") + change);
            hint.SetTextAutoSize(MapMode.Locked ? T("地图模式由房主决定", "The host controls map mode") :
                MapMode.HasNextAct ? T("当前幕的地图保持不变", "This act's map stays unchanged") :
                T("地图与难度均于下一局生效", "Both timings apply next run"));
        }
        Refresh();
        MapMode.Changed += Refresh;
        popup.TreeExiting += () => MapMode.Changed -= Refresh;
        foreach (bool enabled in new[] { true, false })
        foreach (bool act in new[] { true, false })
        {
            string text = (enabled ? T("开启", "On") : T("关闭", "Off")) +
                (act ? T("（下一幕生效）", " (next act)") : T("（下一局生效）", " (next run)"));
            var button = MakeButton(enabled ? green : template, (enabled ? "Enable" : "Disable") + (act ? "Act" : "Run"), text, 232,
                () => MapMode.Choose(enabled, act));
            panel.AddChild(button);
            button.Position = new(enabled ? 46 : 295, act ? 200 : 268);
            if (MapMode.Locked) { button.Disable(); button.Modulate = Colors.White * .55f; }
        }
    }
}
