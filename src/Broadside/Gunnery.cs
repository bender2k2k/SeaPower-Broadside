using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Gunnery under sail. The game lays a gun as a modern director would: it knows the range exactly and its pattern
    /// grows only in proportion to the range, so a broadside hits nearly as well at 1,000 yards as at 300. A gun of 1805
    /// was laid by eye from a rolling deck:
    /// <list type="bullet">
    /// <item>the range is guessed, once for the whole broadside of a deck (RangeEstimateError): the guns all go over or
    /// all fall short together. Close to, with the gun laid level at the hull, the guess hardly matters; beyond point
    /// blank every yard of error is a wrong elevation, and the ball flies over or plunges short;</item>
    /// <item>each gun is fired at a moment of the roll that is never quite right (LayErrorDeg, up and down), and
    /// trained with handspikes only roughly (TrainErrorDeg, left and right).</item>
    /// </list>
    /// The errors are angles at the gun, so the miss grows with the range, and faster than the range beyond point
    /// blank. The trajectories follow the period range tables (HistoricalBallistics).
    /// </summary>
    internal static class Gunnery
    {
        sealed class Volley { public ObjectBase Target; public double Last = -1e9; public float BiasUnity; }
        static readonly ConditionalWeakTable<WeaponSystemGun, Volley> Volleys = new ConditionalWeakTable<WeaponSystemGun, Volley>();
        static readonly ConditionalWeakTable<AmmunitionParameters, object> Scaled = new ConditionalWeakTable<AmmunitionParameters, object>();
        static FieldInfo _deviationOn;
        static int _logged;

        public static void Install(Harmony h)
        {
            try
            {
                var t = AccessTools.TypeByName("DM") ?? AccessTools.TypeByName("SeaPower.DM");
                _deviationOn = t != null ? AccessTools.Field(t, "_gunsDeviation") : null;
                var dev = AccessTools.Method(typeof(WeaponSystemGun), "DeviateByCEP");
                if (dev != null) { h.Patch(dev, postfix: new HarmonyMethod(typeof(Gunnery), nameof(DevPost))); Plugin.Log("patched WeaponSystemGun.DeviateByCEP (laying by eye)"); }
                else Plugin.Log("gunnery: DeviateByCEP not found");
                var tab = AccessTools.Method(typeof(GunBallistics), nameof(GunBallistics.GetTable), new[] { typeof(AmmunitionParameters) });
                if (tab != null) { h.Patch(tab, prefix: new HarmonyMethod(typeof(Gunnery), nameof(TablePre))); Plugin.Log("patched GunBallistics.GetTable (service charges)"); }
            }
            catch (Exception e) { Plugin.Log("gunnery: " + e.Message); }
        }

        /// <summary>
        /// Ballistics from the period range tables, set once per round before its fire table is built (cached by round).
        /// The game's trajectory is gravity plus a drag fitted so that the greatest reach (at the best elevation) is the
        /// one given; the reach below is the one that, at the muzzle velocity given, reproduces the table.
        /// <list type="bullet">
        /// <item>Long guns, full charge (a third of the shot's weight): 485 m/s (1,600 ft/s). Fitted on the 32-pounder
        /// (point blank 400 yd, 1 deg 820, 2 deg 1,200, 3 deg 1,500; from about 8 ft above the water); the other calibres
        /// with the drag of a ball of their weight (the smaller the ball, the more it slows).</item>
        /// <item>Carronades (68-pdr; the Spanish obusiers), small charge: 300 m/s, about half the long gun's range at the
        /// same elevation.</item>
        /// <item>Double, chain and grape: the ball's figures times the same ratios the rounds had in their ini.</item>
        /// </list>
        /// </summary>
        static void TablePre(AmmunitionParameters ap)
        {
            try
            {
                if (ap == null || !Weapons.Parse(ap._ammunitionFileName, out string kind, out string cal)) return;
                if (Scaled.TryGetValue(ap, out _)) return;
                Scaled.Add(ap, null);
                float v0 = ap._muzzleVelocityInUnity, g0 = ap._gravity;
                if (v0 <= 0f || g0 <= 0f) return;
                float vM, reachM;
                if (Plugin.HistoricalBallistics.Value && Historical(cal, kind, out vM, out reachM)) { }
                else { vM = v0 / U; reachM = v0 * v0 / g0 / U; }
                vM *= Mathf.Clamp(Plugin.MuzzleVelocityFactor.Value, 0.3f, 1.5f);
                reachM *= Mathf.Clamp(Plugin.ReachFactor.Value, 0.3f, 1.5f);
                float v2 = vM * U, reach2 = reachM * U;
                ap._muzzleVelocityInUnity = v2;
                ap._muzzleVelocityInMeterPerSecond = vM;
                ap._gravity = v2 * v2 / reach2;
                GunBallistics.Invalidate(ap._ammunitionFileName);
                if (_logged++ < 40) Plugin.Log($"gunnery: {ap._ammunitionFileName} {v0 / U:F0} m/s reach {v0 * v0 / g0 / U:F0} m -> {vM:F0} m/s reach {reachM:F0} m");
            }
            catch (Exception e) { Plugin.Log("gunnery table: " + e.Message); }
        }

        const float U = 0.0148809375f;     // unity units per metre

        /// <summary>Muzzle velocity (m/s) and fitted greatest reach (m) of a round, from the range tables.</summary>
        static bool Historical(string cal, string kind, out float v, out float reach)
        {
            v = reach = 0f;
            string c = cal.ToLowerInvariant();
            int i = c.IndexOf("pdr"); if (i <= 0) return false;
            int j = i; while (j > 0 && char.IsDigit(c[j - 1])) j--;
            if (!int.TryParse(c.Substring(j, i - j), out int w) || w <= 0) return false;
            bool carronade = c.Contains("obus") || c.Contains("carr") || w >= 42;
            if (carronade) { v = 300f; reach = 1204f * Mathf.Pow(w, 0.2036f); }
            else { v = 485f; reach = 1428f * Mathf.Pow(w, 0.2465f); }
            switch (kind)
            {
                case "double": v *= 0.72f; reach *= 0.57f; break;
                case "chain": v *= 0.75f; reach *= 0.54f; break;
                case "grape": v *= 0.79f; reach *= 0.40f; break;
            }
            return true;
        }

        static void DevPost(WeaponSystemGun __instance)
        {
            try
            {
                if (_deviationOn != null && !(bool)_deviationOn.GetValue(null)) return;
                var ap = __instance._ammoForEngage?._ap;
                if (ap == null || !Weapons.Parse(ap._ammunitionFileName, out _, out _)) return;
                var tgt = __instance._targetObject;
                if (tgt == null || tgt.isAirTarget() || __instance._mountObject == null) return;
                Vector3 los = ((Component)tgt).transform.position - __instance._mountObject.transform.position; los.y = 0f;
                float r = los.magnitude; if (r < 1e-4f) return;
                Vector3 fwd = los / r, right = Vector3.Cross(Vector3.up, fwd);

                // one guess of the range for the whole broadside of this deck
                var v = Volleys.GetOrCreateValue(__instance);
                double now = GameTime.missionElapsedTime;
                if (v.Target != tgt || now - v.Last > Plugin.VolleyGapS.Value)
                {
                    v.Target = tgt;
                    v.BiasUnity = Gauss() * Plugin.RangeEstimateError.Value * r;
                }
                v.Last = now;

                float elev = Gauss() * Plugin.LayErrorDeg.Value * Mathf.Deg2Rad;
                float dRdEl = RangePerRadian(GunBallistics.GetTable(ap), r);
                if (dRdEl > 1e-5f) elev += v.BiasUnity / dRdEl;        // the elevation the wrong range calls for
                float train = Gauss() * Plugin.TrainErrorDeg.Value * Mathf.Deg2Rad;

                // angles at the gun: up/down and left/right at the target, growing with the range
                Vector3 off = Vector3.up * (r * Mathf.Tan(elev)) + right * (r * Mathf.Tan(train));
                __instance._projectileAimGeoPosition = __instance._projectileAimGeoPosition.OffsetByGridVector(off);
            }
            catch (Exception e) { if (_logged++ < 20) Plugin.Log("gunnery: " + e.Message); }
        }

        /// <summary>How much farther the ball goes per radian more of elevation, at this range (fire table).</summary>
        static float RangePerRadian(GunBallistics.FireTable t, float r)
        {
            if (t == null || t._rangeUnity == null || t._rangeUnity.Length < 2) return 0f;
            var rs = t._rangeUnity; var es = t._elevationRad;
            int i = 1; while (i < rs.Length - 1 && rs[i] < r) i++;
            float d = (rs[i] - rs[i - 1]) / Mathf.Max(es[i] - es[i - 1], 1e-6f);
            return Mathf.Max(d, 0f);
        }

        public static float GaussPublic() => Gauss();

        /// <summary>A normal deviate, cut at three sigma.</summary>
        static float Gauss()
        {
            float u1 = Mathf.Max(UnityEngine.Random.value, 1e-7f), u2 = UnityEngine.Random.value;
            float z = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
            return Mathf.Clamp(z, -3f, 3f);
        }
    }
}
