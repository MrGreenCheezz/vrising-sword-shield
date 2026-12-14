using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime;
using ProjectM;
using ProjectM.Network;
using ProjectM.Shared;
using Stunlock.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

namespace SwordShield;

/// <summary>
/// (0.11.1, his «Q не оставляет топор торчать в цели и нет кровотечения» about 0.11.0, where every lab scene had a
/// CREATURE throw the axe) SWORDSHIELD_SELFTEST=player: a real player character casts «Зазубренный бросок» and
/// «Вырывание». The player is a bot of the BotPlayers mod (its DLL beside ours in the lab; found by reflection,
/// nothing of it is referenced): a user and a vampire the game treats as a logged in player.
/// </summary>
internal static unsafe partial class SelfTest
{
    static IEnumerator AxePlayer()
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Assembly mod = null;
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == "BotPlayers") mod = a;
        if (mod == null) { Check(false, "player lab: BotPlayers is not loaded"); yield break; }
        yield return new WaitForSeconds(20f);
        try { Line("player lab: night: " + mod.GetType("BotPlayers.SelfTest").GetMethod("MakeNight", Any).Invoke(null, new object[] { false })); }
        catch (Exception ex) { Line("player lab: night could not be made: " + (ex.InnerException ?? ex).Message); }
        object bot = null; string error = null;
        try
        {
            object[] args = { "Axer", Site + new float3(0f, 0f, -6f), (ulong)0, null };
            bot = mod.GetType("BotPlayers.Spawn").GetMethod("Create", Any).Invoke(null, args);
            error = args[3] as string;
        }
        catch (Exception ex) { error = (ex.InnerException ?? ex).ToString(); }
        if (bot == null) { Check(false, "player lab: the bot is made: " + error); yield break; }
        Type bt = bot.GetType();
        try
        {
            bt.GetField("Fight", Any).SetValue(bot, false);
            FieldInfo mode = bt.GetField("Mode", Any);
            mode.SetValue(bot, Enum.Parse(mode.FieldType, "Stay"));
        }
        catch (Exception ex) { Line("player lab: the bot's mode: " + ex.Message); }
        float t = 0f;
        while (t < 40f && bt.GetField("Phase", Any).GetValue(bot).ToString() != "Live") { t += Time.deltaTime; yield return null; }
        Entity me = (Entity)bt.GetField("Character", Any).GetValue(bot), user = (Entity)bt.GetField("User", Any).GetValue(bot);
        bool live = bt.GetField("Phase", Any).GetValue(bot).ToString() == "Live" && Tools.Exists(me) && Tools.Exists(user);
        Check(live, $"player lab: the player is in the game {F(t)} s after the request (phase {bt.GetField("Phase", Any).GetValue(bot)})");
        if (!live) yield break;
        yield return new WaitForSeconds(3f);
        int index = EM.GetComponentData<User>(user).Index;
        Line($"player lab: player {Tools.NameOf(me)} at {Tools.Position(me)}, user index {index}, power: {(Raw.TryReadFloat(me, "UnitStats", 0, out float pw) ? F(pw) : "?")}; on it: {Buffs(me)}");

        const int Thug = -301730941;
        int barbG = Copies.Get("TA_Barb_Group").Guid.GuidHash, ripG = Copies.Get("TA_Rip_Group").Guid.GuidHash, barb = Copies.Get("TA_Barb_Projectile").Guid.GuidHash,
            ripP = Copies.Get("TA_Rip_Projectile") is Copy rp && rp.Ok ? rp.Guid.GuidHash : 0,
            stuck = Copies.Get("TA_Stuck_Buff").Guid.GuidHash, mark = Copies.Get("TA_Rip_Mark").Guid.GuidHash, burst = Copies.Get("TA_Rip_Burst").Guid.GuidHash,
            catchBuff = Copies.Get("TA_Catch_Buff").Guid.GuidHash;
        Entity thug = SpawnUnit(Thug, Tools.Position(me) + new float3(5f, 0f, 0f));
        float w = 0f; while (w < 6f) { Tools.Wake(thug); w += Time.deltaTime; yield return null; }

        // what to do in each stage: Q alone; Q then E 1.5 s later; E alone; Q again (is anything of E left on the player?)
        var stages = new List<string> { "Q alone", "Q then E", "E alone", "Q after E" };
        var tried = new Dictionary<string, int>();
        for (int si = 0; si < stages.Count; si++)
        {
            string stage = stages[si];
            if (!Tools.Exists(me)) { Check(false, $"player, {stage}: the player is gone"); yield break; }
            if (!Living(thug)) { thug = SpawnUnit(Thug, Tools.Position(me) + new float3(5f, 0f, 0f)); w = 0f; while (w < 6f) { Tools.Wake(thug); w += Time.deltaTime; yield return null; } }
            Heal(thug); Heal(me);
            Remove(me, new PrefabGUID(catchBuff));
            foreach (int g in new[] { barb, stuck, burst, ripP }) if (g != 0) Returns.LabWounds[g] = 0;
            Returns.Notes.Clear();
            int cuts0 = Returns.Cuts, sticks0 = Returns.Sticks, back0 = Returns.CameBack, rips0 = Returns.Rips, started0 = Returns.Started, caught0 = Returns.Caught, flashes0 = Returns.Flashes;
            PlaceAhead(me, thug, 5f);
            yield return null;
            float off = PlaceAhead(me, thug, 5f);
            float3 p0 = Tools.Position(me);
            bool q = stage != "E alone";
            string threw = null;
            try { Cast(me, user, index, q ? barbG : ripG, Tools.Position(thug)); } catch (Exception ex) { threw = ex.Message; }
            float sec = 0f, total = stage == "Q then E" ? 6f : q ? 9f : 4f, bleedFirst = -1f, bleedLast = -1f, markFirst = -1f, markLast = -1f, stuckAt = -1f, ripAt = -1f, most = 0f, hp0 = Health(thug);
            int axes = 0, rips = 0; var seen = new HashSet<Entity>(); bool second = false; string onThug = "";
            while (sec < total)
            {
                Tools.Wake(thug);
                // the thug is held where it stands: the throw is at the place it had when the cast began
                if (sec < 1.2f && !second) PlaceAhead(me, thug, 5f);
                if (Find(thug, stuck) != Entity.Null) { if (bleedFirst < 0f) { bleedFirst = sec; onThug = Buffs(thug); } bleedLast = sec; }
                if (Find(me, mark) != Entity.Null) { if (markFirst < 0f) markFirst = sec; markLast = sec; }
                if (stuckAt < 0f && Returns.Sticks > sticks0) stuckAt = sec;
                if (ripAt < 0f && Returns.Rips > rips0) ripAt = sec;
                most = math.max(most, math.distance(Tools.Position(me), p0));
                foreach (Entity e in Tools.Query(Il2CppType.Of<Projectile>(), Il2CppType.Of<PrefabGUID>()))
                {
                    if (!EM.HasComponent<EntityOwner>(e) || EM.GetComponentData<EntityOwner>(e).Owner != me || !seen.Add(e)) continue;
                    int g = Tools.GuidOf(e);
                    if (g == barb) axes++; else if (ripP != 0 && g == ripP) rips++;
                }
                if (stage == "Q then E" && !second && stuckAt >= 0f && sec - stuckAt >= 1.5f)
                {
                    second = true; p0 = Tools.Position(me); most = 0f;
                    try { Cast(me, user, index, ripG, Tools.Position(thug)); } catch (Exception ex) { threw = ex.Message; }
                }
                sec += Time.deltaTime;
                yield return null;
            }
            foreach (string note in Returns.Notes) Line($"player, {stage}: {note}");
            string what = $"player, {stage}{(threw != null ? " (the cast threw " + threw + ")" : "")}: the player looked {F(off)} deg off the thug; {axes} barbed axe(s) and {rips} axe(s) of «Вырывание» thrown; " +
                $"wounds: barb {Returns.LabWounds[barb]}, bleed {Returns.LabWounds[stuck]}, burst {Returns.LabWounds[burst]}{(ripP != 0 ? $", rip axe {Returns.LabWounds[ripP]}" : "")}; the thug {F(hp0)} -> {F(Health(thug))} hp; " +
                $"axe sits from {F(stuckAt)} s, {Returns.Cuts - cuts0} cut effect(s) shown on the thug; bleed on the thug {F(bleedFirst)}..{F(bleedLast)} s; the mark on the player {F(markFirst)}..{F(markLast)} s; torn out at {F(ripAt)} s; " +
                $"flights back {Returns.Started - started0}, came back by itself {Returns.CameBack - back0}, caught {Returns.Caught - caught0}, flashes {Returns.Flashes - flashes0}; the player moved {F(most)} m; " +
                $"catch effect {(Find(me, catchBuff) != Entity.Null ? "on" : "not on")} the player";
            // the bot walks and turns on its own between the order and the throw: a throw that flew past is thrown again
            if (q && stuckAt < 0f && tried.GetValueOrDefault(stage) < 3)
            {
                tried[stage] = tried.GetValueOrDefault(stage) + 1;
                Line(what + " - it flew past the thug; again");
                stages.Insert(si + 1, stage);
                float pause = 0f; while (pause < 9f) { Tools.Wake(thug); pause += Time.deltaTime; yield return null; }
                continue;
            }
            switch (stage)
            {
                case "Q alone":
                case "Q after E":
                    Check(axes == 1 && rips == 0 && stuckAt >= 0f && bleedFirst >= 0f && bleedLast - bleedFirst > 4f && Returns.LabWounds[stuck] >= 4 && Returns.Cuts - cuts0 >= 4 && Returns.Rips == rips0 && Returns.CameBack == back0 + 1 && markFirst < 0f, what);
                    Line($"player, {stage}: on the thug while it bled: {onThug}");
                    break;
                case "Q then E":
                    Check(axes == 1 && rips == 0 && stuckAt >= 0f && bleedFirst >= 0f && ripAt >= 0f && Returns.LabWounds[burst] >= 1 && Returns.CameBack == back0 && bleedLast < ripAt + 0.3f && markLast - markFirst < 1f && most > 3f && Returns.Started == started0 + 1
                          && Find(me, catchBuff) != Entity.Null, what);
                    break;
                default:
                    Check(axes == 0 && rips == 0 && markFirst >= 0f && markLast - markFirst < 1f && most > 3f && Returns.Started == started0, what);
                    break;
            }
            float rest = 0f; while (rest < 9f) { Tools.Wake(thug); rest += Time.deltaTime; yield return null; }
        }
        if (Tools.Exists(thug)) DestroyUtility.Destroy(EM, thug, DestroyDebugReason.None, "", 0);
    }
}
