using System;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Striking the colours. After every broadside she receives (a burst of hits ended by a lull), an AI ship's captain
    /// weighs her state - hull damage, men down, masts gone, being raked, fire aboard, how good her people are - and may
    /// strike: she passes to the side of the ship that beat her, with no crew of her own to work her (her people are now
    /// prisoners): guns silent, canvas in, colours down. A prize crew put aboard (Boarding Parties) can sail her.
    /// The player's ships never strike on their own: the menu has "Strike the colours".
    /// </summary>
    internal partial class Ship
    {
        public bool Struck;
        int _burst; double _lastHit = -1; bool _burstRaked; ObjectBase _lastHitter;
        static AccessTools.FieldRef<Blastzone, ObjectBase> _launch;

        public void OnHit(Blastzone b, bool raked)
        {
            _burst++; _lastHit = GameTime.missionElapsedTime; _burstRaked |= raked;
            try { _launch ??= AccessTools.FieldRefAccess<Blastzone, ObjectBase>("_launchPlatform"); var l = _launch(b); if (l != null) _lastHitter = l; } catch { }
        }

        void SurrenderWatch(double now)
        {
            if (Struck || _burst == 0 || now - _lastHit < 6.0) return;
            int hits = _burst; bool raked = _burstRaked; _burst = 0; _burstRaked = false;
            if (hits < 4 || IsPlayer || _lastHitter == null || !Enemy(_lastHitter)) return;
            float harm = 0f; try { var c = V.Compartments; if (c != null) harm = Mathf.Clamp01(1f - c.IntegrityPercentage / 100f); } catch { }
            float lost = SailLink.Losses(V);
            int masts = SailLink.MastsLost(V);
            bool fire = false; try { foreach (var sc in V.Compartments._systemCompartments) if (sc.FireState >= DamageValues.FireType.Moderate) fire = true; } catch { }
            float s = 0.6f * harm + 1.0f * lost + 0.12f * masts + (raked ? 0.08f : 0f) + (fire ? 0.05f : 0f) + (MagazineThreatened ? 0.1f : 0f);
            try
            {
                switch (V._crew.OverallSkill)
                {
                    case ObjectBase.CrewSkill.Green: s += 0.08f; break;
                    case ObjectBase.CrewSkill.Veterans: s -= 0.05f; break;
                    case ObjectBase.CrewSkill.Ultra: s -= 0.1f; break;
                }
            }
            catch { }
            float p = s < Plugin.StrikeThreshold.Value ? 0f : Mathf.Min(0.5f, (s - Plugin.StrikeThreshold.Value) * 1.2f);
            float roll = UnityEngine.Random.value;
            Plugin.Log($"{Name}: broadside received ({hits} hits{(raked ? ", raked" : "")}): hull {harm:P0}, men down {lost:P0}, masts lost {masts}{(fire ? ", fire" : "")} -> morale {s:0.00}, strikes on {p:P0} (roll {roll:0.00})");
            if (roll < p) Strike(_lastHitter, "after a broadside from " + Names.Of(_lastHitter));
        }

        /// <summary>She strikes her colours to the side of `captor`.</summary>
        public void Strike(ObjectBase captor, string why)
        {
            if (Struck || captor == null) return;
            Struck = true;
            var to = captor._taskforce;
            Plugin.Log($"{Name} STRIKES her colours to {Names.Of(captor)} ({why})");
            Ui.Alert(V, $"{Name} has struck her colours to {Names.Of(captor)}!");
            if (V._taskforce != Globals._playerTaskforce) Ui.Alert(captor, $"{Name} has struck her colours to {Names.Of(captor)}!");
            try { V.CeaseFire(false, true, false, true, false, true); } catch { }
            try { V.TransferToTaskforce(to, true, true, true); } catch (Exception e) { Plugin.Log("strike transfer: " + e.Message); }
            try { V.SetWeaponStatus((ObjectBase.WeaponStatus)2, false); } catch { }
            try { V.setTelegraph(0); } catch { }
            Colours.Hoist(V, captor);
            SailLink.SetPrizeCrew(V, 0, "struck");
            Release("struck");
        }

        /// <summary>The nearest enemy ship, to whom the player's ship strikes.</summary>
        public ObjectBase NearestEnemyShip()
        {
            ObjectBase best = null; float bd = float.MaxValue; Vector3 p = ((Component)V).transform.position;
            foreach (var o in Runner.Ships.Keys)
            {
                if (o == null || o == V || o.IsDestroyed || !Enemy(o)) continue;
                float d = (((Component)o).transform.position - p).sqrMagnitude; if (d < bd) { bd = d; best = o; }
            }
            return best;
        }
    }
}
