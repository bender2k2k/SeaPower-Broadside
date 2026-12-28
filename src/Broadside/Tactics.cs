using System;
using System.Collections.Generic;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>A gun battery firing on one beam.</summary>
    internal class Battery
    {
        public WeaponSystemGun W; public int Side;    // +1 starboard, -1 port
        public float BaseReload;                      // the weapon's ReloadTime: a trained crew
        public int Loaded { get { try { return W._sharedLoadedAmmoCount; } catch { return 0; } } }
    }

    /// <summary>How a line of battle turns when its leader turns.</summary>
    internal enum LineMode { Formation, Succession, Together }

    /// <summary>A ship that fights with her broadside.</summary>
    internal partial class Ship
    {
        public Vessel V; public string Name;
        public readonly List<Battery> Bats = new List<Battery>();
        public ObjectBase Target;              // the enemy she is fighting
        public bool PlayerOrdered;             // the target came from a player's attack order
        public int Side;                       // battery she is fighting with
        public float Desired = float.NaN;      // heading she steers for (degrees), NaN when free
        public SetCourse MyCmd; float _lastCmd = -999f;
        public ObjectBase Suspended;           // the player took the helm while fighting this target
        public string Phase = "";
        public bool AvoidOn;                   // collision avoidance (off unless switched on from the menu)
        public bool ManualHelm;                // player: the captain keeps the helm in combat (fire only)
        public LineMode Turns = LineMode.Succession;   // when she leads a line: how the line turns
        public readonly List<Vector3> Track = new List<Vector3>();   // when she leads a line: her wake (oldest first)
        public float FollowWant = float.NaN;   // when she follows: the heading she steers for
        public bool SpeedByLine;               // when she follows: her speed is signalled by the leader (game's station speed blocked)
        float _speedSet = -1f; bool _speedOurs; double _nextSpeed; string _lastPhaseSaid = ""; int _lineTel = -9;
        static readonly AccessTools.FieldRef<WeaponSystem, double> _reloadStart = AccessTools.FieldRefAccess<WeaponSystem, double>("_reloadStartTime");
        float _reloadK = -1f;
        readonly Dictionary<ObjectBase, bool> _chainPref = new Dictionary<ObjectBase, bool>();
        readonly Dictionary<ObjectBase, bool> _grapePref = new Dictionary<ObjectBase, bool>();
        double _nextTrace, _nextAmmo;   // (also used by Line.cs)

        static float Wrap(float a) { a %= 360f; if (a > 180f) a -= 360f; if (a < -180f) a += 360f; return a; }
        static float Brg(Vector3 from, Vector3 to) => Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;
        bool IsPlayer => V._taskforce == Globals._playerTaskforce;

        /// <summary>null: not (yet) a broadside ship; plain = true: never will be (no guns on the beam).</summary>
        public static Ship TryCreate(Vessel v, out bool plain)
        {
            plain = false;
            var s = new Ship { V = v, Name = Names.Of(v) };
            try
            {
                foreach (var w in v._obp._gunWeapons)
                {
                    var arcs = w?._vwp?._firingArcs; if (arcs == null || arcs.Count == 0) continue;
                    Vector2 a = arcs[0]; float c = a.x <= a.y ? 0.5f * (a.x + a.y) : Wrap(0.5f * (a.x + a.y + 360f));
                    if (Mathf.Abs(c) >= 45f && Mathf.Abs(c) <= 135f) s.Bats.Add(new Battery { W = w, Side = c > 0f ? 1 : -1, BaseReload = w._vwp._magazineReloadTime });
                }
            }
            catch (Exception e) { Plugin.Log("batteries of " + s.Name + ": " + e.Message); }
            if (s.Bats.Count == 0)
            {
                // 0.5.4: a gunboat (a gun in the bow, none on the beam) is not a merchantman: the game points her at the target
                bool anyGun = false; try { anyGun = v._obp._gunWeapons != null && v._obp._gunWeapons.Count > 0; } catch { }
                if (anyGun) { if (GameTime.missionElapsedTime > 20.0) plain = true; return null; }
                // an unarmed sailing ship: a merchantman (runs, strikes); anything else unarmed is left alone
                bool sails = false; try { sails = SailLink.IsSailing(v); } catch { }
                if (!sails) { if (GameTime.missionElapsedTime > 20.0) plain = true; return null; }
                if (SailLink.IsGalley(v)) { plain = true; return null; }      // she fights with her ram and her marines
                s.Merchant = true; Plugin.Log($"merchant ship: {s.Name}"); return s;
            }
            if (!SailLink.IsSailing(v)) return null;      // Sail may not have taken her over yet: look again later
            Plugin.Log($"broadside ship: {s.Name}, {s.Bats.Count} batteries ({s.Bats.FindAll(b => b.Side > 0).Count} starboard, {s.Bats.FindAll(b => b.Side < 0).Count} port)");
            return s;
        }

        // ------------------------------------------------------------------ the enemy
        ObjectBase OrderedTarget()
        {
            try
            {
                foreach (var t in V._currentEngageTasks)
                    if (t != null && Enemy(t._targetObject) && !t._isAutoAttack) return t._targetObject;
                foreach (var b in Bats)
                    if (b.W._executingEngageTask && Enemy(b.W._targetObject)) return b.W._targetObject;
                foreach (var t in V._currentEngageTasks)
                    if (t != null && Enemy(t._targetObject)) return t._targetObject;
            }
            catch { }
            return null;
        }

        bool Enemy(ObjectBase o)
        {
            if (o == null || o.IsDestroyed || !(o is Vessel || o is Submarine)) return false;
            if (o is Submarine && o.isSubmerged()) return false;
            try { if (o.Compartments != null && o.Compartments._isSinking) return false; } catch { }
            try { return V._taskforce != null && o._taskforce != null && V._taskforce.RelationshipTo(o._taskforce) == RelationsState.Hostile; } catch { return false; }
        }

        double _nextCanvas; bool _cleared;
        /// <summary>With an enemy within range (player or AI, ordered or not), the studding sails come in: she fights
        /// under her fighting canvas. Out again when the enemy is half as far again.</summary>
        void CanvasWatch(double now)
        {
            if (now < _nextCanvas) return; _nextCanvas = now + 3.0;
            float lim = Plugin.ApproachRangeM.Value;
            var e = NearestEnemyShip();
            float d = e == null ? float.MaxValue : Dist(((Component)V).transform.position, ((Component)e).transform.position);
            bool want = Struck ? false : (_cleared ? d < 1.5f * lim : d < lim);
            if (want != _cleared) { _cleared = want; Plugin.Log($"{Name}: {(want ? "clear for action: studding sails in" : "out of range: studding sails allowed")} ({d:0} m)"); }
            SailLink.ClearForAction(V, _cleared);
        }

        ObjectBase NearestEnemy()
        {
            try
            {
                if (V._weaponStatus != ObjectBase.WeaponStatus.Free) return null;
                var fs = Fireship.ThreatTo(V, 1200f); if (fs != null && Enemy(fs)) return fs;        // 0.5.4: a lit fireship coming down on her first
                var known = V._taskforce?.PlottingTable?.LocalVehicles; if (known == null) return null;
                Vector3 p = ((Component)V).transform.position;
                ObjectBase best = null; float bestM = Plugin.AiSearchNm.Value * 1852f;
                foreach (var kv in known)
                {
                    var t = kv.Key; if (!Enemy(t)) continue;
                    float m = Dist(p, ((Component)t).transform.position);
                    if (m < bestM) { bestM = m; best = t; }
                }
                return best;
            }
            catch { return null; }
        }

        static float Dist(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude * Constants.UNITY_TO_METER;

        // ------------------------------------------------------------------ every half second
        public void Tick(double now)
        {
            if (V == null || V.IsDestroyed) return;
            bool sinking = false; try { sinking = V.Compartments != null && V.Compartments._isSinking; } catch { }
            if (sinking) { Release("sinking"); return; }
            if (Fireship.Lit(V)) { Target = null; return; }                       // 0.5.4: the helm is lashed, nobody fights her
            if (Fireship.Primed(V)) { Target = null; return; }                     // 0.5.5: a fireship does not fight - she waits for her order (AI: Fireship.AiTick)
            if (Merchant && IsLeader()) UpdateTrack();      // a convoy's leader: her wake is the line's
            if (Merchant) { CanvasWatch(now); if (!Struck) MerchantTick(now); return; }

            Reload();
            Watchdog(now);
            MagazineWatch(now);
            SurrenderWatch(now);
            CanvasWatch(now);
            if (Struck) return;
            if (SailLink.Anchored(V)) { Target = IsPlayer ? OrderedTarget() : NearestEnemy(); return; }
            if (!IsPlayer && SailLink.TowBusy(V)) { Target = NearestEnemy(); Desired = float.NaN; return; }   // towing or going to tow: Sailing steers   // at anchor: Sailing holds her (and her spring); Broadside does not steer
            if (Boarding.Busy(V)) { if (Phase != "boarding") { Release("boarding (Boarding Parties steers)"); Phase = "boarding"; } return; }
            if (Phase == "boarding") Phase = "";
            if (IsPlayer) LoadPlayerRounds();
            NoGameAlignment();
            if (IsLeader()) { UpdateTrack(); LeadSpeed(now); }

            // in a line of battle: the leader manoeuvres, the others follow her (Line.cs)
            if (IsFollower())
            {
                if (Phase != "in line") Plugin.Log($"{Name}: in the line, following {Names.Of(V.Formation?.LeaderStation?.UnitObject)}");
                Phase = "in line"; Desired = float.NaN;
                try { if (MyCmd != null && ReferenceEquals(V.CourseCommand.Value, MyCmd)) V.CourseCommand.Value = null; } catch { }
                MyCmd = null; _lastCmd = -999f;
                FollowLine(now);
                var ft = OrderedTarget() ?? (IsPlayer ? null : NearestEnemy());
                Target = ft;
                if (!IsPlayer && ft != null && now >= _nextAmmo) { _nextAmmo = now + 2.0; ChooseAmmo(); }
                return;
            }
            if (SpeedByLine) { SpeedByLine = false; FollowWant = float.NaN; _lineTel = -9; _sAlong = -1f; SailLink.LineHold(V, false); }

            // who to fight
            var ordered = OrderedTarget();
            ObjectBase tgt = null; bool byPlayer = false;
            if (IsPlayer)
            {
                if (ordered != null && ordered != Target) { tgt = ordered; byPlayer = true; Suspended = null; }
                else if (Target != null && PlayerOrdered && Enemy(Target)) { tgt = Target; byPlayer = true; }   // the order stands after a broadside
                else if (ordered != null) { tgt = ordered; byPlayer = true; }
            }
            else
            {
                tgt = ordered;
                if (tgt == null)
                {
                    var near = NearestEnemy();
                    // keep the enemy she is fighting unless another is much closer
                    if (Target != null && Enemy(Target) && near != null && near != Target)
                    {
                        Vector3 p0 = ((Component)V).transform.position;
                        if (Dist(p0, ((Component)near).transform.position) > 0.7f * Dist(p0, ((Component)Target).transform.position)) near = Target;
                    }
                    tgt = near;
                }
            }
            if (tgt == null) { Release(Target != null ? "no enemy" : null); Speed(now, 0f, false); return; }
            if (tgt != Target)
            {
                Target = tgt; PlayerOrdered = byPlayer; Side = 0; _playerSpeed = false; _telSet = -9;
                Plugin.Log($"{Name}: engaging {Names.Of(tgt)}{(byPlayer ? " (player's order)" : "")}");
                if (IsPlayer && !ManualHelm && !_helmHint)
                {
                    _helmHint = true;
                    Ui.Alert(V, $"{Name}: the broadside tactics take the helm against {Names.Of(tgt)}: a course of yours hands it back, a telegraph order keeps your speed. Menu: Helm in action.");
                }
            }

            // the player keeps the helm when she wants it
            if (IsPlayer && ManualHelm) { Desired = float.NaN; if (MyCmd != null) { try { if (ReferenceEquals(V.CourseCommand.Value, MyCmd)) V.CourseCommand.Value = null; } catch { } MyCmd = null; } Phase = "captain's helm"; return; }
            if (IsPlayer)
            {
                bool direct = false; try { direct = V._playerCommandOverride; } catch { }
                if (Suspended == Target) { Desired = float.NaN; return; }
                if (direct) { Suspend("direct control"); return; }
                try
                {
                    var cur = V.CourseCommand.Value;
                    if (MyCmd != null && cur != null && !ReferenceEquals(cur, MyCmd)) { Suspend("new course ordered"); return; }
                }
                catch { }
            }

            Steer(now);
            if (!IsPlayer && now >= _nextAmmo) { _nextAmmo = now + 2.0; ChooseAmmo(); }
        }

        bool IsFollower()
        {
            try
            {
                var f = V.Formation; if (f == null || !V.FollowingFormation) return false;
                var lead = f.LeaderStation?.UnitObject;
                return lead != null && lead != V && !lead.IsDestroyed;
            }
            catch { return false; }
        }

        bool InFormation() { try { return V.Formation != null; } catch { return false; } }
        public bool IsLeader() { try { var f = V.Formation; return f != null && f.LeaderStation?.UnitObject == V; } catch { return false; } }

        /// <summary>The time to reload a broadside: the crew's training, then the damage she has taken.</summary>
        void Reload()
        {
            float k = 1f;
            try
            {
                switch (V._crew.OverallSkill)
                {
                    case ObjectBase.CrewSkill.Green: k = 1.8f; break;
                    case ObjectBase.CrewSkill.Seasoned: k = 0.85f; break;
                    case ObjectBase.CrewSkill.Veterans: k = 0.75f; break;
                    case ObjectBase.CrewSkill.Ultra: k = 0.6f; break;
                }
            }
            catch { }
            float harm = 0f; try { var c = V.Compartments; if (c != null) harm = Mathf.Clamp01(1f - c.IntegrityPercentage / 100f); } catch { }
            k *= 1f + 0.8f * harm;
            // the gun crews: a 74 manned one broadside fully; past a fifth of her men down the guns are served more slowly
            float hands = SailLink.Hands(V);
            k /= Mathf.Clamp(hands / 0.8f, 0.3f, 1f);
            if (Mathf.Abs(k - _reloadK) < 0.02f) return;
            bool say = _reloadK < 0f || Mathf.Abs(k - _reloadK) > 0.1f || Mathf.Floor(k * 10f) != Mathf.Floor(_reloadK * 10f);
            _reloadK = k;
            foreach (var b in Bats) try { b.W._vwp._magazineReloadTime = b.BaseReload * k; } catch { }
            if (say) Plugin.Log($"{Name}: a broadside reloads in {(Bats.Count > 0 ? Bats[0].BaseReload * k : 0f):0} s");
        }

        /// <summary>
        /// The game's own "align the ship to bring the weapon to bear" (ordering an attack out of the arcs) would take her
        /// out of the line and put the rudder over past the sailing helm: here the broadside tactics do that work.
        /// </summary>
        void NoGameAlignment()
        {
            try
            {
                if (V._alignmentTasks.Count == 0 && V._prepAlignment == null) return;
                V._alignmentTasks.Clear(); V._prepAlignment = null;
                if (!_alignSaid) { _alignSaid = true; Plugin.Log($"{Name}: the game's weapon alignment set aside (broadside tactics steer)"); }
            }
            catch { }
        }
        bool _alignSaid;

        /// <summary>A battery left empty and not reloading (seen in the second test): start the reload; a reload overdue: finish it.</summary>
        void Watchdog(double now)
        {
            foreach (var b in Bats)
            {
                try
                {
                    var w = b.W; var mag = w._vwp._associatedMagazine; if (mag == null) continue;
                    if (w._sharedLoadedAmmoCount <= 0 && !w._isReloading && mag.getTotalAmmunitionCount() > 0)
                    {
                        w.StartReload();
                        Plugin.Log($"{Name}: {(b.Side > 0 ? "starboard" : "port")} battery empty and idle - reload started (state {w._engageState}, inoperable {w.Inoperable.Value})");
                    }
                    else if (w._isReloading && now - _reloadStart(w) > w._vwp._magazineReloadTime + 3.0)
                    {
                        w.FinishReload();
                        Plugin.Log($"{Name}: {(b.Side > 0 ? "starboard" : "port")} battery reload overdue ({now - _reloadStart(w):0} s) - finished (state {w._engageState}, inoperable {w.Inoperable.Value}, loaded {w._sharedLoadedAmmoCount})");
                    }
                }
                catch (Exception e) { Plugin.Log("watchdog: " + e.Message); }
            }
        }

        /// <summary>
        /// Speed: a ship leading a line keeps some canvas in hand (85 %) so that her followers can keep station; a single
        /// ship fighting abeam shortens sail when she is too close and makes all sail when she is too far.
        /// </summary>
        bool _playerSpeed, _helmHint; int _telSet = -9;
        /// <summary>The player's own telegraph order while the tactics fight his ship: from then on the speed is his.</summary>
        void WatchPlayerSpeed()
        {
            if (!IsPlayer || _playerSpeed) return;
            bool telegraphOrder = false; int tel = -9;
            try { telegraphOrder = V.SpeedCommand.Value.Kind == SpeedKind.Telegraph; tel = V.getTelegraph(); } catch { }
            bool his = (_speedOurs && telegraphOrder) || (!_speedOurs && _telSet != -9 && tel != _telSet);
            if (!his) return;
            _playerSpeed = true; _speedOurs = false; _speedSet = -1f;
            Plugin.Log($"{Name}: speed left to the captain (telegraph {tel}) while fighting {Names.Of(Target)}");
            Ui.Alert(V, $"{Name}: the tactics keep the helm, the speed is yours (telegraph {tel})");
        }
        void SetTel(int t) { try { V.setTelegraph(t); _telSet = t; } catch { } }

        void Speed(double now, float d, bool fighting)
        {
            if (IsPlayer && _playerSpeed) return;
            if (now < _nextSpeed) return;
            _nextSpeed = now + 3.0;
            bool telegraphOrder = true;
            try { telegraphOrder = V.SpeedCommand.Value.Kind == SpeedKind.Telegraph; } catch { }
            if (_speedOurs && telegraphOrder) { _speedOurs = false; _speedSet = -1f; }       // someone gave a telegraph order since
            // a line keeps the speed its leader signals (telegraph): no trimming of her speed here
            if (!fighting || InFormation() || !Phase.StartsWith("broadside")) { if (_speedOurs) GiveBack(); return; }
            float cap = SailLink.CapKn(V); if (cap <= 0.5f) return;
            float R = Plugin.BattleRangeM.Value;
            float k = d < 0.6f * R ? 0.5f : d < 0.9f * R ? 0.75f : d > 1.4f * R ? 1f : 0.85f;
            if (k >= 0.99f) { if (_speedOurs) GiveBack(); return; }
            float kn = Mathf.Max(2f, k * cap);
            if (_speedOurs && Mathf.Abs(kn - _speedSet) < 0.3f) return;
            _speedSet = kn; _speedOurs = true;
            try { V.SetSpeedCommand<ConstantSpeed>(new ConstantSpeed(kn, V)); } catch (Exception e) { Plugin.Log("speed: " + e.Message); }
        }

        void GiveBack()
        {
            _speedSet = -1f; _speedOurs = false;
            SetTel(Phase == "closing" || Phase.StartsWith("making") || Phase.StartsWith("raking") ? 5 : 4);
        }

        /// <summary>Never ask for a heading she cannot sail: inside the wind's dead arc, hold her close-hauled on the side nearer to it.</summary>
        float Sailable(float crs) => Sailable(crs, float.NaN);

        /// <summary>A course into the wind becomes close-hauled on the board she is on now (no tack for an order she cannot sail).</summary>
        float Sailable(float crs, float relNow)
        {
            float wf = SailLink.WindFrom(V); if (float.IsNaN(wf)) return crs;
            float ch = SailLink.CloseHauled(V);
            float rel = Wrap(crs - wf);
            if (Mathf.Abs(rel) >= ch) return crs;
            if (float.IsNaN(relNow)) relNow = Wrap(((Component)V).transform.eulerAngles.y - wf);
            return wf + (relNow >= 0f ? ch : -ch);
        }

        /// <summary>Tells the player what his ship is doing when it changes (not every adjustment).</summary>
        void Say()
        {
            if (!IsPlayer || Target == null) return;
            string key = Phase.StartsWith("broadside") ? "broadside" : Phase.StartsWith("raking") ? "raking" : Phase.StartsWith("making") ? "making" : Phase;
            if (key == _lastPhaseSaid) return;
            _lastPhaseSaid = key;
            Ui.Alert(V, $"{Name}: {Phase} {Names.Of(Target)}");
        }

        public string Status() => Target == null ? "Broadside: no enemy" : $"Broadside: {Phase} {Names.Of(Target)}";

        void Suspend(string why)
        {
            Suspended = Target; Desired = float.NaN; MyCmd = null; _lastCmd = -999f;
            Plugin.Log($"{Name}: helm left to the player ({why}) while fighting {Names.Of(Target)}");
        }

        public void Release(string why)
        {
            if (why != null && Target != null) Plugin.Log($"{Name}: stops fighting {Names.Of(Target)} ({why})");
            Target = null; PlayerOrdered = false; Desired = float.NaN; Suspended = null; Phase = "";
            try { if (MyCmd != null && ReferenceEquals(V.CourseCommand.Value, MyCmd)) V.CourseCommand.Value = null; } catch { }
            MyCmd = null; _lastCmd = -999f;
        }

        void Steer(double now)
        {
            var tr = ((Component)V).transform;
            Vector3 p = tr.position, q = ((Component)Target).transform.position;
            float d = Dist(p, q);
            float heading = tr.eulerAngles.y;
            float R = Plugin.BattleRangeM.Value;
            Vector3 tf = ((Component)Target).transform.forward; tf.y = 0f; if (tf.sqrMagnitude < 1e-8f) tf = Vector3.forward; tf.Normalize();
            Vector3 trt = new Vector3(tf.z, 0f, -tf.x);                 // the target's starboard hand
            float crs;
            bool far = d > Plugin.ApproachRangeM.Value * (_closing ? 1.0f : 1.15f);   // hysteresis: no flicker between closing and broadside
            _closing = far;
            if (far)
            {
                // come up alongside: aim at a point on our side of her, a battle range off her beam, where she will be
                Vector3 vt = Vector3.zero; try { vt = Target.UnityVelocityVector; vt.y = 0f; } catch { }
                float sp = Mathf.Max(V._velocityInKnots, 4f) * 0.514444f * Constants.METER_TO_UNITY;
                float t = Mathf.Min(600f, d * Constants.METER_TO_UNITY / sp);
                int onSide = Vector3.Dot(p - q, trt) >= 0f ? 1 : -1;
                Vector3 aim = q + vt * t + trt * (onSide * R * Constants.METER_TO_UNITY);
                crs = Brg(p, aim);
                Phase = "closing";
                Side = 0;
            }
            else if (RakeChance(p, q, tf, d, out Vector3 end, out bool stern))
            {
                // get on her fore-and-aft line, then cross it with her abeam: the broadside sweeps her from end to end
                Vector3 rel = p - q; rel.y = 0f;
                float offAxis = Vector3.Angle(stern ? -tf : tf, rel);
                float brg = Brg(p, q);
                if (offAxis < 25f && d < 500f)
                {
                    float rb = Wrap(brg - heading);
                    if (Side == 0 || Mathf.Abs(rb) > 30f) Side = rb >= 0f ? 1 : -1;
                    crs = brg - Side * 90f;
                    Phase = $"raking her {(stern ? "stern" : "bow")}, {(Side > 0 ? "starboard" : "port")} battery";
                }
                else { crs = Brg(p, end); Phase = $"making for her {(stern ? "stern" : "bow")}"; }
            }
            else
            {
                float brg = Brg(p, q);
                float rb = Wrap(brg - heading);                       // where she bears from our bow, + starboard
                int on = rb >= 0f ? 1 : -1;
                if (Side == 0) Side = Best(on, brg);
                else if (on != Side && Mathf.Abs(rb) > 30f && Mathf.Abs(rb) < 150f)
                {
                    // she has crossed to our other beam: change battery when it is plain (some seconds) and no tack is needed
                    if (_flipSince < 0) _flipSince = now;
                    else if (now - _flipSince > 12.0 && !NeedsTack(brg - on * 90f, heading)) { Side = on; _flipSince = -1; }
                }
                else _flipSince = -1;
                // keep her abeam on the battery's side, turning in to close the range or away to open it
                float corr = Mathf.Clamp((d - R) / R * 30f, -40f, 35f);
                if (d < 0.4f * R) corr = d < 150f ? -20f : -50f;      // 0.5.7: side by side she edges away with her guns still bearing
                crs = brg - Side * (90f - corr);
                Phase = $"broadside {(Side > 0 ? "starboard" : "port")}";
            }
            crs = Sailable(crs);
            crs = (crs % 360f + 360f) % 360f;
            Desired = crs;
            Say();
            if (Mathf.Abs(Wrap(crs - _lastCmd)) > 2f || MyCmd == null || !ReferenceEquals(V.CourseCommand.Value, MyCmd))
            {
                _lastCmd = crs;
                try { var cmd = new SetCourse(crs); MyCmd = cmd; V.CourseCommand.Value = cmd; } catch (Exception e) { Plugin.Log("SetCourse: " + e.Message); }
            }
            WatchPlayerSpeed();
            if (!_speedOurs && !_playerSpeed && !InFormation()) try { int want = Phase == "closing" || Phase.StartsWith("making") || Phase.StartsWith("raking") ? 5 : 4; if (V.getTelegraph() < want) SetTel(want); else if (_telSet == -9) _telSet = V.getTelegraph(); } catch { }
            Speed(now, d, true);
            try { string txt = $"Broadside: {Phase} {Names.Of(Target)}"; if (V.CurrentOrderText.Value != txt) V.CurrentOrderText.Value = txt; } catch { }
            if (Plugin.Verbose.Value && now >= _nextTrace)
            {
                _nextTrace = now + 10.0;
                string bats = string.Join(" ", Bats.ConvertAll(b => $"{(b.Side > 0 ? "S" : "P")}{b.Loaded}{(b.W._isReloading ? $"r{b.W._remainingReloadTime:0}" : "")}{(b.W.Inoperable.Value ? "X" : "")}:{b.W._engageState}"));
                Plugin.Log($"{Name}: {Phase} {Names.Of(Target)} at {d:0} m, heading {heading:0} -> {crs:0}, {V._velocityInKnots:0.0} kn, state {V.StateMachine?.CurrentStateName}, batteries {bats}");
            }
        }

        /// <summary>
        /// A chance to rake her: she is in stays or wearing (her bow or stern swinging towards us), slow, or we are
        /// already near her fore-and-aft line. Not for a ship in a line of battle (she keeps her station).
        /// </summary>
        bool RakeChance(Vector3 p, Vector3 q, Vector3 tf, float d, out Vector3 end, out bool stern)
        {
            end = q; stern = true;
            if (InFormation() || d > 900f) return false;
            Vector3 rel = p - q; rel.y = 0f;
            float aft = Vector3.Angle(-tf, rel), fore = Vector3.Angle(tf, rel);
            stern = aft <= fore;
            float off = Mathf.Min(aft, fore);
            string man = SailLink.Manoeuvre(Target);
            bool helpless = man != "None" || Target._velocityInKnots < 0.6f * Mathf.Max(V._velocityInKnots, 1f);
            if (!helpless && off > 40f) return false;
            if (off > 75f) return false;                 // she is beam-on to us: fight her abeam
            Vector3 vt = Vector3.zero; try { vt = Target.UnityVelocityVector; vt.y = 0f; } catch { }
            float lead = Mathf.Min(120f, d / Mathf.Max(1f, V._velocityInKnots * 0.514444f));
            end = q + vt * lead + (stern ? -tf : tf) * (150f * Constants.METER_TO_UNITY);
            return true;
        }

        /// <summary>The battery to fight with: the one on her side, unless it is empty and the other is loaded.</summary>
        int Best(int on, float brg)
        {
            int l = 0, o = 0;
            foreach (var b in Bats) { if (b.Side == on) l += b.Loaded; else o += b.Loaded; }
            if (!(l == 0 && o > 0)) return on;
            // the loaded battery is on the other side: turn to bring it to bear only if that does not mean going about
            float heading = ((Component)V).transform.eulerAngles.y;
            return NeedsTack(brg + on * 90f, heading) ? on : -on;
        }

        bool _closing = true; double _flipSince = -1;

        /// <summary>True when turning from the heading to the course would take her bow through the wind.</summary>
        bool NeedsTack(float crs, float heading)
        {
            float wf = SailLink.WindFrom(V); if (float.IsNaN(wf)) return false;
            float relNow = Wrap(heading - wf), relNew = Wrap(Sailable(crs, relNow) - wf);
            if (Mathf.Sign(relNow) == Mathf.Sign(relNew) || Mathf.Abs(relNow) > 170f) return false;
            float shortTurn = Wrap(Sailable(crs, relNow) - heading);
            return Mathf.Sign(shortTurn) == -Mathf.Sign(relNow);
        }

        // ------------------------------------------------------------------ the player's round (weapons list, Weapons.cs)
        readonly Dictionary<string, string> _playerRound = new Dictionary<string, string>();

        public void PlayerRound(string cal, string file) { _playerRound[cal] = file; LoadPlayerRounds(); }

        /// <summary>Batteries in action fire the round the player chose for their calibre.</summary>
        void LoadPlayerRounds()
        {
            if (_playerRound.Count == 0) return;
            foreach (var b in Bats)
            {
                try
                {
                    var w = b.W; var mag = w._vwp._associatedMagazine; if (mag == null) continue;
                    foreach (var a in mag._ammunitionList)
                    {
                        string n = a?._ap?._ammunitionFileName; if (n == null) continue;
                        if (!Weapons.Parse(n, out _, out string cal) || !_playerRound.TryGetValue(cal, out string want) || n != want) continue;
                        if (mag.getAmmunitionCount(n) <= 0) break;
                        if (w._ammoForEngage != null && w._ammoForEngage != a) { w.SwapEngageRound(a); Plugin.Log($"{Name}: {(b.Side > 0 ? "starboard" : "port")} {cal} battery loads {n}"); }
                        break;
                    }
                }
                catch (Exception e) { Plugin.Log("round: " + e.Message); }
            }
        }

        // ------------------------------------------------------------------ rounds (AI only: the player chooses)
        void ChooseAmmo()
        {
            if (Target == null) return;
            float d = Dist(((Component)V).transform.position, ((Component)Target).transform.position);
            bool underSail = SailLink.UnderSail(Target);
            if (!_chainPref.TryGetValue(Target, out bool chain)) { chain = UnityEngine.Random.value < Plugin.ChainChance.Value; _chainPref[Target] = chain; }
            if (!_grapePref.TryGetValue(Target, out bool grape)) { grape = UnityEngine.Random.value < Plugin.GrapeChance.Value; _grapePref[Target] = grape; }
            string want = grape && d < Plugin.GrapeShotM.Value ? "grape" : d < Plugin.DoubleShotM.Value ? "double" : (chain && underSail && d < Plugin.ChainShotM.Value) ? "chain" : "ball";
            foreach (var b in Bats)
            {
                try
                {
                    var w = b.W; var mag = w._vwp._associatedMagazine; if (mag == null) continue;
                    Ammunition pick = null, ball = null;
                    foreach (var a in mag._ammunitionList)
                    {
                        string n = a?._ap?._ammunitionFileName ?? ""; if (mag.getAmmunitionCount(n) <= 0) continue;
                        if (n.Contains("_ball")) ball = a;
                        if (n.Contains("_" + want)) pick = a;
                    }
                    pick ??= ball;
                    if (pick != null && pick != w._ammoForEngage) { w.SwapEngageRound(pick); Plugin.Log($"{Name}: {(b.Side > 0 ? "starboard" : "port")} battery loads {pick._ap._ammunitionFileName} ({d:0} m)"); }
                }
                catch (Exception e) { Plugin.Log("ammo: " + e.Message); }
            }
        }
    }

    internal static class Names
    {
        public static string Of(ObjectBase o) { try { var b = Fireship.BaseName(o); if (b != null) return b; var n = o.Name.Value; return string.IsNullOrEmpty(n) ? o.getUIDAndName() : n; } catch { return "?"; } }
    }

    internal class Runner : MonoBehaviour
    {
        internal static readonly Dictionary<ObjectBase, Ship> Ships = new Dictionary<ObjectBase, Ship>();
        static readonly HashSet<ObjectBase> Plain = new HashSet<ObjectBase>();
        object _mission; float _scan; double _next;

        void LateUpdate()
        {
            try { KeyWatch.Tick(); } catch { }
            Colours.Tick();
            try { Fireship.Tick(); } catch (Exception e) { Plugin.Log("fireships: " + e.Message); }
            try
            {
                var om = Singleton<ObjectsManager>.Instance;
                if (om == null || om._listOfAllUnits == null || om._listOfAllUnits.Count == 0) { if (Ships.Count > 0) { Ships.Clear(); Plain.Clear(); } return; }
                object key = Globals._playerTaskforce;
                if (!ReferenceEquals(key, _mission)) { _mission = key; Ships.Clear(); Plain.Clear(); Rake.Clear(); Weapons.Clear(); Ui.InstallOnce(Plugin.H); }
                _scan -= Time.unscaledDeltaTime;
                if (_scan <= 0f) { _scan = 3f; Scan(om); }
                if (Ships.Count > 0) NoModernTowns();
                LandReport(om);
                Survey();
                double now = GameTime.missionElapsedTime;
                if (GameTime.IsPaused() || now < _next) return;
                _next = now + 0.5;
                List<ObjectBase> dead = null;
                foreach (var kv in Ships)
                {
                    if (kv.Value.V == null || kv.Value.V.IsDestroyed) { (dead ??= new List<ObjectBase>()).Add(kv.Key); continue; }
                    try { kv.Value.Tick(now); } catch (Exception e) { Plugin.Log("tick " + kv.Value.Name + ": " + e); }
                }
                if (dead != null) foreach (var d in dead) Ships.Remove(d);
            }
            catch (Exception e) { Plugin.Log("runner: " + e); }
        }

        void Scan(ObjectsManager om)
        {
            try { PrizeCourt.Scan(om); } catch (Exception e) { Plugin.Log("prize court scan: " + e.Message); }
            foreach (var u in om._listOfAllUnits)
            {
                if (!(u is Vessel v) || v.IsDestroyed || Ships.ContainsKey(u) || Plain.Contains(u)) continue;
                var s = Ship.TryCreate(v, out bool plain);
                if (s != null) Ships[u] = s; else if (plain) Plain.Add(u);
            }
        }

        public static bool IsBroadside(ObjectBase o) => o != null && Ships.ContainsKey(o);

        /// <summary>
        /// The game grows modern towns (blocks of flats, towers) from its terrain data wherever there is a city today: in a
        /// mission fought under sail they are taken away (option NoModernTowns), as the player could do by switching
        /// city autogen off in the options. Only for this mission; the next one reads the options again.
        /// </summary>
        /// <summary>Once per mission, 15 s in: where every land unit stands (diagnostics for the coastal works).</summary>
        static object _landFor;
        static void LandReport(ObjectsManager om)
        {
            try
            {
                if (ReferenceEquals(_landFor, Globals._playerTaskforce) || GameTime.missionElapsedTime < 15.0) return;
                _landFor = Globals._playerTaskforce;
                foreach (var u in om._listOfAllUnits)
                {
                    if (!(u is LandUnit lu)) continue;
                    var t = ((Component)u).transform; float terr = float.NaN;
                    try { terr = TerrainUtils.GetHeightAt(u.getGeoPosition()); } catch { }
                    Bounds b = default; int n = 0, on = 0;
                    try
                    {
                        var root = lu.LandUnitParams?._objectResourcesRoot;
                        if (root != null) foreach (var r in root.GetComponentsInChildren<Renderer>(true)) { if (n++ == 0) b = r.bounds; else b.Encapsulate(r.bounds); if (r.enabled && r.gameObject.activeInHierarchy) on++; }
                    }
                    catch { }
                    Plugin.Log($"land unit {Names.Of(u)} ({u._obp?._objectIniName}): y {t.position.y * 67.2f:0.0} m, terrain {terr * 67.2f:0.0} m, renderers {on}/{n}, bounds y {b.min.y * 67.2f:0.0}..{b.max.y * 67.2f:0.0} m, size {b.size.x * 67.2f:0}x{b.size.z * 67.2f:0} m, destroyed {u.IsDestroyed}");
                    // 27/11 (coast editing): the terrain the game actually uses around her, 9 x 9 points 15" apart, metres
                    try
                    {
                        var g = u.getGeoPosition(); var sb = new System.Text.StringBuilder();
                        sb.Append($"  terrain around {Names.Of(u)} at {g.Latitude:0.00000},{g.Longitude:0.00000} (rows north to south, 15\" steps):");
                        for (int i = -4; i <= 4; i++)
                        {
                            sb.Append("\n   ").Append((g.Latitude - i / 240.0).ToString("0.0000")).Append(" ");
                            for (int j = -4; j <= 4; j++)
                                sb.Append((TerrainUtils.GetHeightAt(new GeoPosition(g.Latitude - i / 240.0, g.Longitude + j / 240.0)) * 67.2f).ToString("0").PadLeft(5));
                        }
                        Plugin.Log(sb.ToString());
                    }
                    catch (Exception e) { Plugin.Log("terrain probe: " + e.Message); }
                }
            }
            catch (Exception e) { Plugin.Log("land report: " + e.Message); _landFor = Globals._playerTaskforce; }
        }

        /// <summary>27/11: the terrain heights the game really uses over an area (config [Debug] TerrainSurvey), for redrawing coasts.</summary>
        static object _surveyFor, _surveyKey; static float _surveyT0, _surveyNext; static readonly HashSet<string> _surveyDone = new HashSet<string>();
        static void Survey()
        {
            try
            {
                string spec = Plugin.TerrainSurvey.Value;
                if (string.IsNullOrWhiteSpace(spec) || ReferenceEquals(_surveyFor, Globals._playerTaskforce)) return;
                // wait for the terrain to load: 20 s of real time after the mission was met, then every 5 s, up to 2 minutes
                if (!ReferenceEquals(_surveyKey, Globals._playerTaskforce)) { _surveyKey = Globals._playerTaskforce; _surveyT0 = Time.realtimeSinceStartup; _surveyNext = 20f; _surveyDone.Clear(); }
                float el = Time.realtimeSinceStartup - _surveyT0;
                if (el < _surveyNext) return;
                _surveyNext = el + 5f;
                if (el > 120f) { _surveyFor = Globals._playerTaskforce; Plugin.Log("terrain survey: gave up after 2 minutes (" + _surveyDone.Count + " areas written)"); return; }
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                int todo = 0, loaded = 0;
                foreach (var part in spec.Split(';'))
                {
                    var f = part.Split(','); if (f.Length < 4) continue;
                    if (_surveyDone.Contains(part)) continue;
                    todo++;
                    double lat = double.Parse(f[0], inv), lon = double.Parse(f[1], inv), half = double.Parse(f[2], inv), step = double.Parse(f[3], inv) / 3600.0;
                    double dLat = half / 60.0, dLon = half / 60.0 / Math.Cos(lat * Math.PI / 180.0);
                    // 27/11 sera: only areas near this mission's units (the terrain query answers with wrong heights far away)
                    bool near = false;
                    try
                    {
                        foreach (var u in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                        {
                            if (u == null) continue; var g = u.getGeoPosition();
                            double dn = (g.Latitude - lat) * 60.0, de = (g.Longitude - lon) * 60.0 * Math.Cos(lat * Math.PI / 180.0);
                            if (Math.Sqrt(dn * dn + de * de) <= half + 40.0) { near = true; break; }
                        }
                    }
                    catch { }
                    if (!near) continue;
                    // only areas whose terrain is loaded (the four corners and the centre answer)
                    bool ok = true;
                    foreach (var (a1, o1) in new[] { (lat, lon), (lat + dLat, lon - dLon), (lat + dLat, lon + dLon), (lat - dLat, lon - dLon), (lat - dLat, lon + dLon) })
                        if (Math.Abs(TerrainUtils.GetHeightAt(new GeoPosition(a1, o1)) * 67.2f) > 50000f) { ok = false; break; }
                    if (!ok) continue;
                    loaded++;
                    int nr = (int)Math.Round(2 * dLat / step), nc = (int)Math.Round(2 * dLon / step);
                    var sb = new System.Text.StringBuilder();
                    sb.Append("# lat0,lon0 (north-west corner),step deg,rows,cols\n").Append(string.Format(inv, "{0:0.000000},{1:0.000000},{2:0.0000000},{3},{4}\n", lat + dLat, lon - dLon, step, nr + 1, nc + 1));
                    for (int i = 0; i <= nr; i++)
                    {
                        for (int j = 0; j <= nc; j++)
                        {
                            float h = TerrainUtils.GetHeightAt(new GeoPosition(lat + dLat - i * step, lon - dLon + j * step)) * 67.2f;
                            if (j > 0) sb.Append(',');
                            sb.Append(h.ToString("0.0", inv));
                        }
                        sb.Append('\n');
                    }
                    string path = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, string.Format(inv, "terrain_{0:0.0000}_{1:0.0000}.csv", lat, lon));
                    System.IO.File.WriteAllText(path, sb.ToString());
                    Plugin.Log($"terrain survey: {nr + 1}x{nc + 1} points -> {path}");
                    _surveyDone.Add(part);
                }
                if (todo == 0) _surveyFor = Globals._playerTaskforce;
            }
            catch (Exception e) { Plugin.Log("terrain survey: " + e.Message); _surveyFor = Globals._playerTaskforce; }
        }

        static object _townsFor;
        static void NoModernTowns()
        {
            try
            {
                if (!Plugin.NoModernTowns.Value || ReferenceEquals(_townsFor, Globals._playerTaskforce)) return;
                var am = Singleton<AutogenManager>.Instance; if (am == null) return;
                var city = am.GetComponent<AutogenCity>(); if (city == null) return;
                _townsFor = Globals._playerTaskforce;
                if (!city.IsDisabled) { city.IsDisabled = true; Plugin.Log("age of sail: modern towns (city autogen) hidden for this mission"); }
            }
            catch (Exception e) { Plugin.Log("towns: " + e.Message); _townsFor = Globals._playerTaskforce; }
        }
    }
}
