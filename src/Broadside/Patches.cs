using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>Link to the Sail plugin (Sailing), by reflection: which ships sail, whether they have canvas set, rig damage.</summary>
    internal static class SailLink
    {
        static bool _looked; static IDictionary _ships; static FieldInfo _cfa, _springT, _furled, _man, _wind, _cap, _prof, _ch; static MethodInfo _takeHit, _crewHit, _prize; static PropertyInfo _hands, _mastsLost;

        static void Look()
        {
            if (_looked && _ships != null) return;
            _looked = true;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var rt = a.GetType("Sail.Runner"); if (rt == null) continue;
                _ships = rt.GetField("Ships", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as IDictionary;
                var st = a.GetType("Sail.SailShip");
                _springT = st?.GetField("SpringTarget", BindingFlags.Instance | BindingFlags.Public);
                _anch = st?.GetProperty("Anchored", BindingFlags.Instance | BindingFlags.Public);
                _towBusy = st?.GetProperty("TowBusy", BindingFlags.Instance | BindingFlags.Public);
                _cut = st?.GetMethod("CutCable", BindingFlags.Instance | BindingFlags.Public);
                _setSpring = st?.GetMethod("SetSpring", BindingFlags.Instance | BindingFlags.Public);
                _cfa = st?.GetField("ClearForAction", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _furled = st?.GetField("SailsFurled", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _wind = st?.GetField("HelmWindFrom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _cap = st?.GetField("CapKn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _prof = st?.GetField("P", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _ch = _prof?.FieldType.GetField("CloseHauledDeg", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _hold = st?.GetField("LineHold", BindingFlags.Instance | BindingFlags.Public);
                _man = st?.GetField("Man", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _takeHit = st?.GetMethod("TakeHit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _crewHit = st?.GetMethod("CrewHit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _losses = st?.GetProperty("Losses", BindingFlags.Instance | BindingFlags.Public);
                _hands = st?.GetProperty("Hands", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _mastsLost = st?.GetProperty("MastsLost", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _prize = st?.GetMethod("SetPrizeCrew", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Plugin.Log($"Sail link: ships {(_ships != null)}, rig damage {(_takeHit != null)}, crew {(_crewHit != null)}");
                break;
            }
        }

        static FieldInfo _hold;
        /// <summary>Hull figures from the Sail profile: displacement (t), waterline length (m), complement, side thickness (in, 0 = estimate).</summary>
        public static bool Hull(ObjectBase o, out float dispT, out float lwl, out int complement, out float sideIn)
        {
            dispT = 0f; lwl = 0f; complement = 0; sideIn = 0f;
            var s = Of(o); if (s == null || _prof == null) return false;
            try
            {
                object p = _prof.GetValue(s); var t = p.GetType();
                dispT = Convert.ToSingle(t.GetField("DispT").GetValue(p)); lwl = Convert.ToSingle(t.GetField("Lwl").GetValue(p));
                complement = Convert.ToInt32(t.GetField("Complement").GetValue(p));
                var f = t.GetField("SideInches"); if (f != null) sideIn = Convert.ToSingle(f.GetValue(p));
                if (complement <= 0) complement = Mathf.Max(20, (int)(dispT * 0.25f));
                return dispT > 0f;
            }
            catch { return false; }
        }
        /// <summary>In a line, following the leader's wake: Sailing keeps her on the board the wake is on, no tacks of her own (Sail 0.5.2+).</summary>
        public static void LineHold(ObjectBase o, bool on) { var s = Of(o); if (s == null || _hold == null) return; try { if ((bool)_hold.GetValue(s) != on) _hold.SetValue(s, on); } catch { } }
        static object Of(ObjectBase o) { Look(); try { return _ships != null && o != null && _ships.Contains(o) ? _ships[o] : null; } catch { return null; } }

        // ---------------------------------------------------------------- 0.5.5: fireships (Sail 0.5.11)
        sealed class SailSpeed : IFireshipSpeed
        {
            public object Ship; public MethodInfo Pk, Td; public float Tws;
            readonly Dictionary<int, float> _kn = new Dictionary<int, float>(), _td = new Dictionary<int, float>();
            public float Kn(float twa)
            {
                int k = (int)Math.Round(twa / 5f); if (_kn.TryGetValue(k, out var v)) return v;
                try { v = (float)Pk.Invoke(Ship, new object[] { twa, Tws }); } catch { v = 0f; }
                _kn[k] = v; return v;
            }
            public float TurnDps(float kn)
            {
                int k = (int)Math.Round(kn * 2f); if (_td.TryGetValue(k, out var v)) return v;
                try { v = (float)Td.Invoke(Ship, new object[] { kn }); } catch { v = 1f; }
                _td[k] = v; return v;
            }
        }
        static Type _fsT; static MethodInfo _fsPk, _fsTd, _fsWn;
        /// <summary>Her speed model with all sail, the wind (from, kn) and her close-hauled angle; null when Sail is older than 0.5.11.</summary>
        public static IFireshipSpeed FireshipModel(ObjectBase o, out float windFrom, out float tws, out float closeDeg)
        {
            windFrom = float.NaN; tws = 0f; closeDeg = 70f;
            var sh = Of(o); if (sh == null) return null;
            try
            {
                var t = sh.GetType();
                if (_fsT != t) { _fsT = t; _fsPk = t.GetMethod("PredictKnTwa"); _fsTd = t.GetMethod("TurnDps"); _fsWn = t.GetMethod("WindNow"); }
                var pk = _fsPk; var td = _fsTd; var wn = _fsWn;
                if (pk == null || td == null || wn == null) return null;
                var args = new object[] { 0f, 0f, 0f }; wn.Invoke(sh, args);
                windFrom = (float)args[0]; tws = (float)args[1]; closeDeg = (float)args[2];
                return new SailSpeed { Ship = sh, Pk = pk, Td = td, Tws = tws };
            }
            catch (Exception e) { Plugin.Log("fireship model: " + e.Message); return null; }
        }
        /// <summary>The fireship's crew leaves her when the train is lit (Sail 0.5.11 CrewAway), or comes back (Cease fire).</summary>
        public static void FireshipCrew(ObjectBase o, bool away, string why)
        {
            var sh = Of(o); if (sh == null) return;
            try
            {
                var t = sh.GetType();
                if (away) { var m = t.GetMethod("CrewAway"); if (m != null) m.Invoke(sh, new object[] { why }); else Plugin.Log("fireship crew: Sail has no CrewAway (0.5.11 needed)"); }
                else t.GetField("Abandoned")?.SetValue(sh, 0);
            }
            catch (Exception e) { Plugin.Log("fireship crew: " + e.Message); }
        }
        /// <summary>A lit fireship: no crew penalties, all sail set whatever the fighting state.</summary>
        public static void FireshipSail(ObjectBase o, bool on)
        {
            var sh = Of(o); if (sh == null) return;
            try { var t = sh.GetType(); t.GetField("CrewExempt")?.SetValue(sh, on); t.GetField("ForceFlank")?.SetValue(sh, on); } catch { }
        }
        public static bool IsSailing(ObjectBase o) => Of(o) != null;
        static PropertyInfo _galley;
        /// <summary>A galley of Classical Trireme under Sailing 0.5.12: she has no guns, but she is no merchantman.</summary>
        public static bool IsGalley(ObjectBase o)
        {
            var s = Of(o); if (s == null) return false;
            try { _galley ??= s.GetType().GetProperty("IsGalley", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); return _galley != null && (bool)_galley.GetValue(s); } catch { return false; }
        }
        /// <summary>Within range of the enemy: studding sails in (Sail 0.5+; ignored by older versions).</summary>
        static PropertyInfo _anch; static MethodInfo _setSpring;
        /// <summary>Riding to an anchor (Sail 0.5+).</summary>
        static PropertyInfo _towBusy;
        /// <summary>Sailing has her: towing, or standing toward a friend to take her in tow.</summary>
        public static bool TowBusy(ObjectBase o) { var s = Of(o); if (s == null || _towBusy == null) return false; try { return (bool)_towBusy.GetValue(s); } catch { return false; } }
        static MethodInfo _cut;
        /// <summary>Cut her cables (Sail 0.5+): true if she was riding to an anchor.</summary>
        public static bool CutCable(ObjectBase o) { var s = Of(o); if (s == null || _cut == null || !Anchored(o)) return false; try { _cut.Invoke(s, null); return true; } catch { return false; } }
        public static bool Anchored(ObjectBase o) { var s = Of(o); if (s == null || _anch == null) return false; try { return (bool)_anch.GetValue(s); } catch { return false; } }
        public static float Spring(ObjectBase o) { var s = Of(o); if (s == null || _springT == null) return 0f; try { return (float)_springT.GetValue(s); } catch { return 0f; } }
        public static void SetSpring(ObjectBase o, float deg) { var s = Of(o); if (s == null || _setSpring == null) return; try { _setSpring.Invoke(s, new object[] { deg, false }); } catch { } }
        public static void ClearForAction(ObjectBase o, bool on) { var s = Of(o); if (s == null || _cfa == null) return; try { if ((bool)_cfa.GetValue(s) != on) _cfa.SetValue(s, on); } catch { } }
        public static bool UnderSail(ObjectBase o) { var s = Of(o); try { return s != null && !(bool)_furled.GetValue(s); } catch { return s != null; } }
        /// <summary>"Tacking", "Wearing", "InIrons" or "None" (also when she does not sail).</summary>
        public static string Manoeuvre(ObjectBase o) { var s = Of(o); try { return s == null || _man == null ? "None" : _man.GetValue(s).ToString(); } catch { return "None"; } }
        /// <summary>Bearing the wind comes from, as her officer of the watch reads it (degrees), or NaN.</summary>
        public static float WindFrom(ObjectBase o) { var s = Of(o); try { if (s == null) return float.NaN; var w = (Vector3)_wind.GetValue(s); return w.sqrMagnitude < 1e-8f ? float.NaN : Mathf.Atan2(w.x, w.z) * Mathf.Rad2Deg; } catch { return float.NaN; } }
        /// <summary>Closest angle to the wind she will sail (degrees).</summary>
        public static float CloseHauled(ObjectBase o) { var s = Of(o); try { return s == null ? 65f : (float)_ch.GetValue(_prof.GetValue(s)) + 4f; } catch { return 69f; } }
        /// <summary>The speed her canvas can give her now (knots).</summary>
        public static float CapKn(ObjectBase o) { var s = Of(o); try { return s == null ? 0f : (float)_cap.GetValue(s); } catch { return 0f; } }
        /// <summary>Fraction of her crew fit for duty (1 when Sail does not keep the count).</summary>
        static PropertyInfo _losses;
        /// <summary>Share of her crew killed and wounded (Sail 0.5+; before that, 1 - Hands).</summary>
        public static float Losses(ObjectBase o) { var s = Of(o); try { return s == null ? 0f : _losses != null ? (float)_losses.GetValue(s) : 1f - Hands(o); } catch { return 0f; } }
        public static float Hands(ObjectBase o) { var s = Of(o); try { return s == null || _hands == null ? 1f : (float)_hands.GetValue(s); } catch { return 1f; } }
        public static int MastsLost(ObjectBase o) { var s = Of(o); try { return s == null || _mastsLost == null ? 0 : (int)_mastsLost.GetValue(s); } catch { return 0; } }
        public static void SetPrizeCrew(ObjectBase o, int men, string why) { var s = Of(o); try { _prize?.Invoke(s, new object[] { men, why }); } catch (Exception e) { Plugin.Log("prize crew: " + e.Message); } }
        public static void CrewHit(ObjectBase o, int men, string what)
        {
            var s = Of(o); if (s == null || _crewHit == null || men <= 0) return;
            try { _crewHit.Invoke(s, new object[] { men, what }); } catch (Exception e) { Plugin.Log("crew hit: " + e.Message); }
        }
        public static void RigHit(ObjectBase o, Vector3 at, float power, float radiusM, string what)
        {
            var s = Of(o); if (s == null || _takeHit == null) return;
            try { _takeHit.Invoke(s, new object[] { at, power, false, false, radiusM, what }); } catch (Exception e) { Plugin.Log("rig hit: " + e.Message); }
        }
    }

    internal static class Patches
    {
        static AccessTools.FieldRef<Blastzone, AmmunitionParameters> _ap;
        static AccessTools.FieldRef<Blastzone, Vector3> _blastPos;
        static AccessTools.FieldRef<Blastzone, Vector3> _dir;
        static AccessTools.FieldRef<Blastzone, ObjectBase.ObjectType> _type;
        internal static AccessTools.FieldRef<Blastzone, ObjectBase> _launcher;
        static readonly ConditionalWeakTable<Blastzone, HashSet<ObjectBase>> Seen = new ConditionalWeakTable<Blastzone, HashSet<ObjectBase>>();

        public static void Install(Harmony h)
        {
            Try(h, AccessTools.PropertySetter(typeof(ObjectCollisionAvoidance), nameof(ObjectCollisionAvoidance.UnitToAvoid)), pre: nameof(AvoidPre));
            Try(h, AccessTools.Method(typeof(Vessel), nameof(Vessel.OnFixedUpdate)), post: nameof(FixedPost));
            Try(h, AccessTools.Method(typeof(ObjectBase), nameof(ObjectBase.EnsurePrepAlignment)), pre: nameof(PrepPre));
            Try(h, AccessTools.Method(typeof(ObjectBase), nameof(ObjectBase.SetSpeedCommand), new[] { typeof(SpeedRequest).MakeByRefType() }), pre: nameof(SpeedPre));
            try
            {
                _ap = AccessTools.FieldRefAccess<Blastzone, AmmunitionParameters>("_ap");
                _blastPos = AccessTools.FieldRefAccess<Blastzone, Vector3>("_blastPosition");
                _dir = AccessTools.FieldRefAccess<Blastzone, Vector3>("_blastDirection");
                _type = AccessTools.FieldRefAccess<Blastzone, ObjectBase.ObjectType>("_weaponType");
                try { _launcher = AccessTools.FieldRefAccess<Blastzone, ObjectBase>("_launchPlatform"); } catch { _launcher = null; }
                Try(h, AccessTools.Method(typeof(Blastzone), "OnHitUnit"), pre: nameof(RakePre), post: nameof(HitPost), fin: nameof(RakeFin));
                Try(h, AccessTools.Method(typeof(SystemCompartment), nameof(SystemCompartment.AddCompartmentFire)), pre: nameof(FirePre));
            }
            catch (Exception e) { Plugin.Log("chain shot hook: " + e.Message); }
        }

        static void Try(Harmony h, MethodBase m, string pre = null, string post = null, string fin = null)
        {
            if (m == null) { Plugin.Log($"patch target not found ({pre ?? post})"); return; }
            try
            {
                h.Patch(m, prefix: pre != null ? new HarmonyMethod(typeof(Patches), pre) : null,
                           postfix: post != null ? new HarmonyMethod(typeof(Patches), post) { priority = Priority.Low } : null,
                           finalizer: fin != null ? new HarmonyMethod(typeof(Patches), fin) : null);
                Plugin.Log($"patched {m.DeclaringType?.Name}.{m.Name}");
            }
            catch (Exception e) { Plugin.Log($"patch {m.DeclaringType?.Name}.{m.Name} failed: {e.Message}"); }
        }

        /// <summary>A broadside ship's collision avoidance is off unless switched on from her menu.</summary>
        static void AvoidPre(ObjectCollisionAvoidance __instance, ref ObjectBase value)
        {
            try
            {
                if (value == null) return;
                var me = __instance.ParentObjectBase;
                if (me != null && Runner.Ships.TryGetValue(me, out var s) && !s.AvoidOn) value = null;
            }
            catch { }
        }

        [ThreadStatic] internal static bool OwnSpeed;

        /// <summary>A ship in a line keeps the speed her leader signals: the game's station-keeping speed orders are set aside.</summary>
        static bool SpeedPre(ObjectBase __instance)
        {
            if (OwnSpeed) return true;
            try { return !(Runner.Ships.TryGetValue(__instance, out var s) && s.SpeedByLine); } catch { return true; }
        }

        /// <summary>No "turn the ship to bring the weapon to bear" for a broadside ship: her tactics do it (and keep her in line).</summary>
        static bool PrepPre(ObjectBase __instance) => !Runner.IsBroadside(__instance);

        /// <summary>
        /// The game's alignment, attack manoeuvres and formation keeping put the rudder over directly, past the sailing
        /// helm. Here the same heading (ours while she fights, the formation's when she keeps station) is asked of the
        /// helm instead (SetRudderToHeading, where Sail keeps her off the wind and tacks or wears).
        /// </summary>
        static void FixedPost(Vessel __instance)
        {
            try
            {
                if (!Runner.Ships.TryGetValue(__instance, out var s) || __instance.IsDestroyed || __instance._playerCommandOverride) return;
                if (SailLink.Anchored(__instance)) return;                       // at anchor: Sailing holds her
                if (__instance._taskforce != Globals._playerTaskforce && SailLink.TowBusy(__instance)) return;   // AI towing: Sailing steers
                string st = __instance.StateMachine?.CurrentStateName;
                float y = ((Component)__instance).transform.eulerAngles.y;
                if (st == "MovingInFormation" || (st == "Default" && s.SpeedByLine && !float.IsNaN(s.FollowWant)))
                {
                    // the game's formation steering puts the rudder over directly, into the wind if need be: the same
                    // heading, asked of the sailing helm instead
                    float want = float.NaN;
                    if (!float.IsNaN(s.FollowWant)) want = s.FollowWant;          // in line: the leader's wake, or her heading
                    else if (!float.IsNaN(s.Desired)) want = s.Desired;
                    else if (__instance.CourseCommand.Value != null) want = __instance.CourseCommand.Value.GetDemandedCourse(__instance);
                    else
                    {
                        var cp = __instance.CommandPosition;
                        if (cp.HasValue)
                        {
                            var lead = __instance.Formation?.LeaderStation?.UnitObject;
                            if (__instance._performingFormationTurn && lead != null && lead != __instance) want = ((Component)lead).transform.eulerAngles.y;
                            else want = __instance.Position.Value.HeadingRangeMeters(cp.Value).heading;
                        }
                    }
                    if (!float.IsNaN(want)) __instance.SetRudderToHeading(Mathf.DeltaAngle(y, want));
                    return;
                }
                if (float.IsNaN(s.Desired)) return;
                if (st != "Aligning" && st != "BuildContactSolution") return;
                __instance.SetRudderToHeading(Mathf.DeltaAngle(y, s.Desired));
            }
            catch { }
        }

        /// <summary>Chain shot tears the rigging: the hit counts again on masts, yards and sails.</summary>
        /// <summary>
        /// Raking fire: a shot that comes in along her length (from right astern or right ahead) sweeps the decks from end
        /// to end. The damage of the hit is multiplied (SternRakeFactor / BowRakeFactor) for this hit only.
        /// </summary>
        [ThreadStatic] static string _hitRound;

        /// <summary>
        /// Round shot sets a ship on fire far less often than a shell: the game gives every projectile hit a 20% chance of
        /// a fire; for broadside rounds only FireChance of those take (grape never).
        /// </summary>
        static bool FirePre()
        {
            string n = _hitRound; if (n == null) return true;
            if (Mortar.Parse(n, out _, out _)) return true;                     // shells and carcasses: the game's roll stands
            if (!Weapons.Parse(n, out string kind, out _)) return true;
            if (kind == "grape") return false;
            if (kind == "hot") return true;                                     // red-hot shot lodges in the timbers
            return UnityEngine.Random.value < Plugin.FireChance.Value;
        }

        /// <summary>
        /// How hard a fire the round lights when the game's roll gives one (the game gives projectiles none of their own):
        /// a carcass is a fire, a hot shot a smouldering one, a shell bursting below a small one.
        /// </summary>
        static void FireKind(AmmunitionParameters ap)
        {
            string n = ap._ammunitionFileName;
            if (Mortar.Parse(n, out string mk, out _)) ap._addFire = mk == "carcass" ? 3 : 1;
            else if (Weapons.Parse(n, out string k, out _) && k == "hot") ap._addFire = 2;
        }

        /// <summary>Fire of our own on a hit (carcass, hot shot), on top of the game's roll: a compartment near the hit.</summary>
        static void SetAfire(ObjectBase o, float severity, float grow, string what)
        {
            try
            {
                var c = o.Compartments; var list = c?._systemCompartments; if (list == null || list.Length == 0) return;
                var sc = list[UnityEngine.Random.Range(0, list.Length)];
                sc.AddCompartmentFire(severity, grow);
                c.updateFireEffect();
                Plugin.Log($"{Names.Of(o)}: set afire by {what}");
            }
            catch (Exception e) { Plugin.Log("fire: " + e.Message); }
        }

        static void RakePre(Blastzone __instance, ObjectBase hitObject, ref float __state)
        {
            __state = -1f; _pen = null;
            try { _hitRound = _type(__instance) == ObjectBase.ObjectType.Projectile ? _ap(__instance)?._ammunitionFileName : null; } catch { _hitRound = null; }
            try { if (_hitRound != null) FireKind(_ap(__instance)); } catch { }
            try
            {
                if (hitObject == null || _type(__instance) != ObjectBase.ObjectType.Projectile || !SailLink.IsSailing(hitObject)) return;
                var ap = _ap(__instance); if (ap == null) return;
                float rake = 1f; bool stern = false;
                Vector3 d = _dir(__instance); d.y = 0f;
                Vector3 f = ((Component)hitObject).transform.forward; f.y = 0f;
                if (d.sqrMagnitude > 1e-8f && f.sqrMagnitude > 1e-8f)
                {
                    float c = Vector3.Dot(d.normalized, f.normalized);        // +1: the shot travels bow-wards, i.e. it came in over the stern
                    if (Mathf.Abs(c) >= Mathf.Cos(Plugin.RakeArcDeg.Value * Mathf.Deg2Rad))
                    { stern = c > 0f; rake = Mathf.Max(1f, stern ? Plugin.SternRakeFactor.Value : Plugin.BowRakeFactor.Value); }
                }
                // 0.5.2: what a shot does to the hull depends on whether it gets through her side (Penetration.cs);
                // raking costs her men and guns far more than timber, so the hull takes only the square root of the factor
                _pen = Penetration.Judge(__instance, ap, hitObject, rake);
                float k = _pen != null ? _pen.Structure * (rake > 1f ? Mathf.Sqrt(rake) : 1f) : rake;
                if (rake > 1f) Rake.Report(hitObject, stern);
                if (Mathf.Abs(k - 1f) < 1e-3f) return;
                __state = ap._damageMultiplier;
                ap._damageMultiplier = __state * k;
            }
            catch { }
        }
        [ThreadStatic] internal static Penetration.Result _pen;

        /// <summary>Puts the round's damage multiplier back, whatever happened in the hit.</summary>
        static Exception RakeFin(Blastzone __instance, float __state, Exception __exception)
        {
            _hitRound = null; _pen = null;
            try { if (__state >= 0f) { var a = _ap(__instance); if (a != null) a._damageMultiplier = __state; } } catch { }
            return __exception;
        }

        static void HitPost(Blastzone __instance, ObjectBase hitObject, Vector3 hitPoint)
        {
            try
            {
                if (hitObject == null || _type(__instance) != ObjectBase.ObjectType.Projectile) return;
                var ap = _ap(__instance); if (ap == null) return;
                string n = ap._ammunitionFileName ?? "";
                if (!Seen.GetOrCreateValue(__instance).Add(hitObject)) return;
                if (_launcher != null && _launcher(__instance) == hitObject) return;      // 0.5.7: her own grape, burst alongside, does not sweep her own decks
                // the crew: grape sweeps the decks, round shot kills with splinters; along her length (raking) far more
                float exp = Casualties(n);
                float rk = RakeK(__instance, hitObject);
                if (Runner.Ships.TryGetValue(hitObject, out var hs)) hs.OnHit(__instance, rk > 1f);
                if (exp > 0f && SailLink.IsSailing(hitObject))
                {
                    // the expected toll, rounded by chance: a 12-pdr ball (1.2 men) puts down one or two, a chain shot
                    // (0.5) one man every other hit - before 0.4.6 small calibres were rounded down to nobody
                    float pm = _pen != null ? _pen.Men : 1f;
                    float f = exp * rk * pm * UnityEngine.Random.Range(0.5f, 1.5f);
                    int men = Mathf.FloorToInt(f); if (UnityEngine.Random.value < f - men) men++;
                    if (men > 0) SailLink.CrewHit(hitObject, men, n);
                }
                if (hitObject is Vessel)
                {
                    bool mortar = Mortar.Parse(n, out string mk, out _);
                    if (mortar && mk == "carcass" && UnityEngine.Random.value < Plugin.CarcassFireChance.Value) SetAfire(hitObject, 0.5f, 0.02f, "a carcass");
                    else if (Weapons.Parse(n, out string bk, out _) && bk == "hot" && UnityEngine.Random.value < Plugin.HotShotFireChance.Value) SetAfire(hitObject, 0.25f, 0.015f, "red-hot shot");
                }
                // 0.5.2: Congreve rockets - 7 lb of incendiary composition in an iron case (ships, forts, towns)
                if (n.IndexOf("_rocket_", StringComparison.OrdinalIgnoreCase) >= 0 && UnityEngine.Random.value < Plugin.RocketFireChance.Value) SetAfire(hitObject, 0.4f, 0.02f, "a Congreve rocket");
                if (n.IndexOf("chain", StringComparison.OrdinalIgnoreCase) < 0) return;
                float power = Mathf.Max(0.3f, ap._warheadPower) * Mathf.Max(0f, Plugin.ChainRigFactor.Value - 1f);
                Vector3 at = hitPoint.sqrMagnitude > 1e-8f ? hitPoint : _blastPos(__instance);
                SailLink.RigHit(hitObject, at, power, 6f, n);
            }
            catch (Exception e) { Plugin.Log("hit: " + e.Message); }
        }

        /// <summary>Men put down by one hit of the round (killed and wounded), before raking and chance.</summary>
        static float Casualties(string n)
        {
            n = n.ToLowerInvariant();
            if (Mortar.Parse(n, out string mk, out string bore))
                return mk == "carcass" ? 1.5f : Plugin.ShellMen.Value * Mathf.Pow(Mortar.Inches(bore) / 13f, 1.5f);   // a shell bursting between decks
            if (n.Contains("_rocket_")) return 1.0f;                                  // a Congreve rocket bursting aboard: burns and fragments
            int cal = 18; int i = n.IndexOf("pdr");
            if (i > 0) { int j = i; while (j > 0 && char.IsDigit(n[j - 1])) j--; int.TryParse(n.Substring(j, i - j), out cal); }
            float k = Mathf.Sqrt(Mathf.Max(1, cal) / 18f);
            float men = n.Contains("_grape") ? Plugin.GrapeMen.Value : n.Contains("_double") ? 2.5f : n.Contains("_chain") ? 0.6f : (n.Contains("_ball") || n.Contains("_hot_")) ? 1.5f : 0f;
            return men * k;
        }

        /// <summary>The raking factor of a projectile hit (1 when it does not come in along her length).</summary>
        static float RakeK(Blastzone b, ObjectBase hit)
        {
            try
            {
                Vector3 d = _dir(b); d.y = 0f; Vector3 f = ((Component)hit).transform.forward; f.y = 0f;
                if (d.sqrMagnitude < 1e-8f || f.sqrMagnitude < 1e-8f) return 1f;
                float c = Vector3.Dot(d.normalized, f.normalized);
                if (Mathf.Abs(c) < Mathf.Cos(Plugin.RakeArcDeg.Value * Mathf.Deg2Rad)) return 1f;
                return Mathf.Max(1f, c > 0f ? Plugin.SternRakeFactor.Value : Plugin.BowRakeFactor.Value);
            }
            catch { return 1f; }
        }
    }
}
