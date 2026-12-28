using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// 0.5.10, the captain's view. On a sailing ship the optical view key (Z) first shows what the captain sees with his
    /// own eyes from the quarterdeck: ship, rigging and crew in sight, no mask and no instruments. The mouse wheel then takes
    /// up the telescope (the ship's own optical views, as before). It is one more step put before the ship's views, in the
    /// game's own list, so every ship keeps hers: a modern ship in the same mission has her binoculars.
    /// </summary>
    internal static class CaptainView
    {
        const float U = 0.0148809375f;             // unity units per metre
        const float NearU = 0.2f * U;              // things on deck are close at hand: the game's "close" plane is at 2 m
        static OpticalViewProfile _eye; static FieldInfo _profF, _objF, _listF;
        static ObjectBase _placeOf; static Transform _frame; static Vector3 _local; static float _yaw; static bool _yawSet;
        static readonly List<Renderer> _himself = new List<Renderer>();

        /// <summary>Where the captain stands, by unit file name: eyes, metres from the origin of the model (starboard, up from
        /// the waterline, forward). Measured on the models: near the wheel, with the deck underfoot, clear of men and gear,
        /// and high enough to see over the hammock nettings.</summary>
        static readonly Dictionary<string, Vector3> Table = new Dictionary<string, Vector3>
        {
            { "esp_trinidad", new Vector3(1.30f, 11.60f, -23.80f) },
            { "alg_xebec esp_jabeque esp_xebec fra_xebec trp_xebec", new Vector3(0.05f, 2.80f, -10.91f) },
            { "fra_80", new Vector3(0.13f, 9.33f, -18.14f) },
            { "fra_bellepoule fra_hermione gbr_arethusa nap_frigate", new Vector3(-0.08f, 5.50f, -9.55f) },
            { "gbr_38 usa_38", new Vector3(0.49f, 6.27f, -12.73f) },
            { "fra_64 gbr_64", new Vector3(0.10f, 8.83f, -14.47f) },
            { "fra_courageux fra_redoutable gbr_bellona gbr_mars", new Vector3(-0.10f, 7.60f, -13.38f) },
            { "gbr_bethia gbr_bounty", new Vector3(-0.04f, 4.37f, -9.30f) },
            { "gbr_cruizer usa_cruizer", new Vector3(2.03f, 3.06f, -14.05f) },
            { "gbr_cutter gbr_revcutter gbr_smuggler", new Vector3(0.03f, 2.93f, -5.00f) },
            { "fra_endymion gbr_endymion ita_frigate", new Vector3(-0.45f, 6.03f, -13.37f) },
            { "gbr_erebus", new Vector3(0.15f, 5.42f, -8.80f) },
            { "fra_granado gbr_granado usa_bombarda", new Vector3(2.13f, 4.12f, -8.27f) },
            { "gbr_indefatigable", new Vector3(0.10f, 7.54f, -14.72f) },
            { "fra_indiaman gbr_indiaman gbr_indiaman64", new Vector3(0.01f, 9.39f, -16.80f) },
            { "gbr_leopard gbr_leopard90", new Vector3(0.04f, 7.20f, -7.43f) },
            { "fra_transport mer_brig mer_brigantine mer_snow nap_coaster trp_brig usa_merbrig", new Vector3(-1.44f, 4.10f, -10.80f) },
            { "mer_ketch nap_trabaccolo", new Vector3(1.81f, 4.05f, -9.80f) },
            { "fra_pandora gbr_pandora usa_pandora", new Vector3(0.16f, 5.65f, -8.71f) },
            { "fra_speedy gbr_speedy ita_brig nap_brig", new Vector3(-1.37f, 3.20f, -11.56f) },
            { "fra_swift gbr_swift nap_corvette trp_meshuda tur_corvette", new Vector3(-0.04f, 4.08f, -10.08f) },
            { "gbr_victory", new Vector3(0.30f, 11.32f, -19.66f) },
            { "grc_trireme grc_trireme_athens grc_trireme_caria grc_trireme_corcyra grc_trireme_corinth grc_trireme_miletus grc_trireme_phoenicia grc_trireme_sparta grc_trireme_syracuse", new Vector3(0.50f, 4.18f, -12.20f) },
            { "ita_vespucci", new Vector3(3.28f, 10.22f, -28.06f) },
            { "mur_gunboat nap_gunboat trp_gunboat usa_gunboat", new Vector3(-0.30f, 2.12f, -0.30f) },
            { "trp_mistico", new Vector3(-0.76f, 2.68f, -10.66f) },
            { "gbr_president tur_frigate usa_constitution", new Vector3(0.39f, 6.18f, -13.05f) },
            { "gbr_essex trp_philadelphia usa_essex", new Vector3(-2.77f, 5.35f, -11.92f) },
            { "gbr_hornet usa_hornet", new Vector3(0.24f, 3.44f, -9.96f) },
            { "usa_intrepid", new Vector3(-0.01f, 2.46f, -3.66f) },
            { "fra_neufchatel gbr_neufchatel usa_enterprise usa_neufchatel", new Vector3(0.63f, 2.88f, -10.27f) },
        };
        static Dictionary<string, Vector3> _byName;

        public static void Install(Harmony h)
        {
            try
            {
                var cm = typeof(CameraManager); var me = typeof(CaptainView);
                _profF = AccessTools.Field(cm, "_currentOpticalViewProfile"); _objF = AccessTools.Field(cm, "_opticalViewObject"); _listF = AccessTools.Field(cm, "_availableOpticalViewProfiles");
                h.Patch(AccessTools.Method(cm, "GetEligibleOpticalViewMode"), postfix: new HarmonyMethod(me, nameof(EligiblePost)));
                h.Patch(AccessTools.Method(cm, "GetOpticalViewProfiles"), postfix: new HarmonyMethod(me, nameof(ProfilesPost)));
                h.Patch(AccessTools.Method(cm, "GetDefaultOpticalViewProfileIndex"), postfix: new HarmonyMethod(me, nameof(DefaultPost)));
                h.Patch(AccessTools.Method(cm, "GetShipBinocularCameraPosition"), postfix: new HarmonyMethod(me, nameof(PositionPost)));
                h.Patch(AccessTools.Method(cm, "ApplyOpticalRotationConstraint"), prefix: new HarmonyMethod(me, nameof(LimitPre)));
                h.Patch(AccessTools.Method(cm, "ApplyOpticalCameraAnchor"), prefix: new HarmonyMethod(me, nameof(AnchorPre)));
                h.Patch(AccessTools.Method(cm, "CycleOpticalViewStep"), postfix: new HarmonyMethod(me, nameof(StepPost)));
                h.Patch(AccessTools.Method(cm, "EndOpticalView"), prefix: new HarmonyMethod(me, nameof(EndPre)));
                h.Patch(AccessTools.Method(typeof(ObjectBase), "SetOpticalViewModelVisible"), prefix: new HarmonyMethod(me, nameof(HidePre)));
                var vm = AccessTools.TypeByName("SeapowerUI.ViewModels.MainGameViewModel");
                foreach (var p in new[] { "ShowFullscreenOpticalOverlay", "ShowDetachedOpticalOverlay", "ShowPipOpticalOverlay" })
                    h.Patch(AccessTools.PropertyGetter(vm, p), postfix: new HarmonyMethod(me, nameof(OverlayPost)));
                Plugin.Log("captain's view: patched");
            }
            catch (Exception e) { Plugin.Log("captain's view: " + e.Message); }
        }

        static OpticalViewProfile Eye()
        {
            float fov = Mathf.Clamp(Plugin.CaptainFov.Value, 20f, 90f);
            if (_eye == null)
            {
                var p = new OpticalViewProfile();
                Set(p, "Id", "captain_eye"); Set(p, "DisplayName", "Captain"); Set(p, "OverlayTexture", ""); Set(p, "Labels", new[] { "" }); Set(p, "RotationDamping", new[] { 0.7f });
                Set(p, "PostProcessFilters", new[] { "None" }); Set(p, "DefaultFilter", "None"); Set(p, "AllowFilterCycle", false);
                _eye = p;
            }
            Set(_eye, "FOVs", new[] { fov });
            return _eye;
        }

        static void Set(OpticalViewProfile p, string name, object v) => AccessTools.PropertySetter(typeof(OpticalViewProfile), name).Invoke(p, new[] { v });

        /// <summary>He is looking with his own eyes now.</summary>
        static bool Looking(CameraManager c) => _eye != null && c != null && ReferenceEquals(_profF.GetValue(c), _eye);
        static ObjectBase Ship(CameraManager c) => _objF.GetValue(c) as ObjectBase;
        static string Key(ObjectBase o) { try { return System.IO.Path.GetFileNameWithoutExtension(o._obp._objectIniName ?? "").ToLowerInvariant(); } catch { return ""; } }
        static bool Sails(ObjectBase o) => o is Vessel && SailLink.IsSailing(o);

        /// <summary>The game lets one look from any ship he selects. Under sail only from his own: no visits to the enemy's
        /// quarterdeck, nor to a neutral's. Asked every frame, so a ship that strikes or is retaken changes at once.</summary>
        static void EligiblePost(ObjectBase __0, ref CameraManager.OpticalViewMode __result)
        {
            try
            {
                if (__result == CameraManager.OpticalViewMode.None || __0 == null || Globals._playerTaskforce == null) return;
                if (__0._taskforce != Globals._playerTaskforce && Sails(__0)) __result = CameraManager.OpticalViewMode.None;
            }
            catch { }
        }

        // the ship's views: the captain's eyes first; the telescope belongs to sailing ships alone
        static void ProfilesPost(ObjectBase __1, ref List<OpticalViewProfile> __result)
        {
            try
            {
                if (__1 == null || __result == null) return;
                if (Sails(__1))
                {
                    if (!Plugin.CaptainViewOn.Value) return;
                    if (!FindPlace(__1)) return;
                    if (SailLink.IsGalley(__1)) __result.Clear();             // no optics at all before 1608
                    __result.Insert(0, Eye());
                    _yawSet = false;
                }
                else if (!Places().ContainsKey(Key(__1)) && __result.RemoveAll(p => p != null && Spyglass.IsSpyglass(p.Id)) > 0 && __result.Count == 0 && __1 is Vessel)
                    foreach (var id in new[] { "binocular_7x50", "bridge_binocular_20x120_stab" }) { var p = OpticalViewProfile.Load(id); if (p != null) __result.Add(p); }
            }
            catch (Exception e) { Plugin.Log("captain's view, profiles: " + e.Message); }
        }

        static void DefaultPost(CameraManager __instance, ref int __result)
        {
            try { if (_listF.GetValue(__instance) is List<OpticalViewProfile> l && l.Count > 0 && _eye != null && ReferenceEquals(l[0], _eye)) __result = 0; } catch { }
        }

        static Dictionary<string, Vector3> Places()
        {
            if (_byName != null) return _byName;
            _byName = new Dictionary<string, Vector3>();
            foreach (var kv in Table) foreach (var n in kv.Key.Split(' ')) _byName[n] = kv.Value;
            return _byName;
        }

        /// <summary>His place on this ship: from the table, or two metres before the wheel of a ship with a Crew_helm part.</summary>
        static bool FindPlace(ObjectBase o)
        {
            if (ReferenceEquals(_placeOf, o) && _frame != null) return true;
            ShowHimself(true); _himself.Clear(); _placeOf = null; _frame = null;
            var vis = o._obp?._visibleObjectsParent != null ? o._obp._visibleObjectsParent.transform : ((Component)o).transform;
            Transform helm = null;
            foreach (var t in vis.GetComponentsInChildren<Transform>(true)) if (t.name.StartsWith("Crew_helm", StringComparison.OrdinalIgnoreCase)) { helm = t; break; }
            foreach (var t in vis.GetComponentsInChildren<Transform>(true)) if (t.name.StartsWith("crew_trierarch", StringComparison.OrdinalIgnoreCase)) _himself.AddRange(t.GetComponentsInChildren<Renderer>(true));
            string how;
            if (Places().TryGetValue(Key(o), out var m)) { _local = m * U; how = "table"; }
            else if (helm != null) { _local = helm.localPosition + new Vector3(0.6f, 1.7f, 2f) * U; how = "helm"; }
            else { Plugin.Log($"captain's view: no place known on {Names.Of(o)} ({Key(o)})"); return false; }
            _frame = helm != null && helm.parent != null ? helm.parent : vis; _placeOf = o;
            var w = _frame.TransformPoint(_local);
            Plugin.Log($"captain's view: {Names.Of(o)} ({Key(o)}), place from the {how}, eyes {w.y * 67.2f:0.0} m above the sea, frame {_frame.name}, scale {_frame.lossyScale.x:0.00}");
            return true;
        }

        /// <summary>The trireme has the figure of her captain: not in his own sight.</summary>
        static void ShowHimself(bool on) { foreach (var r in _himself) if (r != null && r.forceRenderingOff == on) r.forceRenderingOff = !on; }

        static void PositionPost(CameraManager __instance, Vessel __0, ref Vector3 __result)
        {
            try
            {
                if (!Looking(__instance) || !FindPlace(__0)) return;
                __result = _frame.TransformPoint(_local + new Vector3(0f, Plugin.CaptainHeightM.Value * U, 0f));
            }
            catch { }
        }

        // the binoculars look from the horizon up; a man on deck also looks down at it
        static bool LimitPre(CameraManager __instance, ref float __0)
        {
            if (!Looking(__instance) || Ship(__instance) == null) return true;
            __0 = Mathf.Clamp(__0, -85f, 75f);
            return false;
        }

        static void AnchorPre(CameraManager __instance, CameraBase __0)
        {
            try
            {
                if (!Looking(__instance)) { _yawSet = false; return; }
                var o = Ship(__instance); if (o == null) return;
                if (__instance.NearClipPlane != NearU) __instance.NearClipPlane = NearU;
                ShowHimself(false);
                float yaw = ((Component)o).transform.eulerAngles.y;
                if (_yawSet && Plugin.CaptainTurnsWithShip.Value)
                {
                    float d = Mathf.DeltaAngle(_yaw, yaw);
                    if (Mathf.Abs(d) > 1e-4f && Mathf.Abs(d) < 30f) __0.rotateXY(0f, d);
                }
                _yaw = yaw; _yawSet = true;
            }
            catch { }
        }

        // from his eyes to the telescope and back
        static void StepPost(CameraManager __instance)
        {
            try
            {
                if (Looking(__instance)) { _yawSet = false; Ship(__instance)?.SetOpticalViewModelVisible(true); }
                else { ShowHimself(true); if (__instance.NearClipPlane == NearU) __instance.NearClipPlane = __instance.OriginalCamNearClipPlane; }
            }
            catch (Exception e) { Plugin.Log("captain's view, step: " + e.Message); }
        }

        static void EndPre(CameraManager __instance)
        {
            try { ShowHimself(true); if (__instance.NearClipPlane == NearU) __instance.NearClipPlane = __instance.OriginalCamNearClipPlane; } catch { }
        }

        // the game hides the ship one looks from: not when he stands on her deck
        static bool HidePre(ObjectBase __instance, bool __0)
        {
            if (__0 || _eye == null || !CameraManager.InstanceExists()) return true;
            var c = CameraManager.Instance;
            return !(Looking(c) && ReferenceEquals(Ship(c), __instance));
        }

        static void OverlayPost(ref bool __result)
        {
            if (__result && _eye != null && CameraManager.InstanceExists() && Looking(CameraManager.Instance)) __result = false;
        }
    }
}
