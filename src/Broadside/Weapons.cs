using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using UniRx;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// The weapons list of a broadside ship: one entry per calibre of guns ("32-pdr guns") instead of one per round. The
    /// round loaded is chosen in the entry's right-click menu (Normal, Double, Chain, Grape shot, the one loaded ticked);
    /// the entry then engages with that round, and the batteries already firing change to it at once.
    /// Rounds are recognised by name: &lt;mod&gt;_&lt;ball|double|chain|grape|hot&gt;_&lt;calibre&gt; (e.g. bel_grape_32pdr);
    /// mortar rounds &lt;mod&gt;_&lt;shell|carcass&gt;_&lt;bore&gt;in (e.g. gra_carcass_13in) get one entry per mortar ("13-in mortar").
    /// </summary>
    internal static class Weapons
    {
        static readonly string[] Kinds = { "ball", "double", "chain", "grape", "hot" };
        static readonly string[] MortarKinds = { "shell", "carcass" };
        static readonly Dictionary<string, string> Label = new Dictionary<string, string>
        { { "ball", "Normal shot" }, { "double", "Double shot" }, { "chain", "Chain shot" }, { "grape", "Grape shot" }, { "hot", "Hot shot" },
          { "shell", "Shell" }, { "carcass", "Carcass" } };
        // the round chosen, per ship and calibre (kept while the list is rebuilt)
        static readonly Dictionary<(ObjectBase, string), ReactiveProperty<string>> Chosen = new Dictionary<(ObjectBase, string), ReactiveProperty<string>>();
        static FieldInfo _ammoF, _nameF;

        public static void Install(Harmony h)
        {
            try
            {
                _ammoF = AccessTools.Field(typeof(WeaponEntry), "_ammo");
                _nameF = AccessTools.Field(typeof(WeaponEntry), "<Name>k__BackingField");
                var m = AccessTools.Method(typeof(ObjectEffectorsViewModel), "CreateWeaponsMenuItems");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Weapons), nameof(Pre)), postfix: new HarmonyMethod(typeof(Weapons), nameof(Post)));
                Plugin.Log("patched ObjectEffectorsViewModel.CreateWeaponsMenuItems (one entry per calibre)");
            }
            catch (Exception e) { Plugin.Log("weapons list: " + e.Message); }
        }

        /// <summary>"bel_double_32pdr" -> ("double", "32pdr"); null when it is not a broadside round.</summary>
        public static bool Parse(string ammo, out string kind, out string cal)
        {
            kind = cal = null; if (string.IsNullOrEmpty(ammo)) return false;
            var p = ammo.Split('_'); if (p.Length < 3) return false;
            kind = p[p.Length - 2]; cal = p[p.Length - 1];
            return Array.IndexOf(Kinds, kind) >= 0 && cal.EndsWith("pdr");
        }

        /// <summary>A broadside round or a mortar round ("gra_shell_13in" -> ("shell", "13in")): one weapons entry per calibre.</summary>
        public static bool ParseAny(string ammo, out string kind, out string cal) => Parse(ammo, out kind, out cal) || Mortar.Parse(ammo, out kind, out cal);
        static string[] KindsOf(string cal) => cal != null && cal.EndsWith("in") ? MortarKinds : Kinds;
        static string FirstKind(string cal) => KindsOf(cal)[0];
        static string CalName(string cal) => cal.EndsWith("in") ? cal.Substring(0, cal.Length - 2) + "-in mortar" : cal.Replace("pdr", " pdr");

        /// <summary>
        /// Before the game builds the list: it is handed only one round per calibre (the one chosen), so it builds one
        /// entry per calibre itself, exactly like any other weapon (icon, count, info button, spacing). The full list of
        /// rounds is given back right after.
        /// </summary>
        static void Pre(ObjectBase objectBase, out Dictionary<string, AmmunitionGroup> __state)
        {
            __state = null;
            try
            {
                if (objectBase == null || objectBase._obp == null || !IsBroadside(objectBase)) return;
                var all = objectBase._obp._gunAmmunitionGroups;
                var one = new Dictionary<string, AmmunitionGroup>();
                var cals = new List<string>();
                foreach (var kv in all) if (ParseAny(kv.Key, out _, out string c) && !cals.Contains(c)) cals.Add(c);
                foreach (var kv in all) if (!ParseAny(kv.Key, out _, out _)) one[kv.Key] = kv.Value;   // other guns as they are
                foreach (var c in cals)
                {
                    string kind = Chosen.TryGetValue((objectBase, c), out var sel) ? sel.Value : FirstKind(c);
                    string file = Find(objectBase, kind, c) ?? Find(objectBase, FirstKind(c), c);
                    if (file == null) foreach (var kv in all) if (ParseAny(kv.Key, out _, out string cc) && cc == c) { file = kv.Key; break; }
                    if (file != null) one[file] = all[file];
                }
                __state = all;
                objectBase._obp._gunAmmunitionGroups = one;
            }
            catch (Exception e) { Plugin.Log("weapons list (pre): " + e.Message); }
        }

        static void Post(ObjectEffectorsViewModel __instance, ObjectBase objectBase, Dictionary<string, AmmunitionGroup> __state)
        {
            try
            {
                if (__state == null) return;
                objectBase._obp._gunAmmunitionGroups = __state;
                foreach (var e in __instance.WeaponEntries)
                {
                    if (!(e is WeaponEntry we) || !we.IsAmmoEntry) continue;
                    if (ParseAny(_ammoF.GetValue(we) as string, out _, out string cal)) Shape(objectBase, we, cal);
                }
            }
            catch (Exception e) { Plugin.Log("weapons list: " + e); }
            finally { try { if (__state != null) objectBase._obp._gunAmmunitionGroups = __state; } catch { } }
        }

        /// <summary>A ship whose guns fire broadside rounds (by their names): known at once, before the plugin has met her.</summary>
        static bool IsBroadside(ObjectBase o)
        {
            if (Runner.Ships.ContainsKey(o)) return true;
            try { foreach (var kv in o._obp._gunAmmunitionGroups) if ((Parse(kv.Key, out string k, out _) && k == "ball") || Mortar.Parse(kv.Key, out _, out _)) return true; } catch { }
            return false;
        }

        static bool HasBall(ObjectBase o, string cal) { try { return o.getAmmunitionByName(Find(o, "ball", cal)) != null; } catch { return false; } }

        /// <summary>The ammunition file of that kind and calibre carried by the ship (the mod prefix is hers).</summary>
        static string Find(ObjectBase o, string kind, string cal)
        {
            try
            {
                foreach (var kv in o._obp._gunAmmunitionGroups)
                    if (ParseAny(kv.Key, out string k, out string c) && k == kind && c == cal) return kv.Key;
            }
            catch { }
            return null;
        }

        static void Shape(ObjectBase o, WeaponEntry we, string cal)
        {
            string calName = CalName(cal);
            we.Label = calName;
            try { _nameF?.SetValue(we, calName); } catch { }
            if (!Chosen.TryGetValue((o, cal), out var sel)) { sel = new ReactiveProperty<string>(FirstKind(cal)); Chosen[(o, cal)] = sel; }
            if (Find(o, sel.Value, cal) == null) sel.Value = FirstKind(cal);
            Apply(o, we, cal, sel.Value, false);
            we.Items ??= new TrulyObservableCollection<ContextMenuItem>();
            int at = 0;
            foreach (var kind in KindsOf(cal))
            {
                string file = Find(o, kind, cal); if (file == null) continue;
                string k = kind;
                var chk = sel.Select(v => v == k).ToReadOnlyReactiveProperty();
                var item = new ContextMenuItem(Label[k], null, new DelegateCommand(_ => { sel.Value = k; Apply(o, we, cal, k, true); }), null, chk,
                                               (cal.EndsWith("in") ? "Load the mortars of this bore with a " : "Load the guns of this calibre with ") + Label[k].ToLowerInvariant());
                we.Items.Insert(at++, item);
            }
        }

        /// <summary>The entry engages with the chosen round; the batteries of the calibre already in action change to it.</summary>
        static void Apply(ObjectBase o, WeaponEntry we, string cal, string kind, bool now)
        {
            string file = Find(o, kind, cal); if (file == null) return;
            try { _ammoF.SetValue(we, file); we.AmmoAmount = o.getAmmunitionAmountByName(file); } catch { }
            if (!now) return;
            if (cal.EndsWith("in")) { Mortar.Load(o, cal, file); Plugin.Log($"{Names.Of(o)}: {cal} mortars load {Label[kind].ToLowerInvariant()}"); return; }
            if (Runner.Ships.TryGetValue(o, out var s)) s.PlayerRound(cal, file);
            Plugin.Log($"{Names.Of(o)}: {cal.Replace("pdr", "-pdr")} guns load {Label[kind].ToLowerInvariant()}");
        }

        public static void Clear() => Chosen.Clear();
    }
}
