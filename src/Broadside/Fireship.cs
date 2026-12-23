using System;
using System.Collections.Generic;
using System.Diagnostics;
using HarmonyLib;
using MapControl;
using SeaPower;
using SeaPower.LiveMap;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// 0.5.5 - Fireships (and explosion vessels) (28/11/2026).
    /// A ship is a fireship when one of her weapon systems holds a round whose name contains "_fireship_" (bs_fireship_train),
    /// in the magazine or already loaded in the launcher: the fire room, primed. Usually a loadout of her own ("Fireship").
    /// <list type="bullet">
    /// <item><b>Choosing:</b> the player selects the fire train among her weapons. While he chooses, the map shows two
    /// "cardioids" worked out on the wind with Sail's speeds: where she can be when the fire breaks out (yellow) and when
    /// she blows up (red).</item>
    /// <item><b>The order:</b> right-click on a point of the sea or on an enemy ship, in range or not (the game is not asked).
    /// From then on she is a missile: all sail set, Broadside steers her for the point or for where the enemy will be,
    /// as close to the wind as she will lie on the side she is on (nobody aboard goes about); no order, no key, no direct
    /// control moves her rudder or her telegraph. Sail sails her with no crew penalties; every other damage counts.</item>
    /// <item><b>Grappled:</b> once alongside the enemy ship she hooks on and stays with her, sails struck.</item>
    /// <item><b>Fuse</b> (FuseS) then <b>blaze</b> (BurnS) then <b>explosion</b>, by time, as before. During the fuse
    /// "Cease fire" puts out the train and gives her back.</item>
    /// <item>The map then shows her predicted run, where the fire breaks out and where she blows up; her name counts down.</item>
    /// <item><b>AI:</b> a fireship of the AI (weapons free) is given the same order against the nearest enemy, within AiLightM.</item>
    /// <item><b>Taken</b> before the order (struck, boarded) she is a prize like any other.</item>
    /// </list>
    /// Unit ini, optional section [Fireship]: Profile=fireship|explosion, FuseS, BurnS, SpreadM, BlastM, BlastPower, ContactM.
    /// The arithmetic (cardioids, steering, lead, grapple) is in FireshipCalc.cs, shared with the test bench.
    /// </summary>
    internal static class Fireship
    {
        internal sealed class Spec
        {
            public string Profile = "fireship";
            public float FuseS = 45f, BurnS = 300f, SpreadM = 90f, ContactM = 45f, BlastM = 150f, BlastPower = 30f;
            public static Spec For(string profile)
            {
                var s = new Spec();
                if (string.Equals(profile, "explosion", StringComparison.OrdinalIgnoreCase))
                { s.Profile = "explosion"; s.FuseS = 180f; s.BurnS = 20f; s.SpreadM = 60f; s.BlastM = 250f; s.BlastPower = 80f; }
                return s;
            }
        }

        sealed class Job
        {
            public Vessel V; public string Name, OrigName; public Spec S; public double Lit; public int Phase;
            public ObjectBase Target; public Vector3 Point; public bool Hooked; public FsGuide Guide = new FsGuide();
            public double NextSpread, NextLog; public Vector3 Pos; public List<Renderer> Hidden = new List<Renderer>(); public int Tel = 5; public int LastShown = -1; public float Want;
        }

        static readonly Dictionary<ObjectBase, Job> Jobs = new Dictionary<ObjectBase, Job>();
        static readonly Dictionary<string, Spec> Specs = new Dictionary<string, Spec>();
        static readonly Dictionary<ObjectBase, double> AiLook = new Dictionary<ObjectBase, double>();
        static readonly HashSet<ObjectBase> Checked = new HashSet<ObjectBase>();
        static object _mission;
        static bool _own;   // our own calls to the rudder and the telegraph

        public static bool IsTrain(string ammo) => !string.IsNullOrEmpty(ammo) && ammo.IndexOf("_fireship_", StringComparison.OrdinalIgnoreCase) >= 0;
        public static bool Lit(ObjectBase o) => o != null && Jobs.ContainsKey(o);
        /// <summary>Her own name while her name on screen counts down.</summary>
        public static string BaseName(ObjectBase o) => o != null && Jobs.TryGetValue(o, out var j) ? j.Name : null;
        static string Base(ObjectBase o) => Names.Of(o);

        static void P(Harmony h, Type t, string m, string pre = null, string post = null, int prio = Priority.Normal)
        {
            try
            {
                var mi = AccessTools.Method(t, m);
                if (mi == null) { Plugin.Log($"fireship: {t.Name}.{m} NOT FOUND"); return; }
                h.Patch(mi, prefix: pre == null ? null : new HarmonyMethod(typeof(Fireship), pre) { priority = prio },
                            postfix: post == null ? null : new HarmonyMethod(typeof(Fireship), post) { priority = prio });
                Plugin.Log($"fireship: patched {t.Name}.{m}");
            }
            catch (Exception e) { Plugin.Log($"fireship: patch {t.Name}.{m} FAILED: {e.Message}"); }
        }

        public static void Install(Harmony h)
        {
            // the game's own engagements with the train never fire anything (the AI's included: AiTick gives the order)
            P(h, typeof(ObjectBase), nameof(ObjectBase.HandleEngageTasks), pre: nameof(TasksPre), prio: Priority.High);
            P(h, typeof(WeaponSystemLauncher), nameof(WeaponSystemLauncher.launch), pre: nameof(LaunchPre));
            // choosing and ordering: the attack state of the map with the fire train selected
            var att = AccessTools.TypeByName("SeapowerUI.ViewModels.AttackingState");    // internal to the game
            if (att == null) Plugin.Log("fireship: AttackingState NOT FOUND - no orders from the map");
            else
            {
                _attSource = AccessTools.Property(att, "Source"); _attAmmo = AccessTools.Property(att, "Ammunition");
                P(h, att, "MouseAction", pre: nameof(AttackMousePre), prio: Priority.First);
                P(h, att, "Update", post: nameof(AttackUpdatePost));
                P(h, att, "OnExit", post: nameof(AttackExitPost));
            }
            // a missile: no orders from the player once ablaze, no rudder or telegraph from anyone but Broadside
            P(h, typeof(ObjectBase), "get_AcceptsOrdersFromPlayer", post: nameof(AcceptsPost));
            P(h, typeof(Vessel), nameof(Vessel.setRudderAngle), pre: nameof(RudderPre), prio: Priority.Last);
            P(h, typeof(Vessel), nameof(Vessel.turnRudderLeft), pre: nameof(BlockPre), prio: Priority.First);
            P(h, typeof(Vessel), nameof(Vessel.turnRudderRight), pre: nameof(BlockPre), prio: Priority.First);
            P(h, typeof(Vessel), nameof(Vessel.setTelegraph), pre: nameof(TelPre), prio: Priority.Last);
            P(h, typeof(Vessel), nameof(Vessel.increaseTelegraph), pre: nameof(BlockPre), prio: Priority.First);
            P(h, typeof(Vessel), nameof(Vessel.decreaseTelegraph), pre: nameof(BlockPre), prio: Priority.First);
            // Cease fire during the fuse
            P(h, typeof(ObjectBase), nameof(ObjectBase.CeaseFire), pre: nameof(CeasePre));
            // the map views of the units (to draw on)
            try { foreach (var c in AccessTools.GetDeclaredConstructors(typeof(MapUnitViewModel))) h.Patch(c, postfix: new HarmonyMethod(typeof(Fireship), nameof(VmPost))); Plugin.Log("fireship: patched MapUnitViewModel..ctor"); }
            catch (Exception e) { Plugin.Log("fireship: map view patch FAILED: " + e.Message); }
        }

        // the map views: the game may build them empty and set the unit later, so they are matched when needed
        static readonly Dictionary<ObjectBase, MapUnitViewModel> Vms = new Dictionary<ObjectBase, MapUnitViewModel>();
        static readonly List<WeakReference> Vlist = new List<WeakReference>();
        static void VmPost(MapUnitViewModel __instance) { try { Vlist.Add(new WeakReference(__instance)); } catch { } }
        static List<MapUnitViewModel> AllVms(ObjectBase o)
        {
            var r = new List<MapUnitViewModel>();
            for (int i = Vlist.Count - 1; i >= 0; i--)
            {
                var m = Vlist[i].Target as MapUnitViewModel;
                if (m == null) { Vlist.RemoveAt(i); continue; }
                try { if (m.Unit?.BaseObject == o) r.Add(m); } catch { }
            }
            return r;
        }
        static MapUnitViewModel FindVm(ObjectBase o)
        {
            if (o == null) return null;
            if (Vms.TryGetValue(o, out var vm)) { try { if (vm.Unit?.BaseObject == o) return vm; } catch { } Vms.Remove(o); }
            for (int i = Vlist.Count - 1; i >= 0; i--)
            {
                var m = Vlist[i].Target as MapUnitViewModel;
                if (m == null) { Vlist.RemoveAt(i); continue; }
                try { var b = m.Unit?.BaseObject; if (b != null) Vms[b] = m; if (b == o) return m; } catch { }
            }
            return null;
        }

        static void RudderPre(Vessel __instance, ref float set)
        { if (!_own && Jobs.TryGetValue(__instance, out var j)) set = __instance.getSetRudderAngle(); }      // only Broadside moves it
        static void TelPre(Vessel __instance, ref int telegraph)
        { if (!_own && Jobs.TryGetValue(__instance, out var j)) telegraph = j.Tel; }
        static bool BlockPre(Vessel __instance) => !Jobs.ContainsKey(__instance);
        static void AcceptsPost(ObjectBase __instance, ref bool __result)
        { if (__result && Jobs.TryGetValue(__instance, out var j) && j.Phase >= 1) __result = false; }   // during the fuse: Cease fire must reach her

        // ------------------------------------------------------------------ what she is
        /// <summary>The round of her fire room: bs_fireship_train (a fireship) or bs_fireship_explosion (an explosion vessel).</summary>
        static string TrainOf(ObjectBase o)
        {
            try { foreach (var w in o._obp._weaponSystems) if (IsFireRoom(w, out string a)) return a; } catch { }
            return null;
        }
        /// <summary>0.5.6: the profile follows the loaded train, so one ship can carry both loadouts (Intrepid: Fireship, Explosion).
        /// Unit ini sections [Fireship] and [Explosion] override the numbers of their profile.</summary>
        public static Spec SpecOf(ObjectBase o)
        {
            if (o != null && Jobs.TryGetValue(o, out var job)) return job.S;
            string train = o != null ? TrainOf(o) : null;
            bool expl = train != null && train.IndexOf("explosion", StringComparison.OrdinalIgnoreCase) >= 0;
            string key = (o?._obp?._objectIniName ?? "") + (expl ? "|explosion" : "|fireship");
            if (Specs.TryGetValue(key, out var s)) return s;
            s = Spec.For(expl ? "explosion" : "fireship");
            try
            {
                var obp = o._obp; string folder = string.IsNullOrEmpty(obp._objectIniFolder) ? "vessels" : obp._objectIniFolder;
                var ini = Utils.openIniFile("/" + folder, "/" + obp._objectIniName + ".ini", false);
                string sec = expl ? "Explosion" : "Fireship";
                if (ini != null && !expl && ini.doesSectionExist("Fireship"))
                    s = Spec.For((ini.readValue("Fireship", "Profile", "fireship", performLogging: false) ?? "fireship").Trim());
                if (ini != null && ini.doesSectionExist(sec))
                {
                    s.FuseS = Mathf.Max(5f, ini.readValue(sec, "FuseS", s.FuseS, performLogging: false));
                    s.BurnS = Mathf.Max(5f, ini.readValue(sec, "BurnS", s.BurnS, performLogging: false));
                    s.SpreadM = Mathf.Max(10f, ini.readValue(sec, "SpreadM", s.SpreadM, performLogging: false));
                    s.BlastM = Mathf.Max(10f, ini.readValue(sec, "BlastM", s.BlastM, performLogging: false));
                    s.BlastPower = Mathf.Max(0f, ini.readValue(sec, "BlastPower", s.BlastPower, performLogging: false));
                    s.ContactM = Mathf.Max(15f, ini.readValue(sec, "ContactM", s.ContactM, performLogging: false));
                }
            }
            catch (Exception e) { Plugin.Log("fireship spec: " + e.Message); }
            Specs[key] = s;
            Plugin.Log($"fireship spec {key}: train {train ?? "none"}, fuse {s.FuseS:0} s, blaze {s.BurnS:0} s, blast {s.BlastM:0} m power {s.BlastPower:0}");
            return s;
        }


        /// <summary>The fire room: a weapon system holding the train, in its magazine or loaded in the launcher (PreloadAmmunition).</summary>
        static bool IsFireRoom(WeaponSystem w, out string ammo)
        {
            ammo = null;
            try
            {
                var mag = w?._vwp?._associatedMagazine;
                if (mag != null)
                    foreach (var a in mag._ammunitionList)
                    {
                        string n = a?._ap?._ammunitionFileName;
                        if (IsTrain(n)) { ammo = n; return true; }      // 0.5.5b: listed is enough - the game shifts the round between magazine and launcher
                    }
                if (w is WeaponSystemLauncher l)
                {
                    var loaded = l.GetLoadedAmmoInfo();
                    if (loaded != null) foreach (var kv in loaded) if (IsTrain(kv.Key)) { ammo = kv.Key; return true; }
                }
            }
            catch { }
            return false;
        }

        static readonly HashSet<ObjectBase> Spent = new HashSet<ObjectBase>();
        public static bool Primed(ObjectBase o)
        {
            if (o == null || Lit(o) || Spent.Contains(o)) return false;
            try { foreach (var w in o._obp._weaponSystems) if (IsFireRoom(w, out _)) return true; } catch { }
            return false;
        }

        /// <summary>Self-check written once per ship at the start: what Broadside sees of her fire room.</summary>
        static void Diagnose(ObjectBase o)
        {
            if (o == null || !Checked.Add(o)) return;
            try
            {
                var parts = new List<string>(); bool any = false;
                foreach (var w in o._obp._weaponSystems)
                {
                    var mag = w?._vwp?._associatedMagazine; string m = "";
                    if (mag != null) foreach (var a in mag._ammunitionList) { string n = a?._ap?._ammunitionFileName; if (IsTrain(n)) { m += $" magazine {n}={mag.getAmmunitionCount(n)}"; any = true; } }
                    if (w is WeaponSystemLauncher l) { var li = l.GetLoadedAmmoInfo(); if (li != null) foreach (var kv in li) { m += $" launcher {kv.Key}={kv.Value}"; if (IsTrain(kv.Key)) any = true; } }
                    if (m.Length > 0) parts.Add(m.Trim());
                }
                if (!any) return;
                var s = SpecOf(o);
                var model = SailLink.FireshipModel(o, out float wf, out float tws, out float ch);
                Plugin.Log($"{Names.Of(o)}: FIRESHIP CHECK - map view {(FindVm(o) != null ? "found" : "NOT FOUND")}, primed {Primed(o)} [{string.Join("; ", parts)}], {s.Profile} fuse {s.FuseS:0} s blaze {s.BurnS:0} s spread {s.SpreadM:0} m blast {s.BlastM:0} m, Sail model {(model != null ? $"yes (wind from {wf:0} at {tws:0} kn, close-hauled {ch:0}, beam reach {model.Kn(90f):0.0} kn)" : "NO (Sail 0.5.11 needed: cardioids become circles)")}");
            }
            catch (Exception e) { Plugin.Log("fireship check: " + e.Message); }
        }

        // ------------------------------------------------------------------ the game's own engagements with the train: dropped
        static void TasksPre(ObjectBase __instance)
        {
            try
            {
                var list = __instance._currentEngageTasks; if (list == null || list.Count == 0) return;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var t = list[i]; if (t == null || !IsTrain(t._ammoId)) continue;
                    int uid = t._uid; list.RemoveAt(i);
                    try { __instance.EndAlignment(uid, "Broadside"); } catch { }
                }
            }
            catch (Exception e) { Plugin.Log("fireship (tasks): " + e.Message); }
        }

        static bool LaunchPre(WeaponSystemLauncher __instance, ref bool __result)
        {
            string ammo = null;
            try { ammo = __instance._ammoForEngage?._ap?._ammunitionFileName; } catch { }
            if (!IsTrain(ammo)) return true;
            __result = false;
            try { var task = __instance._takenEngageTask; __instance.EndEngageTask(true); if (task != null) __instance._baseObject.RemoveEngageTask(task); } catch { }
            return false;
        }

        // ------------------------------------------------------------------ choosing on the map, and the order
        static object _choosing; static Vessel _chooser; static System.Reflection.PropertyInfo _attSource, _attAmmo;

        static Vessel ChoosingFireship(object st)
        {
            try
            {
                if (st == null || _attSource == null || _attAmmo == null) return null;
                if (IsTrain(_attAmmo.GetValue(st) as string) && _attSource.GetValue(st) is Vessel v && v._taskforce == Globals._playerTaskforce && !v.IsDestroyed && (Primed(v) || Lit(v))) return v;
            }
            catch { }
            return null;
        }

        static bool AttackMousePre(object __instance, object v, Noesis.RoutedEventArgs args, GeoPosition mousePosition, ref bool handled, ref Noesis.HitTestResultBehavior __result)
        {
            var fs = ChoosingFireship(__instance); if (fs == null) return true;
            try
            {
                if (!(args is Noesis.MouseButtonEventArgs mb)) return true;
                bool right = false, down = false;
                try { right = mb.ChangedButton == Noesis.MouseButton.Right; down = mb.ButtonState == Noesis.MouseButtonState.Pressed; } catch { }
                if (!right) try { right = down = mb.RightButton == Noesis.MouseButtonState.Pressed; } catch { }
                if (!right) return true;
                handled = true; __result = Noesis.HitTestResultBehavior.Stop;
                if (!down) return false;
                if (Lit(fs)) { Ui.Alert(fs, $"{Names.Of(fs)} is already running for her target"); return false; }
                ObjectBase target = null;
                try { if (v is MapUnitViewModel mvm) target = mvm.Unit?.BaseObject; } catch { }
                if (target != null && (target == fs || target._taskforce == fs._taskforce || !(target is Vessel))) target = null;
                Vector3 point = mousePosition.ToUnity();
                Plugin.Log($"{Names.Of(fs)}: fireship order by right-click: {(target != null ? "ship " + Names.Of(target) : "point")} at {mousePosition}");
                Order(fs, target, point, "by order");
            }
            catch (Exception e) { Plugin.Log("fireship (click): " + e.Message); }
            return false;
        }

        static void AttackUpdatePost(object __instance)
        {
            var fs = ChoosingFireship(__instance);
            if (fs == null || Lit(fs)) { if (_chooser != null && (fs == null || fs != _chooser || Lit(fs))) { Track.Drop(_chooser, true); _chooser = null; _choosing = null; } return; }
            Diagnose(fs);
            if (_chooser != fs) { if (_chooser != null) Track.Drop(_chooser, true); _chooser = fs; _choosing = __instance; }
            Track.Ensure(fs, true);
        }

        static void AttackExitPost(object __instance)
        {
            if (_choosing == __instance && _chooser != null) { Track.Drop(_chooser, true); _chooser = null; _choosing = null; }
        }

        /// <summary>The order: she becomes a missile for the target ship (or the point).</summary>
        public static void Order(Vessel v, ObjectBase target, Vector3 point, string why)
        {
            if (v == null || v.IsDestroyed || Jobs.ContainsKey(v)) return;
            try { if (v.Compartments != null && v.Compartments._isSinking) return; } catch { }
            if (Runner.Ships.TryGetValue(v, out var s) && s.Struck) { Ui.Alert(v, $"{Names.Of(v)} has struck: her fire room will not be lit"); return; }
            if (!Primed(v)) { Ui.Alert(v, $"{Names.Of(v)}: no fire room primed"); Plugin.Log($"{Names.Of(v)}: fireship order refused - no train found (see FIRESHIP CHECK)"); return; }
            var spec = SpecOf(v);
            var j = new Job { V = v, Name = Names.Of(v), S = spec, Lit = GameTime.missionElapsedTime, Phase = 0, Target = target, Point = point, Pos = ((Component)v).transform.position };
            try { j.OrigName = v.Name.Value; } catch { }
            Jobs[v] = j; Spent.Add(v);
            // the train is spent
            try
            {
                foreach (var w in v._obp._weaponSystems)
                    if (IsFireRoom(w, out string ammo))
                    {
                        try { w._vwp._associatedMagazine.setAmmunitionCount(ammo, 0); } catch { }
                        try { v.setAmmunitionAmount(ammo, 0); } catch { }
                    }
            }
            catch { }
            try { v.ClearEngageTasks(); } catch { }
            if (s != null) try { s.Release("a fireship: Broadside steers her"); } catch { }
            SailLink.FireshipSail(v, true);
            // 28/11: nobody stays aboard a fireship once the train is lit - the crew leaves her (no boats drawn)
            SailLink.FireshipCrew(v, true, "the train is lit");
            HideCrew(j, true);
            Helm(j, true);
            Plugin.Log($"{j.Name}: FIRESHIP ORDERED ({why}, {spec.Profile}) for {(target != null ? Names.Of(target) : "a point")} {Dist(j.Pos, target != null ? ((Component)target).transform.position : point):0} m off; {Kn(v):0.0} kn; fire in {spec.FuseS:0} s, explosion in {spec.FuseS + spec.BurnS:0} s");
            Ui.Alert(v, $"{j.Name}: the train is lit and her crew has left her! All sail, she runs for {(target != null ? Names.Of(target) : "the point")} and nobody steers her now. Fire in {Clock(spec.FuseS)}, she blows up in {Clock(spec.FuseS + spec.BurnS)}. Cease fire puts the train out before the fire.");
        }

        /// <summary>Cease fire during the fuse: the train is put out, she is given back (from the player's commands only).</summary>
        static void CeasePre(ObjectBase __instance)
        {
            if (!Jobs.TryGetValue(__instance, out var j) || j.Phase != 0) return;
            if (__instance._taskforce != Globals._playerTaskforce) return;
            try
            {
                var st = new StackTrace(2, false); bool player = false;
                for (int i = 0; i < st.FrameCount && i < 12; i++)
                {
                    var t = st.GetFrame(i)?.GetMethod()?.DeclaringType?.Name ?? "";
                    if (t.Contains("InputHandler") || t.Contains("InteractionState") || t.Contains("UnitSelectedState") || t.Contains("ViewModel") || t.Contains("UnitFormation")) { player = true; break; }
                }
                if (!player) return;
            }
            catch { return; }
            Abort(j, "Cease fire");
        }

        static void Abort(Job j, string why)
        {
            var v = j.V;
            Jobs.Remove(v);
            try { if (j.OrigName != null) v.Name.Value = j.OrigName; } catch { }
            SailLink.FireshipSail(v, false);
            SailLink.FireshipCrew(v, false, "back aboard");
            HideCrew(j, false);
            Track.Drop(v, false);
            Plugin.Log($"{j.Name}: fireship stopped ({why}) {GameTime.missionElapsedTime - j.Lit:0} s after the order: the train is put out (spent)");
            Ui.Alert(v, $"{j.Name}: {why} - the train is put out; she answers the helm again (the fire room is spent)");
        }

        /// <summary>The crew figures of the model (objects named "...crew...") are hidden while she runs empty.</summary>
        static void HideCrew(Job j, bool hide)
        {
            try
            {
                if (hide)
                {
                    foreach (var r in ((Component)j.V).GetComponentsInChildren<Renderer>(true))
                        if (r != null && r.enabled && r.gameObject.name.IndexOf("crew", StringComparison.OrdinalIgnoreCase) >= 0) { r.enabled = false; j.Hidden.Add(r); }
                    Plugin.Log($"{j.Name}: crew away - {j.Hidden.Count} crew figures hidden");
                }
                else { foreach (var r in j.Hidden) if (r != null) r.enabled = true; j.Hidden.Clear(); }
            }
            catch (Exception e) { Plugin.Log("fireship crew figures: " + e.Message); }
        }

        static string Clock(float s) => s >= 60f ? $"{(int)(s / 60f)} min {(int)(s % 60f):00} s" : $"{s:0} s";
        static float Heading(Vector3 f) => (Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg + 360f) % 360f;
        static float Kn(ObjectBase o) { try { return Mathf.Abs(o.getVelocityInKnots()); } catch { return 0f; } }
        static float Dist(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude * Constants.UNITY_TO_METER;

        // ------------------------------------------------------------------ plane arithmetic (metres from an origin)
        static P2 ToP(Vector3 p, Vector3 o) => new P2((p.x - o.x) * Constants.UNITY_TO_METER, (p.z - o.z) * Constants.UNITY_TO_METER);
        static Vector3 ToU(P2 p, Vector3 o) => new Vector3(o.x + (float)p.X * Constants.METER_TO_UNITY, o.y, o.z + (float)p.Y * Constants.METER_TO_UNITY);
        static P2 VelMs(ObjectBase o) { try { var v = o._velocityVecInUnity; return new P2(v.x * Constants.UNITY_TO_METER, v.z * Constants.UNITY_TO_METER); } catch { return new P2(0, 0); } }
        static FsState StateOf(Vessel v, Vector3 origin)
        {
            var tr = ((Component)v).transform;
            return new FsState { Pos = ToP(tr.position, origin), Hdg = Heading(tr.forward), Kn = Kn(v) };
        }

        /// <summary>Broadside's helm: steer for the target (with lead) or the point, close-hauled at most; all sail; grapple alongside.
        /// Her name on screen shows the time left.</summary>
        static void Helm(Job j, bool force)
        {
            var v = j.V; var origin = ((Component)v).transform.position;
            var st = StateOf(v, origin);
            var model = SailLink.FireshipModel(v, out float windFrom, out float tws, out float close);
            if (float.IsNaN(windFrom)) { windFrom = SailLink.WindFrom(v); close = SailLink.CloseHauled(v); }
            P2 aim;
            if (j.Target != null && !j.Target.IsDestroyed)
            {
                var tp = ToP(((Component)j.Target).transform.position, origin);
                if (!j.Hooked && FireshipCalc.Contact(st.Pos, tp, j.S.ContactM))
                {
                    j.Hooked = true; j.Tel = 0; SailLink.FireshipSail(v, false); try { SailLink.FireshipSail(v, false); } catch { }
                    Plugin.Log($"{j.Name}: grappled alongside {Names.Of(j.Target)}"); Ui.Alert(v, $"{j.Name} has hooked on to {Names.Of(j.Target)}!");
                }
                aim = j.Hooked ? tp : FireshipCalc.Lead(st, tp, VelMs(j.Target), Math.Max(st.Kn, 3.0));
            }
            else aim = ToP(j.Point, origin);
            double want = float.IsNaN(windFrom) ? (aim - st.Pos).Bearing : FireshipCalc.Steer(st, aim, windFrom, close, j.Guide);
            j.Want = (float)want;
            float delta = Mathf.DeltaAngle((float)st.Hdg, (float)want);
            _own = true;
            try { v.SetRudderToHeading(delta, 25f, 2f); } catch { }
            try { if (v.getTelegraph() != j.Tel) v.setTelegraph(j.Tel); } catch { }
            _own = false;
            try { v.CourseCommand.Value = new SetCourse((float)want); } catch { }
            try { if (v._currentEngageTasks != null && v._currentEngageTasks.Count > 0) v.ClearEngageTasks(); } catch { }
            double now = GameTime.missionElapsedTime;
            if (now >= j.NextLog) { j.NextLog = now + 15.0; Plugin.Log($"{j.Name}: fireship run t={now - j.Lit:0} s phase {j.Phase} hdg {st.Hdg:0} -> {want:0} ({(j.Guide.Side != 0 ? "close-hauled" : "direct")}), {st.Kn:0.0} kn, {(aim - st.Pos).Len:0} m to go{(j.Hooked ? ", grappled" : "")}"); }
            try
            {
                double t = now - j.Lit;
                int left = (int)Math.Ceiling(j.Phase == 0 ? j.S.FuseS - t : j.S.FuseS + j.S.BurnS - t);
                if (left < 0) left = 0;
                if (force || left != j.LastShown)
                {
                    j.LastShown = left;
                    string what = j.Phase == 0 ? (j.S.Profile == "explosion" ? "FUSE" : "FIRE IN") : "BLOWS UP IN";
                    v.Name.Value = $"{j.Name} - {what} {left / 60}:{left % 60:00}";
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ every frame (from the Runner)
        public static void Tick()
        {
            if (!ReferenceEquals(_mission, Globals._playerTaskforce)) { _mission = Globals._playerTaskforce; Jobs.Clear(); AiLook.Clear(); Specs.Clear(); Checked.Clear(); Spent.Clear(); Track.ClearAll(); Vms.Clear(); _chooser = null; _choosing = null; }
            foreach (var kv in Jobs) if (kv.Value.Phase < 2) Track.Ensure(kv.Value.V, false);
            Track.RefreshAll();
            if (GameTime.IsPaused()) return;
            double now = GameTime.missionElapsedTime;
            List<ObjectBase> done = null;
            foreach (var kv in Jobs)
            {
                var j = kv.Value;
                try { if (!Step(j, now)) (done ??= new List<ObjectBase>()).Add(kv.Key); }
                catch (Exception e) { Plugin.Log("fireship " + j.Name + ": " + e.Message); (done ??= new List<ObjectBase>()).Add(kv.Key); }
            }
            if (done != null) foreach (var d in done) { Jobs.Remove(d); Track.Drop(d, false); }
            AiTick(now);
        }

        /// <summary>false: finished.</summary>
        static bool Step(Job j, double now)
        {
            var v = j.V;
            if (v == null || v.IsDestroyed) return false;
            bool sinking = false; try { sinking = v.Compartments != null && v.Compartments._isSinking; } catch { }
            j.Pos = ((Component)v).transform.position;
            double t = now - j.Lit;
            if (j.Phase == 0)
            {
                if (sinking) { try { if (j.OrigName != null) v.Name.Value = j.OrigName; } catch { } SailLink.FireshipSail(v, false); Plugin.Log($"{j.Name}: the fireship sinks before the fire is out of the train"); return false; }
                Helm(j, false);
                if (t >= j.S.FuseS)
                {
                    j.Phase = 1; j.NextSpread = now + 3.0;
                    Plugin.Log($"{j.Name}: the fireship is ablaze");
                    Ui.Alert(v, $"{j.Name} is ablaze from stem to stern!");
                    Blaze(v);
                }
                return true;
            }
            if (j.Phase == 1)
            {
                Helm(j, false);
                if (now >= j.NextSpread) { j.NextSpread = now + 10.0; Blaze(v); Spread(j); }
                if (t >= j.S.FuseS + j.S.BurnS || sinking) { try { if (j.OrigName != null) v.Name.Value = j.OrigName; } catch { } SailLink.FireshipSail(v, false); Explode(j); return false; }
                return true;
            }
            return false;
        }

        static void Blaze(Vessel v)
        {
            try
            {
                var c = v.Compartments; var list = c?._systemCompartments; if (list == null) return;
                foreach (var sc in list) sc.AddCompartmentFire(1.0f, 0.05f);
                c.updateFireEffect();
            }
            catch (Exception e) { Plugin.Log("fireship blaze: " + e.Message); }
        }

        static void SetAfire(ObjectBase o, string why, int fires = 1, float size = 0.6f)
        {
            try
            {
                var c = o.Compartments; var list = c?._systemCompartments; if (list == null || list.Length == 0) return;
                for (int k = 0; k < fires; k++) list[UnityEngine.Random.Range(0, list.Length)].AddCompartmentFire(size, 0.03f + 0.02f * size);
                c.updateFireEffect();
                Plugin.Log($"{Names.Of(o)}: set afire by {why}");
                Ui.Alert(o, $"{Names.Of(o)} has caught fire from {why}!");
            }
            catch (Exception e) { Plugin.Log("fireship fire: " + e.Message); }
        }

        /// <summary>The fire jumps: almost surely to a ship alongside, likely within SpreadM, farther to leeward.</summary>
        static void Spread(Job j)
        {
            var all = Singleton<ObjectsManager>.Instance?._listOfAllUnits; if (all == null) return;
            float windFrom = SailLink.WindFrom(j.V);
            foreach (var o in all)
            {
                if (o == null || o == j.V || o.IsDestroyed || !(o is Vessel)) continue;
                Vector3 p = ((Component)o).transform.position;
                float d = Dist(j.Pos, p);
                float reach = j.S.SpreadM;
                if (!float.IsNaN(windFrom))
                {
                    float brg = Mathf.Atan2(p.x - j.Pos.x, p.z - j.Pos.z) * Mathf.Rad2Deg;
                    float lee = Mathf.Cos((brg - (windFrom + 180f)) * Mathf.Deg2Rad);       // 1: dead to leeward
                    reach *= 1f + 0.6f * Mathf.Max(0f, lee) - 0.3f * Mathf.Max(0f, -lee);
                }
                if (d > reach) continue;
                float p0 = d <= j.S.ContactM ? 0.9f : 0.5f * (1f - (d - j.S.ContactM) / Mathf.Max(1f, reach - j.S.ContactM));
                bool hooked = j.Hooked && o == j.Target;
                if (hooked || UnityEngine.Random.value < p0) SetAfire(o, "the fireship " + j.Name, hooked ? 2 : 1, hooked ? 0.9f : 0.6f);   // grappled: the flames climb her side every 10 s
            }
        }

        static void Explode(Job j)
        {
            var v = j.V; var tr = ((Component)v).transform; Vector3 pos = tr.position + tr.up * (2f * Constants.METER_TO_UNITY);
            Plugin.Log($"{j.Name}: the fireship blows up ({j.S.Profile}, {j.S.BlastM:0} m)");
            Ui.Alert(v, $"{j.Name} has blown up!");
            try
            {
                var ini = v._obp?.Simple?._ini;
                Effect fx = ini != null ? new Effect(ini, "Particles", "MagazineExplosionEffect") : null;
                if (fx == null || !fx._isAvailable)
                {
                    fx = new Effect(ini, "Particles", "MagazineExplosionEffect_");
                    fx._singleEffect = Singleton<ResourceLoader>.Instance.getGameObjectResource("effects/explosions/emitters/Ammo_ship_explosion_1", suppressError: true);
                    fx._isAvailable = fx._singleEffect != null;
                }
                if (fx._isAvailable) Singleton<EffectsManager>.Instance.spawnEffect(new EffectParameters(fx, pos, true, 1f));
            }
            catch (Exception e) { Plugin.Log("fireship effect: " + e.Message); }
            try
            {
                var ap = new AmmunitionParameters { _addFire = 3, _impactSizeUnity = j.S.BlastM * Constants.METER_TO_UNITY, _impactSize = AmmunitionParameters.ImpactSize.VeryLarge,
                                                    _penetration = AmmunitionParameters.Penetration.Always, _warheadPower = j.S.BlastPower };
                var bz = new Blastzone(ap, pos, Vector3.zero, v) { _isSecondaryExplosion = true };
                bz.CreateExplosion();
            }
            catch (Exception e) { Plugin.Log("fireship blast: " + e.Message); }
            // the burning wreck sets afire what is close alongside when she goes up
            try
            {
                var all = Singleton<ObjectsManager>.Instance?._listOfAllUnits;
                if (all != null) foreach (var o in all)
                    {
                        if (o == null || o == v || o.IsDestroyed || !(o is Vessel)) continue;
                        float d = Dist(j.Pos, ((Component)o).transform.position);
                        float k = 1f - d / j.S.BlastM; if (k <= 0f) continue;
                        bool hooked = j.Hooked && o == j.Target;
                        // 0.5.5b (more damage): burning timbers, men and rigging, worst alongside
                        if (hooked || d < j.S.ContactM * 1.5f) { SetAfire(o, "the explosion of " + j.Name, 3, 1.0f); SailLink.CrewHit(o, UnityEngine.Random.Range(12, 30), "the explosion of the fireship " + j.Name); SailLink.RigHit(o, ((Component)o).transform.position, 3f, 25f, "the explosion of the fireship"); }
                        else
                        {
                            if (UnityEngine.Random.value < 0.9f * k) SetAfire(o, "the explosion of " + j.Name, k > 0.5f ? 2 : 1, 0.5f + 0.5f * k);
                            int men = (int)(15f * k * k); if (men > 0) SailLink.CrewHit(o, men, "the explosion of the fireship " + j.Name);
                            if (k > 0.3f) SailLink.RigHit(o, ((Component)o).transform.position, 2f * k, 20f, "the explosion of the fireship");
                        }
                    }
            }
            catch { }
            SailLink.CrewHit(v, 100000, "fireship explosion");
            try { v.Compartments.Sink(Compartments.SinkFocus.All, maxFlood: true); } catch (Exception e) { Plugin.Log("fireship sink: " + e.Message); }
        }


        // ------------------------------------------------------------------ the AI's fireships, and their victims
        static void AiTick(double now)
        {
            var all = Singleton<ObjectsManager>.Instance?._listOfAllUnits; if (all == null) return;
            foreach (var o in all)
            {
                if (!(o is Vessel v) || v.IsDestroyed || Jobs.ContainsKey(v)) continue;
                if (AiLook.TryGetValue(v, out var next) && now < next) continue;
                AiLook[v] = now + 2.0;
                if (!Primed(v)) { AiLook[v] = now + 30.0; continue; }
                Diagnose(v);
                if (v._taskforce == Globals._playerTaskforce) continue;    // the player's fireships wait for his order
                if (Runner.Ships.TryGetValue(v, out var s) && s.Struck) continue;
                try { if (v._weaponStatus != ObjectBase.WeaponStatus.Free) continue; } catch { }
                var e = NearestEnemy(v, Plugin.AiSearchNm.Value * 1852f, out float d);
                if (e == null) continue;
                var me = ((Component)v).transform; Vector3 ep = ((Component)e).transform.position;
                // before the order she sails for the enemy herself (lead, close-hauled at most)
                var model = SailLink.FireshipModel(v, out float wind, out _, out float close);
                if (float.IsNaN(wind)) { wind = SailLink.WindFrom(v); close = SailLink.CloseHauled(v); }
                var st = StateOf(v, me.position);
                var aim = FireshipCalc.Lead(st, ToP(ep, me.position), VelMs(e), Math.Max(st.Kn, 3.0));
                double want = float.IsNaN(wind) ? (aim - st.Pos).Bearing : FireshipCalc.Steer(st, aim, wind, close, new FsGuide());
                try { v.CourseCommand.Value = new SetCourse((float)want); } catch { }
                bool windward = !float.IsNaN(wind) && Mathf.Abs(Mathf.DeltaAngle(wind, Heading(ep - me.position))) > 100f;    // the enemy lies to leeward of her
                if (d < Plugin.FireshipAiLightM.Value * (windward ? 1.2f : 0.8f)) Order(v, e, ep, $"her captain, {d:0} m from {Names.Of(e)}");
            }
            // ships threatened by a lit fireship: at anchor, they cut their cables
            foreach (var kv in Jobs)
            {
                var j = kv.Value;
                foreach (var o in all)
                {
                    if (!(o is Vessel v) || v == j.V || v.IsDestroyed || v._taskforce == Globals._playerTaskforce) continue;
                    if (Dist(j.Pos, ((Component)v).transform.position) > 600f || !SailLink.Anchored(v)) continue;
                    if (SailLink.CutCable(v)) { Plugin.Log($"{Names.Of(v)}: cuts her cable to escape the fireship {j.Name}"); Ui.Alert(v, $"{Names.Of(v)} cuts her cable to escape the fireship!"); }
                }
            }
        }

        /// <summary>A lit fireship close to her is what an AI ship fires at first (Tactics: target choice).</summary>
        public static ObjectBase ThreatTo(Vessel v, float withinM)
        {
            ObjectBase best = null; float bd = withinM;
            foreach (var kv in Jobs)
            {
                var j = kv.Value; if (j.V == null || j.V.IsDestroyed || j.V._taskforce == v._taskforce) continue;
                float d = Dist(j.Pos, ((Component)v).transform.position);
                if (d < bd) { bd = d; best = j.V; }
            }
            return best;
        }

        static ObjectBase NearestEnemy(Vessel v, float maxM, out float dist)
        {
            dist = float.MaxValue; ObjectBase best = null;
            try
            {
                var known = v._taskforce?.PlottingTable?.LocalVehicles; if (known == null) return null;
                Vector3 p = ((Component)v).transform.position;
                foreach (var kv in known)
                {
                    var t = kv.Key;
                    if (t == null || t.IsDestroyed || !(t is Vessel)) continue;
                    try { if (t.Compartments != null && t.Compartments._isSinking) continue; } catch { }
                    try { if (v._taskforce.RelationshipTo(t._taskforce) != RelationsState.Hostile) continue; } catch { continue; }
                    float d = Dist(p, ((Component)t).transform.position);
                    if (d < maxM && d < dist) { dist = d; best = t; }
                }
            }
            catch { }
            return best;
        }


        // ------------------------------------------------------------------ the map
        /// <summary>What the map shows for a fireship: while choosing, the two cardioids (fire, explosion) on the wind;
        /// once ordered, her predicted run with the fire and the explosion, and their reach.
        /// Drawn like the game's own firing arcs (WeaponArcSegmentViewModel): an overlay of the unit's map view, added to its
        /// Sources, slots on draw layer 128 with the gizmo layer of the info overlays. One per map view of the unit.</summary>
        internal sealed class Track : MapRenderable, IOverlay, IDisposable
        {
            static readonly Dictionary<ObjectBase, List<Track>> Shown = new Dictionary<ObjectBase, List<Track>>();
            static readonly HashSet<ObjectBase> Logged = new HashSet<ObjectBase>();
            readonly MapUnitViewModel _vm; readonly MapSourceSet _sources; readonly Vessel _v; readonly bool _choosing; readonly byte _layer; readonly float _thick;
            readonly List<GeoPosition> _a = new List<GeoPosition>(), _b = new List<GeoPosition>(), _c = new List<GeoPosition>(), _d = new List<GeoPosition>();
            float _next; bool _inOverlay;
            static bool _rendered;

            Track(MapUnitViewModel vm, MapSourceSet sources, Vessel v, bool choosing)
            {
                _vm = vm; _sources = sources; _v = v; _choosing = choosing;
                _layer = GizmoLayerManager.StoreLayer("UNASSIGNED_INFO");
                try { _thick = UI_Parameters.MapValue("WeaponRangesThickness", false); } catch { _thick = 1.5f; }
                Rebuild(true);
                _sources.Add(this);
                try { vm.Overlay.Add(this); _inOverlay = true; } catch (Exception e) { Plugin.Log("fireship map: overlay add: " + e.Message); }
                MarkDirty();
            }

            public void Update() { }

            public static void Ensure(Vessel v, bool choosing)
            {
                if (v == null) return;
                if (Shown.TryGetValue(v, out var list) && list.Count > 0)
                {
                    if (list[0]._choosing == choosing) return;
                    Drop(v, list[0]._choosing);
                }
                var vms = AllVms(v);
                if (vms.Count == 0) { if (Logged.Add(v)) Plugin.Log($"fireship map: no map view found for {Names.Of(v)}"); return; }
                var made = new List<Track>();
                foreach (var vm in vms)
                {
                    try
                    {
                        var src = Traverse.Create(vm).Property("Sources").GetValue<MapSourceSet>();
                        if (src == null) continue;
                        made.Add(new Track(vm, src, v, choosing));
                    }
                    catch (Exception e) { Plugin.Log("fireship map: " + e.Message); }
                }
                Shown[v] = made;
                if (Logged.Add(v) || !choosing) Plugin.Log($"fireship map: {(choosing ? "cardioids" : "run")} shown for {Base(v)} on {made.Count} of {vms.Count} map views");
            }
            public static void Drop(ObjectBase v, bool choosing)
            {
                if (v == null || !Shown.TryGetValue(v, out var list) || list.Count == 0 || list[0]._choosing != choosing) return;
                Shown.Remove(v);
                foreach (var t in list) try { t.Dispose(); } catch { }
            }
            public static void ClearAll() { foreach (var l in Shown.Values) foreach (var t in l) try { t.Dispose(); } catch { } Shown.Clear(); Logged.Clear(); }
            public static void RefreshAll()
            {
                if (Shown.Count == 0) return;
                List<ObjectBase> dead = null;
                foreach (var kv in Shown)
                {
                    var l = kv.Value; if (l.Count == 0) continue;
                    var t0 = l[0];
                    if (t0._v == null || t0._v.IsDestroyed || (!t0._choosing && !Lit(t0._v))) { (dead ??= new List<ObjectBase>()).Add(kv.Key); continue; }
                    foreach (var t in l) try { t.Rebuild(false); } catch { }
                }
                if (dead != null) foreach (var d in dead) { var l = Shown[d]; Shown.Remove(d); foreach (var t in l) try { t.Dispose(); } catch { } }
            }

            void Rebuild(bool force)
            {
                _next -= Time.unscaledDeltaTime;
                if (!force && _next > 0f) return;
                _next = _choosing ? 0.5f : 1.0f;
                var origin = ((Component)_v).transform.position;
                var s = SpecOf(_v);
                var st = StateOf(_v, origin);
                var model = SailLink.FireshipModel(_v, out float wind, out _, out float close);
                _a.Clear(); _b.Clear(); _c.Clear(); _d.Clear();
                if (_choosing)
                {
                    if (model != null && !float.IsNaN(wind))
                    {
                        foreach (var p in FireshipCalc.Isochrone(st, wind, close, model, s.FuseS)) _a.Add(new GeoPosition(ToU(p, origin)));
                        foreach (var p in FireshipCalc.Isochrone(st, wind, close, model, s.FuseS + s.BurnS)) _b.Add(new GeoPosition(ToU(p, origin)));
                    }
                    else
                    {   // compromise without Sail 0.5.11: circles at her present speed
                        float ms = Mathf.Max(0.5f, (float)st.Kn * 0.5144f);
                        new GeoPosition(origin).GridCircle(ms * s.FuseS * Constants.METER_TO_UNITY, _a, 64);
                        new GeoPosition(origin).GridCircle(ms * (s.FuseS + s.BurnS) * Constants.METER_TO_UNITY, _b, 96);
                    }
                }
                else if (Jobs.TryGetValue(_v, out var j))
                {
                    double el = GameTime.missionElapsedTime - j.Lit;
                    double tf = Math.Max(0, s.FuseS - el), tb = Math.Max(0, s.FuseS + s.BurnS - el);
                    P2 tgt; P2 vel = new P2(0, 0); bool ship = j.Target != null && !j.Target.IsDestroyed;
                    if (ship) { tgt = ToP(((Component)j.Target).transform.position, origin); vel = VelMs(j.Target); } else tgt = ToP(j.Point, origin);
                    if (model != null && !float.IsNaN(wind))
                    {
                        var g = new FsGuide { Side = j.Guide.Side };
                        var run = FireshipCalc.Run(st, tgt, vel, ship, wind, close, model, tf, tb, out P2 fa, out P2 ba, g, 3.0, ship, j.S.ContactM);
                        foreach (var p in run) _c.Add(new GeoPosition(ToU(p, origin)));
                        if (j.Phase == 0) new GeoPosition(ToU(fa, origin)).GridCircle(s.SpreadM * Constants.METER_TO_UNITY, _a, 48);
                        new GeoPosition(ToU(ba, origin)).GridCircle(s.BlastM * Constants.METER_TO_UNITY, _b, 64);
                    }
                    else { _c.Add(new GeoPosition(origin)); _c.Add(new GeoPosition(ToU(tgt, origin))); }
                    new GeoPosition(ToU(tgt, origin)).GridCircle(25f * Constants.METER_TO_UNITY, _d, 16);    // the aim
                }
                MarkDirty();
            }

            protected override void Render(MapRenderContext ctx)
            {
                if (!_rendered) { _rendered = true; Plugin.Log($"fireship map: first render ({_a.Count}/{_b.Count}/{_c.Count} points)"); }
                var pal = ctx.Palette;
                var yel = pal.Stroke(MapColor.DrawingPresetYellow, _thick * 1.3f, 1f);
                var red = pal.Stroke(MapColor.DrawingPresetRed, _thick * 1.3f, 1f);
                var run = pal.Stroke(MapColor.WaypointsLine, _thick, 1f);
                var aim = pal.Stroke(MapColor.DrawingPresetOrange, _thick, 1f);
                // the slots must be opened in the same order every time (the context checks it): four of them, always
                var s1 = ctx.Polyline(128); s1 = s1.GizmoLayer(_layer); s1 = s1.Stroke(in yel); s1 = s1.Visible(_a.Count > 1); if (_a.Count > 1) s1.Vertices(_a);
                var s2 = ctx.Polyline(128); s2 = s2.GizmoLayer(_layer); s2 = s2.Stroke(in red); s2 = s2.Visible(_b.Count > 1); if (_b.Count > 1) s2.Vertices(_b);
                var s3 = ctx.Polyline(128); s3 = s3.GizmoLayer(_layer); s3 = s3.Stroke(in run); s3 = s3.Visible(_c.Count > 1); if (_c.Count > 1) s3.Vertices(_c);
                var s4 = ctx.Polyline(128); s4 = s4.GizmoLayer(_layer); s4 = s4.Stroke(in aim); s4 = s4.Visible(_d.Count > 1); if (_d.Count > 1) s4.Vertices(_d);
            }

            public void Dispose()
            {
                try { _sources.Remove(this); } catch { }
                if (_inOverlay) { _inOverlay = false; try { _vm.Overlay.Remove(this); } catch { } }
            }
        }
    }
}
