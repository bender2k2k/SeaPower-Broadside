using System;
using System.Reflection;
using SeaPower;

namespace Broadside
{
    /// <summary>Boarding Parties, if present: while a ship is boarding (closing for the hooks, hauling, fighting) it steers her.</summary>
    internal static class Boarding
    {
        static bool _looked; static MethodInfo _phase;
        public static bool Busy(ObjectBase o)
        {
            if (!_looked)
            {
                _looked = true;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = a.GetType("BoardingParties.BoardApi"); if (t == null) continue;
                    _phase = t.GetMethod("PhaseOf", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    Plugin.Log("Boarding Parties found: broadside tactics stand aside while a ship boards"); break;
                }
            }
            if (_phase == null) return false;
            try { return !string.IsNullOrEmpty(_phase.Invoke(null, new object[] { o }) as string); } catch { return false; }
        }
    }
}
