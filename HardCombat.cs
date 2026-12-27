using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Rooms;

namespace SpireRoamer;

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
static class HardCombat
{
    internal static readonly string[] Names = ["力量", "覆甲", "再生", "最大生命值"];
    // Rows are effects, columns are acts. Each triple contains monster / elite / boss.
    internal static readonly int[,,] Values = {
        {{1,2,1},{2,3,1},{3,4,2}},
        {{3,4,6},{4,6,8},{5,8,10}},
        {{2,3,5},{3,5,7},{4,7,9}},
        {{25,25,15},{25,25,15},{25,25,15}}
    };

    internal static int Roll(string seed, int act, int node)
    {
        var key = System.Text.Encoding.UTF8.GetBytes($"{seed}/hard/{act}/{node}");
        return System.Security.Cryptography.SHA256.HashData(key)[0] & 3;
    }

    static void Prefix(ICombatState? combatState, out Creature[]? __state)
    {
        __state = Mod.State?.Map is RealmMap { Board.Hard: true } ? combatState?.Enemies.ToArray() : null;
    }

    static void Postfix(Creature[]? __state, ref Task __result)
    {
        if (__state == null || Mod.State is not { Map: RealmMap map } s || s.CurrentMapCoord is not {} coord) return;
        int tier = s.CurrentRoom?.RoomType switch
        {
            RoomType.Boss => 2,
            RoomType.Elite when map.Board.Danger => 1,
            RoomType.Monster when map.Board.Danger => 0,
            _ => -1
        };
        if (tier < 0) return;
        int node = (coord.row - 1) * 11 + coord.col;
        int effect = Roll(map.Seed, map.Act, node);
        __result = Apply(__result, __state, effect, Values[effect, map.Act - 1, tier],
            map.GetPoint(coord)?.Quests.Any(q => q is MegaCrit.Sts2.Core.Models.Relics.FurCoat { IsMelted: false }) == true);
    }

    static async Task Apply(Task start, Creature[] enemies, int effect, int amount, bool protectedByCoat)
    {
        await start;
        Panel.Announce(Names[effect] + $" +{amount}" + (effect == 3 ? "%" : ""));
        foreach (var enemy in enemies)
        {
            if (!enemy.IsAlive) continue;
            var context = new ThrowingPlayerChoiceContext();
            switch (effect)
            {
                case 0: await PowerCmd.Apply<StrengthPower>(context, enemy, amount, null, null); break;
                case 1: await PowerCmd.Apply<PlatingPower>(context, enemy, amount, null, null); break;
                case 2: await PowerCmd.Apply<RegenPower>(context, enemy, amount, null, null); break;
                case 3:
                    int bonus = (int)Math.Ceiling(enemy.MaxHp * amount / 100m);
                    enemy.SetMaxHpInternal(enemy.MaxHp + bonus);
                    // Fur Coat runs during setup and again before combat.
                    if (enemy.CurrentHp != 1 || !protectedByCoat) enemy.SetCurrentHpInternal(enemy.CurrentHp + bonus);
                    break;
            }
        }
    }
}
