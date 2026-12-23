using System;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Unarmed sailing ships (merchantmen: the Bethia): no batteries, so no fighting. An AI merchant who sights an armed
    /// enemy within 9 km crowds sail and runs before her (away from her, as near as the wind lets her); she strikes her
    /// colours when she is hit, or when the enemy is close aboard (under her guns, within about 450 m). A prize, she
    /// passes to the captor's side with no crew of her own, like a warship that strikes.
    /// </summary>
    internal partial class Ship
    {
        public bool Merchant;
        double _nextMerchant, _nextStrikeRoll;

        void MerchantTick(double now)
        {
            if (IsPlayer || now < _nextMerchant) return;
            _nextMerchant = now + 3.0;
            ObjectBase e = null; float d = float.MaxValue; Vector3 me = ((Component)V).transform.position;
            foreach (var kv in Runner.Ships)
            {
                var o = kv.Key; if (o == null || o == V || o.IsDestroyed || kv.Value.Merchant || kv.Value.Struck || !Enemy(o)) continue;
                if (Fireship.Lit(o) || Fireship.Primed(o)) continue;     // 0.5.5b: a fireship has no guns to strike to - she is fled from (cables cut), not surrendered to
                Vector3 dv = ((Component)o).transform.position - me; dv.y = 0f; float dd = dv.magnitude * 67.2f;
                if (dd < d) { d = dd; e = o; }
            }
            // struck by shot: she gives up after the burst (most merchant masters would)
            if (_burst > 0 && now - _lastHit > 4.0 && _lastHitter != null && Enemy(_lastHitter))
            {
                _burst = 0;
                if (UnityEngine.Random.value < 0.75f) { Strike(_lastHitter, "a merchantman under fire"); return; }
            }
            if (e != null && d < 450f && now >= _nextStrikeRoll)
            {
                _nextStrikeRoll = now + 30.0;
                if (UnityEngine.Random.value < 0.6f) { Strike(e, "a merchantman under the guns of " + Names.Of(e)); return; }
            }
            if (e == null || d > 9000f || SailLink.Anchored(V))
            {
                if (Phase == "fleeing") { Plugin.Log($"{Name}: no enemy in sight, back on her course"); Release(null); }
                return;
            }
            Vector3 ep = ((Component)e).transform.position;
            float crs = Brg(ep, me);                                 // straight away from her
            crs = Sailable(crs); crs = (crs % 360f + 360f) % 360f; Desired = crs;
            if (Phase != "fleeing") { Phase = "fleeing"; Plugin.Log($"{Name}: a merchantman, runs from {Names.Of(e)} ({d:0} m)"); Ui.Alert(V, $"{Name} crowds sail and runs from {Names.Of(e)}"); }
            if (Mathf.Abs(Wrap(crs - _lastCmd)) > 3f || MyCmd == null || !ReferenceEquals(V.CourseCommand.Value, MyCmd))
            {
                _lastCmd = crs;
                try { var cmd = new SetCourse(crs); MyCmd = cmd; V.CourseCommand.Value = cmd; } catch (Exception ex) { Plugin.Log("SetCourse: " + ex.Message); }
            }
            try { if (V.getTelegraph() < 5) V.setTelegraph(5); } catch { }
        }
    }
}
