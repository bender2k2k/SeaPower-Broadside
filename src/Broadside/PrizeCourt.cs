using System;
using System.Collections.Generic;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// The prize court, for Task Force Mode campaigns (0.5.3).
    /// The game lets a mission give the player ships: an enemy vessel marked JoinTaskForce=True that is still afloat at the
    /// end joins his task force, whoever she belongs to. Under sail only a prize joins: an enemy marked JoinTaskForce
    /// that was not taken (struck or carried by boarding, i.e. passed to the player's side) stays the enemy's, and a ship
    /// of the player's that the enemy took is lost. Done just before the game writes the state of the campaign units:
    /// a unit whose campaign tag is taken off is written as gone.
    /// In the next missions, a prize kept in the task force flies her new owner's colours.
    /// </summary>
    internal static class PrizeCourt
    {
        const string JoinPrefix = "tf_join_";
        static readonly HashSet<ObjectBase> StartedOurs = new HashSet<ObjectBase>();
        static readonly HashSet<ObjectBase> Dressed = new HashSet<ObjectBase>();
        static object _mission; static double _dressAt = -1;

        public static void Install(Harmony h)
        {
            try
            {
                var m = AccessTools.Method(AccessTools.TypeByName("SeaPower.LinearCampaign"), "SavePersistentDataFromMission");
                if (m == null) { Plugin.Log("prize court: LinearCampaign.SavePersistentDataFromMission not found, off"); return; }
                h.Patch(m, prefix: new HarmonyMethod(typeof(PrizeCourt), nameof(BeforeSave)));
                Plugin.Log("prize court installed");
            }
            catch (Exception e) { Plugin.Log("prize court install: " + e.Message); }
        }

        /// <summary>From the runner, every scan (3 s): remembers the player's own ships and dresses the prizes kept.</summary>
        public static void Scan(ObjectsManager om)
        {
            var ptf = Globals._playerTaskforce;
            if (!ReferenceEquals(ptf, _mission)) { _mission = ptf; StartedOurs.Clear(); Dressed.Clear(); _dressAt = GameTime.missionElapsedTime + 5.0; }
            if (ptf == null) return;
            foreach (var u in om._listOfAllUnits)
            {
                if (!(u is Vessel) || u.IsDestroyed) continue;
                if (u._taskforce == ptf && !string.IsNullOrEmpty(u._campaignTag) && !u._campaignTag.StartsWith(JoinPrefix) && !Struck(u))
                    StartedOurs.Add(u);
            }
            if (!Plugin.PrizeColours.Value || _dressAt < 0 || GameTime.missionElapsedTime < _dressAt) return;
            _dressAt = -1;
            if (InCampaign()) Dress(ptf);          // 0.5.9: never in a single mission, where allied squadrons sail under their own flags
        }

        /// <summary>Only a Task Force campaign keeps prizes from one mission to the next.</summary>
        static bool InCampaign()
        {
            try { var m = AccessTools.Method(AccessTools.TypeByName("SeaPower.LinearCampaign"), "InstanceExists"); return m != null && (bool)m.Invoke(null, null); }
            catch { return false; }
        }

        static bool Struck(ObjectBase u) => Runner.Ships.TryGetValue(u, out var s) && s.Struck;

        static string NationOf(ObjectBase u) { try { return u._obp._nation ?? ""; } catch { return ""; } }

        /// <summary>A prize kept from an earlier mission is a ship of the player's of another nation: she hoists the
        /// colours of the player's own ships (those of the nation most of his ships, or his first, belong to).</summary>
        static void Dress(Taskforce ptf)
        {
            var ours = new List<ObjectBase>(); var count = new Dictionary<string, int>();
            foreach (var u in ptf._taskforceVessels) { if (u == null || u.IsDestroyed) continue; ours.Add(u); var n = NationOf(u); count[n] = count.TryGetValue(n, out var c) ? c + 1 : 1; }
            if (ours.Count < 2) return;
            string nation = !string.IsNullOrEmpty(ptf.Nation) && count.ContainsKey(ptf.Nation) ? ptf.Nation : NationOf(ours[0]);
            ObjectBase model = ours.Find(u => NationOf(u) == nation);
            if (model == null) return;
            foreach (var u in ours)
            {
                if (NationOf(u) == nation || Dressed.Contains(u) || string.IsNullOrEmpty(u._campaignTag)) continue;
                Dressed.Add(u); Colours.Hoist(u, model);
                Plugin.Log($"prize court: {Names.Of(u)} ({NationOf(u)}) flies the colours of her owner ({nation})");
            }
        }

        static void BeforeSave()
        {
            try
            {
                if (!Plugin.PrizeCourtOn.Value) return;
                var ptf = Globals._playerTaskforce; var om = Singleton<ObjectsManager>.Instance;
                if (ptf == null || om?._listOfAllUnits == null) return;
                int kept = 0, refused = 0, lost = 0;
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null || u.IsDestroyed || !(u is Vessel) || string.IsNullOrEmpty(u._campaignTag)) continue;
                    bool join = u._campaignTag.StartsWith(JoinPrefix, StringComparison.OrdinalIgnoreCase);
                    bool oursNow = u._taskforce == ptf;
                    if (join && !oursNow)
                    {
                        Plugin.Log($"prize court: {Names.Of(u)} was not taken - she stays with her own side ({u._campaignTag})");
                        u._campaignTag = null; refused++;
                    }
                    else if (join) { Plugin.Log($"prize court: {Names.Of(u)} condemned as good prize, joins the task force"); kept++; }
                    else if (!oursNow && StartedOurs.Contains(u))
                    {
                        Plugin.Log($"prize court: {Names.Of(u)} was taken by the enemy - lost to the task force");
                        u._campaignTag = null; lost++;
                    }
                }
                Plugin.Log($"prize court: {kept} prize(s) condemned, {refused} enemy ship(s) not taken, {lost} of ours lost to the enemy");
            }
            catch (Exception e) { Plugin.Log("prize court: " + e); }
        }
    }
}
