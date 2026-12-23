using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Sea mortars (bomb vessels, mortar batteries). Rounds are recognised by name: &lt;mod&gt;_&lt;shell|carcass&gt;_&lt;bore&gt;in
    /// (gra_shell_13in, gra_carcass_10in).
    /// <list type="bullet">
    /// <item><b>Fixed elevation, range by the charge.</b> The sea mortar was bedded at 45 degrees and the range was
    /// governed by the powder: Falconer's "Practice for sea-mortars" (1780) gives, for the 13-inch, 3 lb for 612 yards
    /// in 12 seconds up to 31 lb 8 oz for 4,085 yards in 31 seconds - range = 3.89 x flight squared (metres, seconds)
    /// throughout, i.e. a vacuum trajectory at 45 degrees under 7.77 m/s2. The fire table built here follows it: one
    /// elevation, a muzzle velocity per range, the flight time of the table. The shell climbs to a quarter of its range
    /// and comes down steeply.</item>
    /// <item><b>Ranging.</b> The range to a battery or a town was judged once (MortarRangeEstimate) and then corrected
    /// shell by shell by watching the fall of the shot (MortarCorrection): against a target that keeps still, the
    /// bombardment settles on it. A target that moves, or a bomb vessel that shifts her berth, means judging it anew.
    /// The game's exact lead on a moving ship is spoiled (MortarLeadError): mortars were for fortresses and anchored
    /// fleets, not for ships under way.</item>
    /// <item><b>Each shell</b> scatters by the powder and the bedding (MortarRangeScatter, MortarTrainErrorDeg), more
    /// from a vessel under way (MortarUnderWayFactor).</item>
    /// <item><b>Fuses</b> were cut by hand: some burst high in the air, harmlessly (MortarEarlyBurst).</item>
    /// <item><b>Carcasses</b> (incendiary) set on fire what they hit; shells burst in the hold.</item>
    /// </list>
    /// </summary>
    internal static class Mortar
    {
        const float U = 0.0148809375f;     // unity units per metre

        sealed class Fall { public ObjectBase Target; public float Bias; public int Shots; public Vector3 Own, Tgt; }
        static readonly ConditionalWeakTable<WeaponSystemGun, Fall> Falls = new ConditionalWeakTable<WeaponSystemGun, Fall>();
        static readonly ConditionalWeakTable<Projectile, object> Bursts = new ConditionalWeakTable<Projectile, object>();
        static readonly Dictionary<string, GunBallistics.FireTable> Tables = new Dictionary<string, GunBallistics.FireTable>();
        static AccessTools.FieldRef<WeaponSystemGun, float> _missF;
        static AccessTools.FieldRef<Projectile, Vector3> _v0F, _gravF, _startF, _newPosF;
        static AccessTools.FieldRef<Projectile, float> _tMaxF, _hMaxF;
        static AccessTools.FieldRef<Projectile, bool> _canMaxF, _maxReachedF, _blastF;
        static AccessTools.FieldRef<Projectile, double> _fireTimeF;
        static AccessTools.FieldRef<Projectile, Projectile.State> _stateF;
        static int _logged;

        /// <summary>"gra_carcass_13in" -> ("carcass", "13in").</summary>
        public static bool Parse(string ammo, out string kind, out string bore)
        {
            kind = bore = null; if (string.IsNullOrEmpty(ammo)) return false;
            var p = ammo.Split('_'); if (p.Length < 3) return false;
            kind = p[p.Length - 2]; bore = p[p.Length - 1];
            if (kind != "shell" && kind != "carcass") return false;
            return bore.Length > 2 && bore.EndsWith("in") && char.IsDigit(bore[0]);
        }

        /// <summary>Bore in inches (13 for "13in").</summary>
        public static float Inches(string bore) { float.TryParse(bore.Substring(0, bore.Length - 2), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float i); return i > 0f ? i : 10f; }

        public static void Install(Harmony h)
        {
            try
            {
                _missF = AccessTools.FieldRefAccess<WeaponSystemGun, float>("_lastPatternMissUnity");
                _v0F = AccessTools.FieldRefAccess<Projectile, Vector3>("_initialVelocity");
                _gravF = AccessTools.FieldRefAccess<Projectile, Vector3>("_gravity");
                _startF = AccessTools.FieldRefAccess<Projectile, Vector3>("_startPosition");
                _newPosF = AccessTools.FieldRefAccess<Projectile, Vector3>("_newPos");
                _tMaxF = AccessTools.FieldRefAccess<Projectile, float>("_timeToMaxHeight");
                _hMaxF = AccessTools.FieldRefAccess<Projectile, float>("_maxHeight");
                _canMaxF = AccessTools.FieldRefAccess<Projectile, bool>("_canReachMaxHeight");
                _maxReachedF = AccessTools.FieldRefAccess<Projectile, bool>("_maxHeightReached");
                _blastF = AccessTools.FieldRefAccess<Projectile, bool>("_createBlastzone");
                _fireTimeF = AccessTools.FieldRefAccess<Projectile, double>("_fireTime");
                _stateF = AccessTools.FieldRefAccess<Projectile, Projectile.State>("_state");

                P(h, AccessTools.Method(typeof(GunBallistics), nameof(GunBallistics.GetTable), new[] { typeof(AmmunitionParameters) }), nameof(TablePre), null);
                P(h, AccessTools.Method(typeof(WeaponSystemGun), "AlignTurret"), nameof(AlignPre), null);
                P(h, AccessTools.Method(typeof(WeaponSystemGun), "DeviateByCEP"), nameof(DevPre), null);
                P(h, AccessTools.Method(typeof(Projectile), nameof(Projectile.fire)), null, nameof(FirePost));
                P(h, AccessTools.Method(typeof(Projectile), nameof(Projectile.MoveProjectile)), null, nameof(MovePost));
            }
            catch (Exception e) { Plugin.Log("mortars: " + e.Message); }
        }

        static void P(Harmony h, System.Reflection.MethodBase m, string pre, string post)
        {
            if (m == null) { Plugin.Log($"mortars: patch target not found ({pre ?? post})"); return; }
            h.Patch(m, prefix: pre != null ? new HarmonyMethod(typeof(Mortar), pre) { priority = Priority.High } : null,
                       postfix: post != null ? new HarmonyMethod(typeof(Mortar), post) : null);
            Plugin.Log($"patched {m.DeclaringType?.Name}.{m.Name} (mortars)");
        }

        static bool IsMortar(AmmunitionParameters ap) => ap != null && Parse(ap._ammunitionFileName, out _, out _);

        // ------------------------------------------------------------------ the fire table: 45 degrees, range by the charge
        static bool TablePre(AmmunitionParameters ap, ref GunBallistics.FireTable __result)
        {
            try
            {
                if (!IsMortar(ap)) return true;
                if (!Tables.TryGetValue(ap._ammunitionFileName, out var t)) { t = Build(ap); Tables[ap._ammunitionFileName] = t; }
                if (t == null) return true;
                __result = t;
                return false;
            }
            catch (Exception e) { Plugin.Log("mortar table: " + e.Message); return true; }
        }

        static GunBallistics.FireTable Build(AmmunitionParameters ap)
        {
            float rMax = ap._launchRangesInUnity.y;                       // MaxRange of the ini: the full charge
            if (rMax <= 0f) return null;
            float th = Mathf.Clamp(Plugin.MortarElevationDeg.Value, 30f, 70f) * Mathf.Deg2Rad;
            float g = Mathf.Max(1f, Plugin.MortarGravity.Value) * U;
            float rMin = Mathf.Clamp(Plugin.MortarMinRangeM.Value * U, 0.05f * rMax, 0.8f * rMax);
            float s2 = Mathf.Sin(2f * th), c2 = Mathf.Cos(2f * th);
            const int N = 80;
            var t = new GunBallistics.FireTable
            {
                _gravity = g, _dragCoefficient = 0f,
                _elevationRad = new float[N], _rangeUnity = new float[N], _timeOfFlight = new float[N], _impactAngleRad = new float[N],
                _impactHorizontalSpeed = new float[N], _dRangeDElevation = new float[N], _dRangeDVelocity = new float[N],
                _minRange = rMin, _maxRange = rMax,
                _azimuthJitterRad = 1e-4f, _elevationJitterRad = 1e-5f, _velocitySpreadFraction = 3e-4f
            };
            for (int i = 0; i < N; i++)
            {
                float r = Mathf.Lerp(rMin, rMax, i / (float)(N - 1));
                float v = Mathf.Sqrt(g * r / s2);
                t._elevationRad[i] = th;
                t._rangeUnity[i] = r;
                t._timeOfFlight[i] = 2f * v * Mathf.Sin(th) / g;
                t._impactAngleRad[i] = th;
                t._impactHorizontalSpeed[i] = v * Mathf.Cos(th);
                t._dRangeDElevation[i] = 2f * v * v * c2 / g;
                t._dRangeDVelocity[i] = 2f * v * s2 / g;
            }
            t._muzzleVelocity = Mathf.Sqrt(g * rMax / s2);
            ap._launchRangesInUnity = new Vector2(rMin, rMax);          // the AI does not engage inside the least charge
            Plugin.Log($"mortar: {ap._ammunitionFileName} {rMin / U:0}-{rMax / U:0} m at {th * Mathf.Rad2Deg:0} deg, flight {t._timeOfFlight[0]:0.0}-{t._timeOfFlight[N - 1]:0.0} s, full charge {t._muzzleVelocity / U:0} m/s");
            return t;
        }

        /// <summary>Inside the least charge or beyond the full one there is no shot (and never the game's direct-fire fallback).</summary>
        static bool AlignPre(WeaponSystemGun __instance, Vector3 targetPosition, ref bool __result)
        {
            try
            {
                var ap = __instance._ammoForEngage?._ap; if (!IsMortar(ap) || __instance._mountObject == null) return true;
                var t = GunBallistics.GetTable(ap); if (t == null) return true;
                Vector3 d = targetPosition - __instance._mountObject.transform.position; d.y = 0f;
                float r = d.magnitude;
                if (r >= t._minRange && r <= t._maxRange) return true;
                __result = false;
                return false;
            }
            catch { return true; }
        }

        // ------------------------------------------------------------------ where the shell falls
        static bool DevPre(WeaponSystemGun __instance)
        {
            try
            {
                var ap = __instance._ammoForEngage?._ap;
                if (!IsMortar(ap)) return true;
                var tgt = __instance._targetObject;
                if (tgt == null || __instance._mountObject == null) return true;
                Vector3 own = __instance._mountObject.transform.position, at = ((Component)tgt).transform.position;
                Vector3 los = at - own; los.y = 0f;
                float r = los.magnitude; if (r < 1e-4f) return true;
                Vector3 fwd = los / r, right = Vector3.Cross(Vector3.up, fwd);

                // the range judged once, then corrected by watching each fall; judged anew when either party moves
                var f = Falls.GetOrCreateValue(__instance);
                float moved = Mathf.Max(Flat(own - f.Own), Flat(at - f.Tgt)) / U;
                if (f.Target != tgt || moved > Plugin.MortarRerangeM.Value)
                {
                    f.Target = tgt; f.Shots = 0; f.Own = own; f.Tgt = at;
                    f.Bias = Gunnery.GaussPublic() * Plugin.MortarRangeEstimate.Value * r;
                }
                float bias = f.Bias * Mathf.Pow(Mathf.Clamp01(Plugin.MortarCorrection.Value), f.Shots);
                f.Shots++;

                // this shell: the powder and the bed, worse from a vessel under way
                float kn = 0f; try { kn = Mathf.Abs(__instance._baseObject?._velocityInKnots ?? 0f); } catch { }
                float way = 1f + Plugin.MortarUnderWayFactor.Value * Mathf.Max(0f, kn - 0.5f);
                float along = bias + Gunnery.GaussPublic() * Plugin.MortarRangeScatter.Value * r * way;
                float across = Gunnery.GaussPublic() * Mathf.Tan(Plugin.MortarTrainErrorDeg.Value * Mathf.Deg2Rad) * r * way;

                // a moving target: the lead was a guess
                Vector3 off = fwd * along + right * across;
                try
                {
                    Vector3 vt = tgt.UnityVelocityVector; vt.y = 0f;
                    var tab = GunBallistics.GetTable(ap);
                    if (vt.sqrMagnitude > 1e-10f && tab != null)
                    {
                        float tof = Mathf.Lerp(tab._timeOfFlight[0], tab._timeOfFlight[tab.Count - 1], Mathf.InverseLerp(tab._minRange, tab._maxRange, r));
                        off += vt * (tof * Gunnery.GaussPublic() * Plugin.MortarLeadError.Value);
                    }
                }
                catch { }
                __instance._projectileAimGeoPosition = __instance._projectileAimGeoPosition.OffsetByGridVector(off);
                try { _missF(__instance) = off.magnitude; } catch { }
                if (_logged++ < 30) Plugin.Log($"mortar: {ap._ammunitionFileName} at {r / U:0} m, shell {f.Shots}: {along / U:+0;-0} m long, {across / U:+0;-0} m across (bias {bias / U:+0;-0}, {kn:0.0} kn)");
                return false;
            }
            catch (Exception e) { if (_logged++ < 30) Plugin.Log("mortar fall: " + e.Message); return true; }
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        // ------------------------------------------------------------------ the flight
        /// <summary>
        /// The game launches every round at the ini's full muzzle velocity; a mortar shell is thrown by its own charge.
        /// Its launch is set to the velocity that lands it at the aim point in the flight time of the table: it climbs
        /// to its height (a quarter of the range) halfway, and plunges.
        /// </summary>
        static void FirePost(Projectile __instance)
        {
            try
            {
                var ap = __instance._pp; if (!IsMortar(ap)) return;
                double T = __instance._toTargetTime; if (T <= 0.2) return;
                float g = _gravF(__instance).y; if (g <= 0f) return;
                Vector3 p0 = _startF(__instance), aim = __instance._projectileAimGeoPosition.ToUnity();
                Vector3 d = aim - p0; float dy = d.y; d.y = 0f;
                float tt = (float)T;
                Vector3 v0 = d / tt + Vector3.up * (0.5f * g * tt + dy / tt);
                _v0F(__instance) = v0;
                _tMaxF(__instance) = v0.y / g;
                _hMaxF(__instance) = p0.y + v0.y * v0.y / (2f * g);
                _maxReachedF(__instance) = false;
                _canMaxF(__instance) = _tMaxF(__instance) < tt - 0.1f && _hMaxF(__instance) >= aim.y;
                try { __instance._projectileInstance._object.transform.forward = v0.normalized; } catch { }
                // a fuse cut too short: the shell bursts in the air on its way down
                if (UnityEngine.Random.value < Plugin.MortarEarlyBurst.Value)
                    Bursts.AddOrUpdate(__instance, (object)(tt * UnityEngine.Random.Range(0.62f, 0.95f)));
                else Bursts.Remove(__instance);
            }
            catch (Exception e) { if (_logged++ < 30) Plugin.Log("mortar flight: " + e.Message); }
        }

        static void MovePost(Projectile __instance)
        {
            try
            {
                if (!Bursts.TryGetValue(__instance, out object at)) return;
                if (_stateF(__instance) != Projectile.State.Traveling) { Bursts.Remove(__instance); return; }
                if (Projectile.FlightClock - _fireTimeF(__instance) < (float)at) return;
                Bursts.Remove(__instance);
                Vector3 p = __instance._projectileInstance._object.transform.position;
                _newPosF(__instance) = p;
                _blastF(__instance) = false;
                Singleton<EffectsManager>.Instance.spawnEffect(new EffectParameters(__instance._pp._hitAirExplosionEffect, p, triggerCameraShake: false, __instance._pp._warheadPower / 100f));
                _stateF(__instance) = Projectile.State.ToBeDestroyed;
            }
            catch { }
        }

        // ------------------------------------------------------------------ the player's choice of shell or carcass
        /// <summary>The mortars of that bore already in action change to the round chosen (Weapons.cs).</summary>
        public static void Load(ObjectBase o, string bore, string file)
        {
            try
            {
                foreach (var w in o._obp._gunWeapons)
                {
                    var mag = w?._vwp?._associatedMagazine; if (mag == null) continue;
                    foreach (var a in mag._ammunitionList)
                    {
                        string n = a?._ap?._ammunitionFileName;
                        if (n != file || !Parse(n, out _, out string b) || b != bore) continue;
                        if (mag.getAmmunitionCount(n) > 0 && w._ammoForEngage != null && w._ammoForEngage != a) w.SwapEngageRound(a);
                        break;
                    }
                }
            }
            catch (Exception e) { Plugin.Log("mortar round: " + e.Message); }
        }

        public static void Clear() { Tables.Clear(); }
    }
}
