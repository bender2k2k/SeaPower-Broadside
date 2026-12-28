using System;
using System.Reflection;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// 0.5.10. A guard: the game reads Esc after the optical view in the same update, so an error in the optical view (in
    /// the game, here or in another mod that touches it) would take Esc away with it. Such an error is now logged, the view
    /// closed, and the keys go on. With [Debug] KeyWatch each press of the optical view key and of Esc is logged with what
    /// the game's key reader was up to.
    /// </summary>
    internal static class KeyWatch
    {
        static int _errors;
        public static void Install(Harmony h)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(CameraManager), "UpdateOpticalViewRequest"), finalizer: new HarmonyMethod(typeof(KeyWatch), nameof(ViewFinal)));
                if (Plugin.KeyWatchOn.Value) h.Patch(AccessTools.Method(typeof(InputHandler), "OnUpdate"), finalizer: new HarmonyMethod(typeof(KeyWatch), nameof(InputFinal)));
                Plugin.Log("optical view guard: installed");
            }
            catch (Exception e) { Plugin.Log("optical view guard: " + e.Message); }
        }

        static Exception ViewFinal(Exception __exception, CameraManager __instance, ref bool __result)
        {
            if (__exception == null) return null;
            __result = false;          // the game then drops the request
            if (_errors++ < 5) Plugin.Log("optical view failed, closed: " + __exception);
            try { AccessTools.Method(typeof(CameraManager), "EndOpticalView").Invoke(__instance, null); } catch { }
            return null;
        }

        static int _ie;
        static Exception InputFinal(Exception __exception) { if (__exception != null && _ie++ < 10) Plugin.Log("KEYS: the game's key reader failed: " + __exception); return __exception; }

        static int _after = -1;
        public static void Tick()
        {
            if (!Plugin.KeyWatchOn.Value) return;
            bool z = Input.GetKeyDown(KeyCode.Z), esc = Input.GetKeyDown(KeyCode.Escape);
            if (z || esc) { Say(z ? "Z" : "Esc"); _after = Time.frameCount + 3; }
            else if (_after > 0 && Time.frameCount >= _after) { _after = -1; Say("3 frames later"); }
        }

        static object F(object o, string n) { try { return o == null ? "-" : AccessTools.Field(o.GetType(), n)?.GetValue(AccessTools.Field(o.GetType(), n).IsStatic ? null : o) ?? "null"; } catch (Exception e) { return e.GetType().Name; } }
        static object V(Func<object> f) { try { return f() ?? "null"; } catch (Exception e) { return e.GetType().Name; } }
        static void Say(string what)
        {
            var ih = InputHandler.InstanceExists() ? InputHandler.Instance : null; var cm = CameraManager.InstanceExists() ? CameraManager.Instance : null;
            var sel = V(() => RenderPosition.Instance.getSelectedObject()) as ObjectBase;
            Plugin.Log($"KEYS {what}: menuOpen {F(ih, "menuOpen")}, typing {F(ih, "typingActive")} ({F(ih, "typingElement")}), console {F(ih, "consoleOpen")}, rebind {V(() => ih.RebindMode.Value)}, message pause {V(() => ih.IsInMessagePauseMode)}, replay {V(() => AccessTools.Property(typeof(InputHandler).Assembly.GetType("SeaPower.RollingReplay.RollingReplayManager"), "IsActive").GetValue(null))}, tool {F(ih, "ToolClaimsKey")}, toggled {F(ih, "_opticalViewToggled")}, "
                + $"camera {V(() => cm.CurrentMode)}, view {V(() => cm.CurrentOpticalViewMode)}, profile {V(() => { var p = F(cm, "_currentOpticalViewProfile") as OpticalViewProfile; return p?.Id; })}, cinematic {V(() => cm.CinematicParameters._enabled)}, selected {(sel == null ? "none" : Names.Of(sel) + " sails " + SailLink.IsSailing(sel))}, mission ended {V(() => MissionManager.Instance.MissionEnded)}, timescale {Time.timeScale}");
        }
    }
}
