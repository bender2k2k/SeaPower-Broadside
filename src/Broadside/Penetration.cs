using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// 0.5.2 (27/11/2026): round shot against a wooden side. A ball does little to the structure of a ship and a
    /// great deal to her people, her guns and her rig; whether it does anything at all depends on whether it gets through.
    /// <list type="bullet">
    /// <item>Penetration of oak, from the period figures: a 32-pounder (full charge) 42 in at 100 yd and 31.5 in at 400 yd;
    /// an 18-pounder nearly 30 in at 400 yd and over 12 in at 1,000 yd. Fitted as P = c x D x v^1.7 (D the ball's diameter,
    /// v its striking velocity), with v falling off with range as for a ball of its weight (the smaller, the faster).</item>
    /// <item>The side: estimated from the displacement (a 74 about 22 in, a frigate 14-16, a sloop 9-10, a schooner 6-7;
    /// merchant built a quarter lighter), or SideInches in the ship's [Sail] section.</item>
    /// <item>Stuck in the timbers (P under the side): almost nothing to the hull, a few splinters. Through: a third of the
    /// game's damage, men down by splinters (more in a crowded ship). Through and through a small hull: more damage the
    /// more the ball outclasses her. Raking: men and guns, the hull only by the square root of the factor (Patches).</item>
    /// <item>Grape and canister: nothing to the hull; a slaughter at pistol shot, falling away fast beyond 200 m.</item>
    /// </list>
    /// </summary>
    internal static class Penetration
    {
        internal sealed class Result { public float Structure = 1f, Men = 1f; public string Kind = ""; }

        static readonly Dictionary<string, int> _logged = new Dictionary<string, int>();

        public static Result Judge(Blastzone b, AmmunitionParameters ap, ObjectBase target, float rake)
        {
            if (!Plugin.PenetrationOn.Value || ap == null || target == null) return null;
            string n = ap._ammunitionFileName ?? "";
            if (!Weapons.Parse(n, out string kind, out string cal)) return null;          // shells, rockets, modern rounds: the game's
            int w = Pounds(cal); if (w <= 0) return null;
            float range = Range(b, target);
            var r = new Result();
            if (kind == "grape")
            {
                r.Structure = Plugin.GrapeHull.Value;
                r.Men = Mathf.Clamp(1.6f - range / 250f, 0.15f, 1.5f);
                r.Kind = $"grape at {range:0} m";
                Log(target, n, r); return r;
            }
            if (kind == "chain") return null;                                              // the rig (Patches); the hull as the game has it
            if (!SailLink.Hull(target, out float disp, out float lwl, out int comp, out float side)) return null;
            bool merchant = Runner.Ships.TryGetValue(target, out var sh) && sh.Merchant;
            if (side <= 0f) side = SideInches(disp, merchant);
            float tEff = side * UnityEngine.Random.Range(0.6f, 1.15f);                    // a port lid, a wale, the upper works
            float p = PenetrationIn(ap, w, range);
            float ratio = p / Mathf.Max(1f, tEff);
            float dens = comp / Mathf.Max(10f, lwl);                                       // men per metre of her length
            float crowd = Mathf.Clamp(Mathf.Sqrt(dens / 8f), 0.5f, 1.5f);
            if (ratio < 1f)
            {
                r.Structure = Plugin.StuckHull.Value; r.Men = 0.25f * crowd; r.Kind = "stuck in the timbers";
            }
            else if (ratio < 2.5f)
            {
                r.Structure = Plugin.ThroughHull.Value; r.Men = crowd; r.Kind = "through her side";
            }
            else
            {
                r.Structure = Mathf.Min(1.2f, Plugin.ThroughHull.Value + 0.2f * (ratio - 2.5f)); r.Men = 1.2f * crowd; r.Kind = "through and through";
            }
            r.Kind += $" ({p:0} in of oak against {tEff:0}, {range:0} m{(rake > 1f ? ", raking" : "")})";
            Log(target, n, r);
            return r;
        }

        /// <summary>Oak a ball goes through (inches) at this range.</summary>
        public static float PenetrationIn(AmmunitionParameters ap, int pounds, float rangeM)
        {
            float d = 6.4f * Mathf.Pow(pounds / 32f, 1f / 3f);                             // ball diameter, inches
            float v0 = ap._muzzleVelocityInMeterPerSecond > 50f ? ap._muzzleVelocityInMeterPerSecond : 485f;
            float k = 6.1e-4f * 6.4f / d;                                                  // velocity falls as exp(-k x) for a ball of this size
            float v = v0 * Mathf.Exp(-k * Mathf.Max(0f, rangeM));
            return Plugin.PenetrationFactor.Value * 42f * (d / 6.4f) * Mathf.Pow(v / 459f, 1.7f);
        }

        /// <summary>Thickness of her side at the gun deck (inches), from her displacement.</summary>
        public static float SideInches(float dispT, bool merchant)
        {
            float t = 0.9f * Mathf.Pow(Mathf.Max(20f, dispT), 0.4f);
            return merchant ? 0.75f * t : t;
        }

        static float Range(Blastzone b, ObjectBase target)
        {
            try
            {
                var l = Patches._launcher != null ? Patches._launcher(b) : null;
                if (l != null && l != target) return Vector3.Distance(((Component)l).transform.position, ((Component)target).transform.position) / 0.0148809375f;
            }
            catch { }
            return 400f;
        }

        static int Pounds(string cal)
        {
            string c = cal.ToLowerInvariant(); int i = c.IndexOf("pdr"); if (i <= 0) return 0;
            int j = i; while (j > 0 && char.IsDigit(c[j - 1])) j--;
            return int.TryParse(c.Substring(j, i - j), out int w) ? w : 0;
        }

        static void Log(ObjectBase target, string round, Result r)
        {
            string key = round + "|" + r.Kind.Split('(')[0];
            _logged.TryGetValue(key, out int k); _logged[key] = k + 1;
            if (k < 3 || k % 50 == 0) Plugin.Log($"{Names.Of(target)}: {round} {r.Kind} -> hull x{r.Structure:0.00}, men x{r.Men:0.00}");
        }
    }
}
