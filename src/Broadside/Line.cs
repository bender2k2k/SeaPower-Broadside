using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Line of battle on the game's formations. The leader signals the speed: her telegraph is repeated by every ship
    /// of the line (a ship astern of her station sets one notch more, one ahead one less); the game's station-keeping
    /// speed is set aside. How the line turns is the leader's choice (her menu):
    ///  - Succession: every ship follows the leader's wake and turns where she turned (line ahead stays line ahead);
    ///  - Together: every ship turns at once to the leader's heading (the line becomes a line of bearing);
    ///  - Formation: the game's station keeping (each ship makes for her station astern of the leader, cutting corners).
    /// Steering always goes through the sailing helm (Sail).
    /// </summary>
    internal partial class Ship
    {
        const float LookaheadM = 90f, TrackStepM = 10f, TrackMaxM = 4000f, SlackM = 50f;
        float _slot = -1f; Vessel _slotLead;
        readonly Dictionary<Ship, (float err, double at)> _lags = new Dictionary<Ship, (float, double)>();
        int _leadTel = -9; double _nextLeadSpeed;

        public void ReportLag(Ship f, float err, double now) => _lags[f] = (err, now);

        /// <summary>
        /// An AI leader keeps a reserve of canvas for her line: she sails at the "8 knots" notch and shortens sail when a
        /// ship astern has dropped out of her station, so that the line closes up (the van waited for the rear).
        /// </summary>
        void LeadSpeed(double now)
        {
            if (IsPlayer || now < _nextLeadSpeed) return;
            _nextLeadSpeed = now + 5.0;
            float lag = 0f; bool any = false;
            foreach (var kv in _lags) if (now - kv.Value.at < 10.0) { any = true; lag = Mathf.Max(lag, kv.Value.err); }
            if (!any) return;
            int t = lag > 3f * SlackM ? 3 : (lag < 1.2f * SlackM ? 4 : (_leadTel > 0 ? _leadTel : 4));
            int cur = 4; try { cur = V.getTelegraph(); } catch { }
            if (t == cur) { _leadTel = t; return; }
            _leadTel = t;
            Patches.OwnSpeed = true;
            try { V.setTelegraph(t); Plugin.Log($"{Name}: leading the line at telegraph {t} (the rear is {lag:0} m out of station)"); }
            catch (Exception e) { Plugin.Log("lead speed: " + e.Message); }
            finally { Patches.OwnSpeed = false; }
        }

        void UpdateTrack()
        {
            Vector3 p = ((Component)V).transform.position; p.y = 0f;
            float step = TrackStepM * Constants.METER_TO_UNITY;
            if (Track.Count == 0)
            {
                // at the start the line already lies astern of her: a straight wake, so that her followers are on it from the first second
                Vector3 f = ((Component)V).transform.forward; f.y = 0f; f.Normalize();
                for (float m = 1500f; m > 0f; m -= TrackStepM) Track.Add(p - f * (m * Constants.METER_TO_UNITY));
            }
            if ((Track[Track.Count - 1] - p).magnitude >= step) Track.Add(p);
            // keep TrackMaxM of wake
            float len = 0f;
            for (int i = Track.Count - 1; i > 0; i--)
            {
                len += (Track[i] - Track[i - 1]).magnitude * Constants.UNITY_TO_METER;
                if (len > TrackMaxM) { Track.RemoveRange(0, i - 1); break; }
            }
        }

        /// <summary>The point of the leader's wake s metres astern of her (along the track), and its direction of travel.</summary>
        static Vector3 OnTrack(List<Vector3> tr, Vector3 lead, float s, out Vector3 dir)
        {
            dir = Vector3.zero;
            Vector3 prev = lead; float left = s * Constants.METER_TO_UNITY;
            for (int i = tr.Count - 1; i >= 0; i--)
            {
                Vector3 q = tr[i]; float seg = (prev - q).magnitude;
                if (seg > 1e-6f) dir = (prev - q) / seg;
                if (seg >= left) return prev + (q - prev) * (left / Mathf.Max(seg, 1e-6f));
                left -= seg; prev = q;
            }
            return prev;    // the wake is shorter: its oldest point
        }

        /// <summary>
        /// Distance (metres) along the leader's wake from her to the point of it nearest to p. With a window (lo..hi, metres
        /// along the wake) only that stretch is searched: a ship to leeward of a tack must not jump to the leader's new leg.
        /// </summary>
        static float AlongTrack(List<Vector3> tr, Vector3 lead, Vector3 p, float lo = -1f, float hi = float.MaxValue)
        {
            float best = float.MaxValue, at = -1f, acc = 0f; Vector3 prev = lead;
            float lo_u = lo * Constants.METER_TO_UNITY, hi_u = hi >= float.MaxValue ? float.MaxValue : hi * Constants.METER_TO_UNITY;
            for (int i = tr.Count - 1; i >= 0; i--)
            {
                Vector3 q = tr[i]; Vector3 seg = q - prev; float L = seg.magnitude;
                if (acc + L >= lo_u && acc <= hi_u)
                {
                    float t = L > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - prev, seg) / (L * L)) : 0f;
                    float a = acc + L * t; a = Mathf.Clamp(a, Mathf.Max(0f, lo_u), hi_u);
                    t = L > 1e-6f ? Mathf.Clamp01((a - acc) / L) : 0f;
                    Vector3 c = prev + seg * t; float d2 = (p - c).sqrMagnitude;
                    if (d2 < best) { best = d2; at = acc + L * t; }
                }
                acc += L; prev = q;
                if (acc > hi_u) break;
            }
            if (at < 0f) at = acc;
            return at * Constants.UNITY_TO_METER;
        }

        float _sAlong = -1f; double _sAt;

        void FollowLine(double now)
        {
            var lead = V.Formation?.LeaderStation?.UnitObject as Vessel;
            if (lead == null || !Runner.Ships.TryGetValue(lead, out var L)) { FollowWant = float.NaN; SpeedByLine = false; SailLink.LineHold(V, false); return; }
            Vector3 p = ((Component)V).transform.position; p.y = 0f;
            Vector3 lp = ((Component)lead).transform.position; lp.y = 0f;
            Vector3 lf = ((Component)lead).transform.forward; lf.y = 0f; lf.Normalize();

            // her place in the line: how far astern of the leader her station is. Taken once, when she joins the line (the
            // game's station turns with the leader and would move her place along the wake in every turn)
            if (!ReferenceEquals(lead, _slotLead) || _slot < 0f)
            {
                _slotLead = lead; _slot = -1f;
                try { var cp = V.CommandPosition; if (cp.HasValue) { Vector3 st = cp.Value.ToUnity(); st.y = 0f; _slot = Vector3.Dot(lp - st, lf) * Constants.UNITY_TO_METER; } } catch { }
                if (_slot < 20f) _slot = (lp - p).magnitude * Constants.UNITY_TO_METER;
                Plugin.Log($"{Name}: her place in the line is {_slot:0} m astern of {Names.Of(lead)}");
            }
            float slot = _slot;

            float err = 0f;          // > 0: she is astern of where she should be
            switch (L.Turns)
            {
                case LineMode.Succession:
                {
                    if (L.Track.Count < 2) { FollowWant = float.NaN; break; }
                    // where she is along the leader's wake: searched near where she was, so that a ship to leeward of the
                    // leader's tack keeps to the old leg until she reaches the turn
                    float sp;
                    if (_sAlong < 0f || now - _sAt > 10.0) sp = AlongTrack(L.Track, lp, p);
                    else { float dt = (float)(now - _sAt); float w = 60f + 12f * dt; sp = AlongTrack(L.Track, lp, p, _sAlong - w, _sAlong + w); }
                    _sAlong = sp; _sAt = now;
                    // the wake's own direction a little ahead of her (the leader sailed it, so it is a sailable course), with
                    // a bounded correction toward the wake
                    Vector3 aim = OnTrack(L.Track, lp, Mathf.Max(0f, sp - LookaheadM), out Vector3 wdir);
                    Vector3 here = OnTrack(L.Track, lp, sp, out Vector3 hdir);
                    Vector3 dir = hdir.sqrMagnitude > 1e-8f ? hdir : wdir;
                    float wake = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                    float toAim = Mathf.Atan2(aim.x - p.x, aim.z - p.z) * Mathf.Rad2Deg;
                    float corr = Mathf.Clamp(Mathf.DeltaAngle(wake, toAim), -25f, 25f);
                    FollowWant = wake + corr;
                    err = sp - slot;
                    break;
                }
                case LineMode.Together:
                {
                    // the leader's heading (the one she is steering for); her bearing from the leader keeps the line's spacing
                    float lh = !float.IsNaN(L.Desired) ? L.Desired : ((Component)lead).transform.eulerAngles.y;
                    try { if (float.IsNaN(L.Desired) && lead.CourseCommand.Value != null) lh = lead.CourseCommand.Value.GetDemandedCourse(lead); } catch { }
                    FollowWant = lh;
                    err = 0f;                                    // she keeps her bearing from the leader: the same speed
                    break;
                }
                default:
                    FollowWant = float.NaN;                      // the game's station keeping steers
                    try { var cp = V.CommandPosition; if (cp.HasValue) { Vector3 st = cp.Value.ToUnity(); st.y = 0f; err = Vector3.Dot(st - p, lf) * Constants.UNITY_TO_METER; } } catch { }
                    break;
            }

            SailLink.LineHold(V, L.Turns == LineMode.Succession && !float.IsNaN(FollowWant));

            // the speed the leader signals, a notch more or less to close up or drop back
            int lt = 3; try { lt = lead.getTelegraph(); } catch { }
            int t = lt;
            if (err > 4f * SlackM) t = Mathf.Min(5, lt + 2);
            else if (err > SlackM) t = Mathf.Min(5, lt + 1);
            else if (err < -SlackM) t = Mathf.Max(1, lt - 1);
            L.ReportLag(this, err, now);
            SpeedByLine = true;
            if (t != _lineTel)
            {
                _lineTel = t;
                Patches.OwnSpeed = true;
                try { V.setTelegraph(t); } catch (Exception e) { Plugin.Log("line speed: " + e.Message); }
                finally { Patches.OwnSpeed = false; }
            }
            if (Plugin.Verbose.Value && now >= _nextTrace)
            {
                _nextTrace = now + 10.0;
                Plugin.Log($"{Name}: in line ({L.Turns}) astern of {Names.Of(lead)}, slot {slot:0} m, error {err:0} m, telegraph {t} (leader {lt}), heading {((Component)V).transform.eulerAngles.y:0} -> {(float.IsNaN(FollowWant) ? "station" : FollowWant.ToString("0"))}, state {V.StateMachine?.CurrentStateName}");
            }
        }
    }
}
