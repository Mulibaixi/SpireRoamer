using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace SpireRoamer;

public enum NoteKind { Plan, Draw, Erase, Clear }

// Cosmetic messages carry no room types, travel actions or player identity.
public struct MapNote : INetMessage
{
    public int Act;
    public NoteKind Kind;
    public int[] Cells;
    public Vector2 A, B;
    public bool ShouldBroadcast => true;
    public bool ShouldBuffer => true;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;

    public void Serialize(PacketWriter w)
    {
        w.WriteInt(Act, 8);
        w.WriteInt((int)Kind, 2);
        if (Kind == NoteKind.Plan)
        {
            w.WriteInt(Cells.Length, 7);
            foreach (int cell in Cells) w.WriteInt(cell, 7);
        }
        else if (Kind != NoteKind.Clear)
        {
            void Point(Vector2 p)
            {
                w.WriteInt(Mathf.RoundToInt(p.X * 512) + 16384, 15);
                w.WriteInt(Mathf.RoundToInt(p.Y * 512) + 16384, 15);
            }
            Point(A);
            Point(B);
        }
    }

    public void Deserialize(PacketReader r)
    {
        Act = r.ReadInt(8);
        Kind = (NoteKind)r.ReadInt(2);
        if (Kind == NoteKind.Plan)
        {
            Cells = new int[r.ReadInt(7)];
            for (int i = 0; i < Cells.Length; i++) Cells[i] = r.ReadInt(7);
        }
        else if (Kind != NoteKind.Clear)
        {
            Vector2 Point() => new((r.ReadInt(15) - 16384) / 512f, (r.ReadInt(15) - 16384) / 512f);
            A = Point();
            B = Point();
        }
    }
}

public static partial class Panel
{
    [HarmonyPostfix, HarmonyPatch(typeof(RunManager), "InitializeShared")]
    static void ConnectNotes(INetGameService netService)
    {
        if (netService.Type is NetGameType.Host or NetGameType.Client)
            netService.RegisterMessageHandler<MapNote>(ReceiveNote);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    static void DisconnectNotes()
    {
        if (RunManager.Instance.NetService is { Type: NetGameType.Host or NetGameType.Client } net)
            net.UnregisterMessageHandler<MapNote>(ReceiveNote);
    }

    static void ReceiveNote(MapNote note, ulong sender)
    {
        if (Mod.State is not { Map: RealmMap map } s || s.CurrentActIndex != note.Act) return;
        var player = s.Players.FirstOrDefault(p => p.NetId == sender);
        if (player == null || LocalContext.IsMe(player)) return;
        int slot = s.GetPlayerSlotIndex(player);
        map.View.ApplyNote(slot, note);
        if (note.Kind == NoteKind.Plan && map.View.Focus == slot) RefreshSummary(s, map);
    }

    static void SendNote(RunState s, RealmMap map, MapNote note)
    {
        note.Act = s.CurrentActIndex;
        if (note.Kind != NoteKind.Plan)
        {
            // Use the same fixed-point endpoints on every peer, including the sender.
            note.A = (note.A * 512).Round() / 512;
            note.B = (note.B * 512).Round() / 512;
            map.View.ApplyNote(s.GetPlayerSlotIndex(LocalContext.GetMe(s)!), note);
        }
        if (s.Players.Count > 1 && RunManager.Instance.NetService is { Type: NetGameType.Host or NetGameType.Client } net)
            net.SendMessage(note);
    }

    static void SharePlan(RunState s, RealmMap map)
    {
        if (s.Players.Count > 1) SendNote(s, map, new() { Kind = NoteKind.Plan, Cells = [.. map.Plan.Cells] });
    }
}
