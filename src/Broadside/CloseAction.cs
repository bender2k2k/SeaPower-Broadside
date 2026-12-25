using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// 0.5.7: close action, gun by gun. The game asks one question for a whole battery: does the CENTRE of the target bear within
    /// the firing arc, seen from the centre of the ship (choice of the battery) or from its first gun (laying)? Side by side at
    /// pistol shot the centre of a ship lying a few yards ahead or astern is out of the arc while half her side is in front of the
    /// guns, and the broadside stays silent.
    /// Here, inside <see cref="FarM"/>, every gun looks for itself: it is trained on the part of the enemy's hull that lies most
    /// nearly abeam of it, within the arc; a gun with nothing in front of it holds its fire. Between the two distances the point
    /// of aim passes gradually to her centre, as in the game.
    /// </summary>
    internal static class CloseAction
    {
        const float NearM = 150f, FarM = 250f, U = 0.0148809375f;
        const float MarginDeg = 1.5f;

        /// <summary>What a gun sees: the point of her fore-and-aft line it is laid on (metres, our axes: x starboard, y ahead) and its training from the beam.</summary>
        internal static bool Aim(Vector2 gun, Vector2 at, Vector2 along, float half, float beamDeg, float halfArc, out Vector2 point, out float train)
        {
            point = at; train = 0f; float best = float.MaxValue;
            for (int i = -12; i <= 12; i++)
            {
                Vector2 p = at + along * (half * i / 12f), d = p - gun;
                if (d.sqrMagnitude < 0.01f) continue;
                float a = Wrap(Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg - beamDeg);
                if (Mathf.Abs(a) < best) { best = Mathf.Abs(a); point = p; train = a; }
            }
            return best <= halfArc;
        }

        static float Wrap(float a) { a %= 360f; if (a > 180f) a -= 360f; if (a <= -180f) a += 360f; return a; }

        /// <summary>The target in our axes.</summary>
        struct Sight { public Vector2 At, Along; public float Half, Beam, HalfArc, DistM; }

        static bool Look(WeaponSystemGun w, ObjectBase target, out Sight s)
        {
            s = default;
            if (!(w?._baseObject is Vessel own) || !(target is Vessel) || w._barrels == null || w._barrels.Count < 2 || !Runner.IsBroadside(own)) return false;
            var arcs = w._vwp?._firingArcs; if (arcs == null || arcs.Count == 0) return false;
            Vector2 arc = arcs[0]; float width = arc.x <= arc.y ? arc.y - arc.x : arc.y - arc.x + 360f;
            if (width <= 1f || width > 170f) return false;
            Transform t = ((Component)own).transform, q = ((Component)target).transform;
            s.At = Local(t, q.position); s.DistM = s.At.magnitude;
            if (s.DistM > FarM) return false;
            float da = (q.eulerAngles.y - t.eulerAngles.y) * Mathf.Deg2Rad;
            s.Along = new Vector2(Mathf.Sin(da), Mathf.Cos(da));
            s.Half = 0.45f * HullM(target);
            s.Beam = Wrap(arc.x + 0.5f * width); s.HalfArc = 0.5f * width - MarginDeg;
            return true;
        }

        static readonly Dictionary<ObjectBase, float> Lengths = new Dictionary<ObjectBase, float>();
        static float HullM(ObjectBase o)
        {
            if (Lengths.TryGetValue(o, out float l)) return l;
            if (Lengths.Count > 200) Lengths.Clear();
            if (!SailLink.Hull(o, out _, out l, out _, out _) || l <= 0f) { l = 30f; try { if (o._obp._length > 0f) l = 0.9f * o._obp._length; } catch { } }
            Lengths[o] = l; return l;
        }

        /// <summary>World position in the ship's axes, metres, heel and pitch left out.</summary>
        static Vector2 Local(Transform t, Vector3 p)
        {
            Vector3 d = Quaternion.Euler(0f, -t.eulerAngles.y, 0f) * (p - t.position);
            return new Vector2(d.x, d.z) / U;
        }
        static Vector3 World(Transform t, Vector2 p, float y)
        {
            Vector3 d = t.position + Quaternion.Euler(0f, t.eulerAngles.y, 0f) * (new Vector3(p.x, 0f, p.y) * U);
            d.y = y; return d;
        }

        /// <summary>Where a gun stands, whatever way the whole battery is trained at the moment: about the mount, on the beam.</summary>
        static Vector2 Gun(WeaponSystemGun w, int i, float beam)
        {
            Transform own = ((Component)w._baseObject).transform, mount = w._mountObject.transform;
            Vector3 g = w._barrels[i].getGunObject().transform.position;
            Vector2 m = Local(own, mount.position), p = Local(own, g) - m;
            float turn = Wrap(mount.localEulerAngles.y - beam) * Mathf.Deg2Rad;          // undo the training
            float c = Mathf.Cos(turn), s = Mathf.Sin(turn);
            return m + new Vector2(p.x * c - p.y * s, p.x * s + p.y * c);
        }

        /// <summary>How many guns of the battery bear, and their mean training from the beam.</summary>
        internal static int Bearing(WeaponSystemGun w, ObjectBase target, out float train, out float distM)
        {
            train = 0f; distM = 0f; if (!Look(w, target, out var s)) return 0;
            int n = 0;
            for (int i = 0; i < w._barrels.Count; i++)
            {
                Vector2 g = Gun(w, i, s.Beam);
                if (Aim(g, s.At, s.Along, s.Half, s.Beam, s.HalfArc, out var p, out float a)) { n++; train += a; distM += (p - g).magnitude; }
            }
            if (n > 0) { train /= n; distM /= n; }
            return n;
        }

        public static void Install(Harmony h)
        {
            void P(System.Reflection.MethodBase m, string pre, string post)
            {
                if (m == null) { Plugin.Log($"close action: patch target not found ({pre ?? post})"); return; }
                h.Patch(m, prefix: pre != null ? new HarmonyMethod(typeof(CloseAction), pre) : null, postfix: post != null ? new HarmonyMethod(typeof(CloseAction), post) : null);
                Plugin.Log($"patched {m.DeclaringType?.Name}.{m.Name} (close action)");
            }
            try
            {
                P(AccessTools.Method(typeof(WeaponSystem), nameof(WeaponSystem.targetIsInFiringArc)), null, nameof(ArcPost));
                P(AccessTools.Method(typeof(WeaponSystemGun), "AlignTurret"), nameof(AlignPre), null);
                P(AccessTools.Method(typeof(GunBarrel), "LaunchProjectile"), nameof(LaunchPre), nameof(LaunchPost));
                _vwsg = AccessTools.FieldRefAccess<GunBarrel, WeaponSystemGun>("_vwsg");
            }
            catch (Exception e) { Plugin.Log("close action: " + e.Message); }
        }

        static AccessTools.FieldRef<GunBarrel, WeaponSystemGun> _vwsg;

        /// <summary>The battery may be chosen when any of its guns bears.</summary>
        static void ArcPost(WeaponSystem __instance, Vector3 interceptPosition, ref bool __result)
        {
            try
            {
                if (__result || !(__instance is WeaponSystemGun w) || !Runner.Ships.TryGetValue(w._baseObject, out var ship)) return;
                Vector3 own = ((Component)w._baseObject).transform.position;
                if ((interceptPosition - own).sqrMagnitude > FarM * U * FarM * U) return;
                // the game gives a position, not a ship: whose is it?
                ObjectBase t = At(w._targetObject, interceptPosition) ? w._targetObject : At(ship.Target, interceptPosition) ? ship.Target : null;
                if (t == null)
                    foreach (var o in Singleton<ObjectsManager>.Instance._listOfAllObjects)
                        if (o is Vessel && o != w._baseObject && At(o, interceptPosition)) { t = o; break; }
                if (t != null && Bearing(w, t, out _, out _) > 0) __result = true;
            }
            catch { }
        }
        static bool At(ObjectBase o, Vector3 p) => o != null && (((Component)o).transform.position - p).sqrMagnitude < 0.0025f;

        /// <summary>The battery is laid on the mean training of the guns that bear, not on her centre seen from the first gun.</summary>
        static void AlignPre(WeaponSystemGun __instance, ref Vector3 targetPosition)
        {
            try
            {
                var w = __instance; var t = w._targetObject; if (!(t is Vessel) || !Weapons.Parse(w._ammoForEngage?._ap?._ammunitionFileName, out _, out _)) return;
                if (!Look(w, t, out var s) || Bearing(w, t, out float train, out float d) == 0) return;
                Transform own = ((Component)w._baseObject).transform;
                Vector2 g = Local(own, w._barrels[0].getGunObject().transform.position);
                float a = (s.Beam + train) * Mathf.Deg2Rad;
                Vector3 mean = World(own, g + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * d, targetPosition.y);
                targetPosition = Vector3.Lerp(mean, targetPosition, Mathf.InverseLerp(NearM, FarM, s.DistM));
            }
            catch { }
        }

        struct Kept { public bool On; public GeoPosition Aim; public Vector3 Way; public double Time; }

        /// <summary>Each gun fires at what lies in front of it, with the errors of laying already drawn for the shot.</summary>
        static bool LaunchPre(GunBarrel __instance, Vector3 worldSpawnPosition, ref Kept __state)
        {
            __state = default;
            try
            {
                var w = _vwsg(__instance); var t = w?._targetObject;
                if (!(t is Vessel) || !Weapons.Parse(w._ammoForEngage?._ap?._ammunitionFileName, out _, out _) || !Look(w, t, out var s)) return true;
                Transform own = ((Component)w._baseObject).transform;
                Vector2 g = Local(own, worldSpawnPosition);
                float far = Mathf.InverseLerp(NearM, FarM, s.DistM);
                if (!Aim(g, s.At, s.Along, s.Half, s.Beam, s.HalfArc, out var p, out _))
                {
                    if (far > 0f) return true;
                    Give(w); return false;                                           // nothing in front of this gun
                }
                __state = new Kept { On = true, Aim = w._projectileAimGeoPosition, Way = w._solutionVector, Time = w._projectileToTargetTime };
                // the error of the shot: from the point the battery was laid on (before the draw) to the one drawn
                Vector3 drawn = w._projectileAimGeoPosition.ToUnity();
                Vector3 laid = Laid(w, own, s, drawn.y), err = drawn - laid; err = Vector3.ClampMagnitude(new Vector3(err.x, 0f, err.z), 0.25f * s.DistM * U);
                Vector3 mine = World(own, p, drawn.y) + err, aim = Vector3.Lerp(mine, drawn, far);
                Vector3 from = worldSpawnPosition, a = aim - from, b = drawn - from; a.y = b.y = 0f;
                if (a.magnitude > 1e-4f && b.magnitude > 1e-4f)
                {
                    w._projectileToTargetTime *= Mathf.Clamp(a.magnitude / b.magnitude, 0.3f, 3f);
                    Vector3 v = w._solutionVector; float flat = new Vector2(v.x, v.z).magnitude; a.Normalize();
                    w._solutionVector = new Vector3(a.x * flat, v.y, a.z * flat);
                }
                w._projectileAimGeoPosition = new GeoPosition(aim);
            }
            catch { }
            return true;
        }

        static Vector3 Laid(WeaponSystemGun w, Transform own, Sight s, float y)
        {
            if (Bearing(w, w._targetObject, out float train, out float d) == 0) return ((Component)w._targetObject).transform.position;
            Vector2 g = Local(own, w._barrels[0].getGunObject().transform.position); float a = (s.Beam + train) * Mathf.Deg2Rad;
            Vector3 mean = World(own, g + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * d, y), c = ((Component)w._targetObject).transform.position; c.y = y;
            return Vector3.Lerp(mean, c, Mathf.InverseLerp(NearM, FarM, s.DistM));
        }

        static void LaunchPost(GunBarrel __instance, Kept __state)
        {
            if (!__state.On) return;
            try { var w = _vwsg(__instance); w._projectileAimGeoPosition = __state.Aim; w._solutionVector = __state.Way; w._projectileToTargetTime = __state.Time; } catch { }
        }

        /// <summary>The round of a gun that held its fire goes back.</summary>
        static void Give(WeaponSystemGun w)
        {
            try { w.decreaseMagazineAmmoCount(w._ammoForEngage._ap._ammunitionFileName, -1); } catch { }
        }
    }
}
