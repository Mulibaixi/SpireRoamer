using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

// Loading an act buffers normal game messages. Map negotiation must finish before loading ends.
public struct RoamerModeMessage : INetMessage
{
    public int Act;
    public bool Current, Next, Default, Hard;
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => false;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;
    public void Serialize(PacketWriter w)
    {
        w.WriteInt(Act, 8);
        w.WriteBool(Current);
        w.WriteBool(Next);
        w.WriteBool(Default);
        w.WriteBool(Hard);
    }
    public void Deserialize(PacketReader r)
    {
        Act = r.ReadInt(8);
        Current = r.ReadBool();
        Next = r.ReadBool();
        Default = r.ReadBool();
        Hard = r.ReadBool();
    }
}

[HarmonyPatch]
static class MapMode
{
    const string Path = "user://SpireRoamer.cfg";
    static readonly ConfigFile Settings = new();
    static MapMode()
    {
        if (Godot.FileAccess.FileExists(Path)) Settings.Load(Path);
    }

    internal static float Zoom
    {
        get => Math.Clamp(Settings.GetValue("map", "zoom", 1f).AsSingle(), .8f, 2f);
        set
        {
            Settings.SetValue("map", "zoom", value);
            Settings.Save(Path);
        }
    }

    static bool Preference => Settings.GetValue("map", "enabled", true).AsBool();
    static RoamerModeMessage mode;
    static string slot = "";
    static string run = "";
    static RunManager Manager => RunManager.Instance;
    internal static bool InRun => Mod.State is {} s && Mod.SupportsMap(s);
    internal static bool Hard => InRun && mode.Hard;
    internal static bool NextHard => Settings.GetValue("map", "hard", false).AsBool();
    internal static bool ReadRules => Settings.GetValue("map", "read_rules", false).AsBool();
    internal static void MarkRead()
    {
        Settings.SetValue("map", "read_rules", true);
        Settings.Save(Path);
    }
    internal static void ChooseHard(bool hard)
    {
        if (Locked) return;
        Settings.SetValue("map", "hard", hard);
        Settings.Save(Path);
        Changed?.Invoke();
    }

    // Use the same run identity as map settings, independently of the current act or map type.
    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), "InitializeNewRun")]
    static void SaveDifficulty()
    {
        if (!InRun || Locked) return;
        mode.Hard = NextHard;
        if (mode.Hard) Settings.SetValue("difficulty", run, true);
        else if (Settings.HasSectionKey("difficulty", run)) Settings.EraseSectionKey("difficulty", run);
        else return;
        Settings.Save(Path);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), "InitializeSavedRun")]
    static void LoadDifficulty()
    {
        if (InRun && !Locked) mode.Hard = Settings.GetValue("difficulty", run, false).AsBool();
    }

    internal static bool Locked => InRun && Manager.NetService.Type is NetGameType.Client or NetGameType.Replay;
    internal static bool Current => InRun ? mode.Current : Preference;
    internal static bool Next => InRun ? mode.Next : Preference;
    internal static bool Default => InRun ? mode.Default : Preference;
    internal static bool HasNextAct => InRun && Mod.State!.CurrentActIndex + 1 < Mod.State.Acts.Count;
    internal static event Action? Changed;

    internal static void Choose(bool enabled, bool nextAct)
    {
        if (Locked) return;
        Settings.SetValue("map", "enabled", enabled);
        if (InRun)
        {
            mode.Default = enabled;
            mode.Next = nextAct && HasNextAct ? enabled : mode.Current;
            Settings.SetValue(slot, "run", run);
            Settings.SetValue(slot, "act", mode.Act);
            Settings.SetValue(slot, "current", mode.Current);
            Settings.SetValue(slot, "next", mode.Next);
            if (Manager.NetService.Type == NetGameType.Host) Manager.NetService.SendMessage(mode);
        }
        if (Settings.Save(Path) != Error.Ok) GD.PushError("Spire Roamer: could not save map preference");
        Changed?.Invoke();
    }

    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), "InitializeShared")]
    static void Init(INetGameService netService, long startTime)
    {
        if (!InRun) return;
        slot = netService.Type == NetGameType.Host ? "host" : "solo";
        run = $"{startTime}/{Mod.State!.Rng.StringSeed}";
        mode = new() { Act = -1, Default = Preference, Next = Preference };
        if (netService.Type is NetGameType.Host or NetGameType.Client)
            netService.RegisterMessageHandler<RoamerModeMessage>(Receive);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    static void Stop()
    {
        if (InRun && Manager.NetService.Type is NetGameType.Host or NetGameType.Client)
            Manager.NetService.UnregisterMessageHandler<RoamerModeMessage>(Receive);
    }

    static void Receive(RoamerModeMessage value, ulong sender)
    {
        if (Manager.NetService.Type == NetGameType.Host)
        {
            // Clients ask for an act number only. Never apply a client's settings.
            if (value.Act == mode.Act) Manager.NetService.SendMessage(mode, sender);
        }
        else if (Manager.NetService is NetClientGameService client && sender == client.HostNetId &&
                 value.Act == Mod.State?.CurrentActIndex)
        {
            mode = value;
            Changed?.Invoke();
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.GenerateMap))]
    static bool PrepareMap(ref Task __result)
    {
        if (!InRun) return true;
        int act = Mod.State!.CurrentActIndex;
        if (mode.Act == act) return true;
        if (Manager.NetService.Type == NetGameType.Client)
        {
            __result = AwaitHost(Mod.State, act);
            return false;
        }
        bool saved = Manager.SavedMapsToLoad?.ContainsKey(act) == true;
        bool resume = saved && Settings.GetValue(slot, "run", "").AsString() == run;
        bool current = mode.Next;
        if (resume)
        {
            bool same = Settings.GetValue(slot, "act", -1).AsInt32() == act;
            current = Settings.GetValue(slot, same ? "current" : "next", current).AsBool();
        }
        if (saved)
        {
            var map = Manager.SavedMapsToLoad![act];
            if (map.GridWidth == 11 && map.GridHeight == 12) current = true;
            else if (!MapItems.HasCompass(Mod.State)) current = false;
        }
        mode.Act = act;
        mode.Current = current;
        mode.Next = resume ? Settings.GetValue(slot, "next", current).AsBool() : current;
        Changed?.Invoke();
        return true;
    }

    static async Task AwaitHost(RunState state, int act)
    {
        // The host can still be loading its assets when a client is ready.
        while (mode.Act != act)
        {
            if (Mod.State != state || state.CurrentActIndex != act || !Manager.NetService.IsConnected) return;
            Manager.NetService.SendMessage(new RoamerModeMessage { Act = act });
            for (int i = 0; i < 10 && mode.Act != act; i++) await Task.Delay(50);
        }
        if (Mod.State == state) await Manager.GenerateMap();
    }
}
