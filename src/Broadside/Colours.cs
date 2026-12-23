using System;
using System.Collections.Generic;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// A ship that strikes or is taken hoists her captor's colours (the material of the captor's "Flag1"), rather than
    /// only hauling hers down: less historical, but it shows at a glance whose she is now. Applied at once and again two
    /// seconds later, in case the game refreshes the flag when the ship changes taskforce. Without a captor's flag, she
    /// simply hauls hers down.
    /// </summary>
    internal static class Colours
    {
        static readonly List<(ObjectBase prize, ObjectBase captor, float at)> Pending = new List<(ObjectBase, ObjectBase, float)>();

        public static void Hoist(ObjectBase prize, ObjectBase captor)
        {
            Apply(prize, captor);
            Pending.Add((prize, captor, Time.unscaledTime + 2f));
        }

        public static void Tick()
        {
            for (int i = Pending.Count - 1; i >= 0; i--)
                if (Time.unscaledTime >= Pending[i].at) { var p = Pending[i]; Pending.RemoveAt(i); Apply(p.prize, p.captor); }
        }

        static GameObject Flag(ObjectBase o)
        {
            try { if (o != null && o._obp != null && o._obp._objectsDictionary.TryGetValue("Flag1", out var f)) return f; } catch { }
            return null;
        }

        static void Apply(ObjectBase prize, ObjectBase captor)
        {
            try
            {
                var pf = Flag(prize); if (pf == null) return;
                var cf = Flag(captor);
                Renderer src = null;
                if (cf != null) foreach (var r in cf.GetComponentsInChildren<Renderer>(true)) { src = r; break; }
                if (src == null) { pf.SetActive(false); return; }
                foreach (var r in pf.GetComponentsInChildren<Renderer>(true)) r.sharedMaterials = src.sharedMaterials;
                pf.SetActive(true);
            }
            catch (Exception e) { Plugin.Log("colours: " + e.Message); }
        }
    }
}
