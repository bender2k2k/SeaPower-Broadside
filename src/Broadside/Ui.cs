using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace Broadside
{
    /// <summary>Right-click menu of the player's broadside ships: what she is doing, collision avoidance on/off.</summary>
    internal static class Ui
    {
        static bool _installed;

        public static void InstallOnce(Harmony h)
        {
            if (_installed || h == null) return;
            _installed = true;
            try
            {
                var m1 = AccessTools.Method(typeof(ObjectBaseViewModel), "GetContextMenuItems");
                if (m1 != null) h.Patch(m1, postfix: new HarmonyMethod(typeof(Ui), nameof(OwnMenuPost)));
                var m2 = AccessTools.Method(typeof(MapUnitViewModel), "GetContextMenuItems");
                if (m2 != null) h.Patch(m2, postfix: new HarmonyMethod(typeof(Ui), nameof(MapMenuPost)));
            }
            catch (Exception e) { Plugin.Log("menus: " + e.Message); }
        }

        static ContextMenuItem Item(string label, Action act)
        {
            return new ContextMenuItem(label, (TrulyObservableCollection<ContextMenuItem>)null, (System.Windows.Input.ICommand)new DelegateCommand((object _) =>
            {
                try { act?.Invoke(); } catch (Exception e) { Plugin.Log("menu: " + e.Message); }
            }), null, null, null, null, null, null, null);
        }

        static void OwnMenuPost(ObjectBaseViewModel __instance, ref TrulyObservableCollection<ContextMenuItem> __result)
        { try { Add(__instance?._objectBase, __result); } catch (Exception e) { Plugin.Log("menu: " + e.Message); } }

        static void MapMenuPost(MapUnitViewModel __instance, ref TrulyObservableCollection<ContextMenuItem> __result)
        { try { Add(__instance?.Unit?.BaseObject, __result); } catch (Exception e) { Plugin.Log("menu: " + e.Message); } }

        static void Add(ObjectBase o, TrulyObservableCollection<ContextMenuItem> menu)
        {
            if (menu == null || o == null || o._taskforce != Globals._playerTaskforce) return;
            if (!Runner.Ships.TryGetValue(o, out var s)) return;
            var m = Sub(menu, "Broadside");
            if (s.Target != null) m.Add(Item(s.Status(), () => { }));
            if (s.IsLeader())
            {
                string[] names = { "in formation (the game's stations)", "in succession (in her wake)", "together (all at once)" };
                m.Add(Item($"Line turns: {names[(int)s.Turns]} - change", () =>
                {
                    s.Turns = (LineMode)(((int)s.Turns + 1) % 3);
                    Plugin.Log($"{s.Name}: the line turns {names[(int)s.Turns]}");
                    Alert(o, $"{s.Name}: the line turns {names[(int)s.Turns]}");
                }));
            }
            var a = Sub(menu, "Assists");   // Ship > Assists, shared with Sail
            a.Add(Item(s.ManualHelm ? "Helm in action: captain's (switch to automatic)" : "Helm in action: automatic (switch to captain's)", () =>
            {
                s.ManualHelm = !s.ManualHelm;
                Plugin.Log($"{s.Name}: helm in action {(s.ManualHelm ? "captain's" : "automatic")}");
            }));
            if (!s.Struck)
                m.Add(Item("Strike the colours (surrender to the nearest enemy)", () =>
                {
                    var c = s.NearestEnemyShip();
                    if (c == null) { Alert(o, $"{s.Name}: no enemy ship to strike to"); return; }
                    s.Strike(c, "by order of her captain");
                }));
            if (!s.MagazineFlooded)
                m.Add(Item(s.MagazineThreatened ? "FIRE NEAR THE MAGAZINE: flood it now" : "Flood the magazine (lose the powder)", () => s.FloodMagazine("by order")));
            a.Add(Item(s.AvoidOn ? "Collision avoidance: on (switch off)" : "Collision avoidance: off (switch on)", () =>
            {
                s.AvoidOn = !s.AvoidOn;
                if (!s.AvoidOn) try { s.V.CollisionAvoidance.UnitToAvoid = null; } catch { }
                Plugin.Log($"{s.Name}: collision avoidance {(s.AvoidOn ? "on" : "off")}");
            }));
        }

        /// <summary>The shared "Ship" submenu (Sail, Broadside: each finds it or creates it) and its "name" submenu.</summary>
        internal static Collection<ContextMenuItem> Sub(TrulyObservableCollection<ContextMenuItem> menu, string name)
        {
            var top = (Collection<ContextMenuItem>)(object)menu;
            var ship = Find(top, "Ship");
            if (ship == null) { ship = new ContextMenuItem("Ship", new TrulyObservableCollection<ContextMenuItem>(), null, null, null, null, null, null, null, null); top.Add(ship); }
            if (ship.Items == null) ship.Items = new TrulyObservableCollection<ContextMenuItem>();
            var mid = (Collection<ContextMenuItem>)(object)ship.Items;
            var sub = Find(mid, name);
            if (sub == null) { sub = new ContextMenuItem(name, new TrulyObservableCollection<ContextMenuItem>(), null, null, null, null, null, null, null, null); mid.Add(sub); }
            if (sub.Items == null) sub.Items = new TrulyObservableCollection<ContextMenuItem>();
            return (Collection<ContextMenuItem>)(object)sub.Items;
        }
        static ContextMenuItem Find(Collection<ContextMenuItem> c, string label)
        {
            foreach (var it in c) if (it != null && it.Label is string s && s == label) return it;
            return null;
        }

        internal static void Alert(ObjectBase o, string text)
        {
            try { if (o != null && o._taskforce == Globals._playerTaskforce) Globals._mainGameViewModel?.RaiseAlert(o, text); } catch { }
        }
    }

    /// <summary>Raking hits: reported (to the log; to the player at most every 20 s per ship).</summary>
    internal static class Rake
    {
        static readonly Dictionary<ObjectBase, double> _last = new Dictionary<ObjectBase, double>();
        public static void Report(ObjectBase hit, bool stern)
        {
            double now = Time.unscaledTime;            // real time: at x10 the game clock runs too fast for the player
            if (_last.TryGetValue(hit, out var t) && now - t < 20.0) return;
            _last[hit] = now;
            Plugin.Log($"{Names.Of(hit)} raked {(stern ? "by the stern" : "by the bow")}");
            Ui.Alert(hit, $"{Names.Of(hit)}: raked {(stern ? "by the stern" : "by the bow")}!");
        }
        public static void Clear() => _last.Clear();
    }
}
