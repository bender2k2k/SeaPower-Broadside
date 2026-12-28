using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// Broadside: fighting under sail. Ships whose guns fire on the beam (a battery per side) close with the enemy and
    /// fight her abeam: the AI seeks out the nearest enemy, a player's ship does it when ordered to attack with her guns.
    /// The game's collision avoidance no longer keeps them apart; the AI picks double shot close to and chain shot
    /// against a ship under sail; chain shot tears the rigging. Needs Sail (Sailing) for the ships and their helm.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.silvio.seapower.broadside";
        public const string Name = "Broadside";
        public const string Version = "0.5.10";
        internal static ManualLogSource L;
        internal static Harmony H;
        internal static ConfigEntry<float> BattleRangeM, ApproachRangeM, AiSearchNm, DoubleShotM, ChainShotM, ChainRigFactor, ChainChance, FireChance, StrikeThreshold, MagazineFireMinutes, MagazineChance, GrapeMen, GrapeShotM, GrapeChance, SternRakeFactor, BowRakeFactor, RakeArcDeg, RangeEstimateError, LayErrorDeg, TrainErrorDeg, VolleyGapS, MuzzleVelocityFactor, ReachFactor,
            MortarElevationDeg, MortarGravity, MortarMinRangeM, MortarRangeEstimate, MortarCorrection, MortarRerangeM, MortarRangeScatter, MortarTrainErrorDeg, MortarUnderWayFactor, MortarLeadError, MortarEarlyBurst, ShellMen, CarcassFireChance, HotShotFireChance;
        internal static ConfigEntry<bool> HistoricalBallistics, NoModernTowns, PrizeCourtOn, PrizeColours;
        internal static ConfigEntry<bool> Verbose, PenetrationOn;
        internal static ConfigEntry<bool> CaptainViewOn, CaptainTurnsWithShip, KeyWatchOn;
        internal static ConfigEntry<float> CaptainFov, CaptainHeightM;
        internal static ConfigEntry<string> TerrainSurvey;
        internal static ConfigEntry<float> PenetrationFactor, StuckHull, ThroughHull, GrapeHull, RocketFireChance, FireshipAiLightM;
        static string _logPath;

        private void Awake()
        {
            L = Logger;
            BattleRangeM = Config.Bind("Tactics", "BattleRangeM", 300f, "Range she tries to keep from the enemy, abeam, once alongside (metres).");
            ApproachRangeM = Config.Bind("Tactics", "ApproachRangeM", 1200f, "Inside this range she steers to bring the enemy abeam on the side of the battery; outside it she steers to come up alongside.");
            AiSearchNm = Config.Bind("Tactics", "AiSearchNm", 15f, "An AI ship (weapons free) goes for the nearest known enemy ship within this range (nautical miles).");
            DoubleShotM = Config.Bind("Ammunition", "DoubleShotM", 350f, "AI: double shot under this range (metres).");
            ChainShotM = Config.Bind("Ammunition", "ChainShotM", 600f, "AI: chain shot against a ship under sail between DoubleShotM and this range (metres).");
            ChainChance = Config.Bind("Ammunition", "ChainChance", 0.5f, "AI: chance that a captain prefers chain shot (crippling the enemy's rig) against a given ship under sail.");
            FireChance = Config.Bind("Fire", "FireChance", 0.06f, "Share of the game's fire rolls on a hit that a round shot keeps (the game gives every projectile hit 20%: 0.06 -> about 1 hit in 80 starts a fire).");
            StrikeThreshold = Config.Bind("Surrender", "StrikeThreshold", 0.25f, "AI ships: the morale score (0.6 hull damage + men down + 0.12 per mast lost + raked/fire/magazine) above which a broadside received may make her strike; chance = 1.2 x (score - threshold), at most 50%.");
            MagazineFireMinutes = Config.Bind("Fire", "MagazineFireMinutes", 3f, "A severe fire left burning this long (game minutes) begins to threaten the magazine.");
            MagazineChance = Config.Bind("Fire", "MagazineChance", 0.06f, "Chance, every 30 game seconds while the magazine is threatened, that the fire reaches the powder.");
            GrapeMen = Config.Bind("Ammunition", "GrapeMen", 7f, "Grape shot: men killed and wounded by one hit of an 18-pounder (scaled with the square root of the calibre; x raking factor).");
            GrapeShotM = Config.Bind("Ammunition", "GrapeShotM", 300f, "AI: grape shot is loaded under this range (metres).");
            PenetrationOn = Config.Bind("Penetration", "On", true, "0.5.2: round shot is judged against the thickness of her side: stuck in the timbers, through, or through and through a small hull; the hull takes a fraction of the game's damage, her people the splinters.");
            PenetrationFactor = Config.Bind("Penetration", "Factor", 1.0f, "Scales the oak a ball goes through (1 = the period figures: 32-pdr 42 in at 100 yd, 31.5 in at 400 yd).");
            StuckHull = Config.Bind("Penetration", "StuckHull", 0.08f, "Hull damage (fraction of the game's) of a ball that sticks in her side.");
            ThroughHull = Config.Bind("Penetration", "ThroughHull", 0.35f, "Hull damage (fraction of the game's) of a ball that goes through her side; through and through a small hull it grows with how much the ball outclasses her, up to 1.2.");
            GrapeHull = Config.Bind("Penetration", "GrapeHull", 0.03f, "Hull damage (fraction of the game's) of grape and canister.");
            RocketFireChance = Config.Bind("Penetration", "RocketFireChance", 0.4f, "Chance that a Congreve rocket hitting a ship or a building sets it afire (on top of the game's own roll).");
            FireshipAiLightM = Config.Bind("Fireships", "AiLightM", 300f, "0.5.4: an AI fireship lights her train when the nearest enemy is this close (metres; a fifth more when she has the wind of her, a fifth less when not), and almost dead ahead.");
            GrapeChance = Config.Bind("Ammunition", "GrapeChance", 0.4f, "AI: chance that a captain fires grape at close range instead of double shot (chosen once per enemy).");
            ChainRigFactor = Config.Bind("Ammunition", "ChainRigFactor", 5f, "Chain shot: damage to masts, yards and sails, times that of a ball of the same power.");
            SternRakeFactor = Config.Bind("Raking", "SternRakeFactor", 3f, "Damage of a hit that comes in over the stern, along her length (the stern is her weakest part, and the shot sweeps every deck).");
            BowRakeFactor = Config.Bind("Raking", "BowRakeFactor", 2f, "Damage of a hit that comes in over the bow, along her length.");
            RakeArcDeg = Config.Bind("Raking", "ArcDeg", 20f, "A shot within this many degrees of her fore-and-aft line rakes her.");
            RangeEstimateError = Config.Bind("Gunnery", "RangeEstimateError", 0.2f, "The range is judged by eye, once per broadside of a deck: error (one sigma) as a share of the range. All the guns of that broadside go over, or fall short, together.");
            LayErrorDeg = Config.Bind("Gunnery", "LayErrorDeg", 0.8f, "Elevation error of each gun (one sigma, degrees): firing on the roll. The miss up or down grows with the range.");
            TrainErrorDeg = Config.Bind("Gunnery", "TrainErrorDeg", 1.0f, "Training error of each gun (one sigma, degrees): guns trained with handspikes, the ship yawing.");
            VolleyGapS = Config.Bind("Gunnery", "VolleyGapS", 8f, "A pause longer than this (seconds) between two shots of a battery starts a new broadside, with a new guess of the range.");
            HistoricalBallistics = Config.Bind("Gunnery", "HistoricalBallistics", true, "Trajectories of the broadside rounds from the period range tables (32-pdr: point blank 400 yd, 1 deg 820, 2 deg 1,200, 3 deg 1,500; 1,600 ft/s), by calibre, in place of their ini. Read when a round is first used.");
            MuzzleVelocityFactor = Config.Bind("Gunnery", "MuzzleVelocityFactor", 1f, "Muzzle velocity of the broadside rounds, times that of the tables (or of their ini): lower is a more curved trajectory (reduced charges).");
            ReachFactor = Config.Bind("Gunnery", "ReachFactor", 1f, "Greatest reach of the broadside rounds (at the best elevation), times that of the tables (or of their ini): lower is more drag.");
            MortarElevationDeg = Config.Bind("Mortars", "ElevationDeg", 45f, "Sea mortars were bedded at a fixed elevation (45 degrees) and the range was given by the powder charge.");
            MortarGravity = Config.Bind("Mortars", "Gravity", 7.77f, "Fits the period practice table (Falconer 1780, 13-inch sea mortar): range = gravity / 2 x flight time squared - 612 yd in 12 s, 2,057 yd in 22 s, 3,821 yd in 30 s (m/s2).");
            MortarMinRangeM = Config.Bind("Mortars", "MinRangeM", 560f, "Range with the least charge (3 lb for the 13-inch: 612 yd); no shot inside it (metres).");
            MortarRangeEstimate = Config.Bind("Mortars", "RangeEstimate", 0.10f, "Error of the first estimate of the range (one sigma, share of the range), before any shell has been watched falling.");
            MortarCorrection = Config.Bind("Mortars", "Correction", 0.6f, "After each shell the officer corrects his charge: what is left of the range error (0.6: 10% becomes 6%, 3.6%, 2.2%...). Only against a target that keeps still.");
            MortarRerangeM = Config.Bind("Mortars", "RerangeM", 60f, "If the target or the mortar moves more than this since the range was judged, it is judged anew (metres).");
            MortarRangeScatter = Config.Bind("Mortars", "RangeScatter", 0.04f, "Scatter of each shell along the line of fire (one sigma, share of the range): powder, wad, windage, bedding.");
            MortarTrainErrorDeg = Config.Bind("Mortars", "TrainErrorDeg", 1.0f, "Scatter of each shell across the line of fire (one sigma, degrees): the bed and the ship swinging to her spring.");
            MortarUnderWayFactor = Config.Bind("Mortars", "UnderWayFactor", 0.5f, "Scatter grows by this much per knot of the bomb vessel's speed above half a knot (they fired at anchor).");
            MortarLeadError = Config.Bind("Mortars", "LeadError", 0.5f, "Against a moving target the shell lands off by this share (one sigma) of the distance she sails during the flight.");
            MortarEarlyBurst = Config.Bind("Mortars", "EarlyBurst", 0.15f, "Share of shells whose fuse, cut too short, bursts them in the air on their way down: harmless.");
            ShellMen = Config.Bind("Mortars", "ShellMen", 6f, "Men killed and wounded by a 13-inch shell bursting aboard (scaled with the bore to the power 1.5).");
            CarcassFireChance = Config.Bind("Mortars", "CarcassFireChance", 0.8f, "Chance that a carcass hitting a ship sets her on fire (besides the game's own roll).");
            HotShotFireChance = Config.Bind("Fire", "HotShotFireChance", 0.35f, "Chance that a red-hot shot (rounds named *_hot_*, shore batteries with a furnace) sets a ship on fire (besides the game's own roll).");
            PrizeCourtOn = Config.Bind("Campaign", "PrizeCourt", true, "Task Force Mode campaigns: an enemy ship marked to join the task force joins only if she was taken (struck or carried by boarding); a ship of the player's taken by the enemy is lost.");
            PrizeColours = Config.Bind("Campaign", "PrizeColours", true, "A prize kept in the task force flies the colours of her new owner (those of most of the player's ships) in the next missions.");
            NoModernTowns = Config.Bind("Scenery", "NoModernTowns", true, "In a mission with sailing ships, the game's modern towns grown from the terrain (city autogen) are hidden: no blocks of flats in 1759.");
            CaptainViewOn = Config.Bind("View", "CaptainView", true, "Optical view key (Z) on a sailing ship: first the captain's own eyes, standing on the quarterdeck, without any mask; the mouse wheel then takes up the telescope. Off: the telescope at once.");
            CaptainFov = Config.Bind("View", "CaptainFov", 55f, "Field of view of the captain's eyes (vertical, degrees).");
            CaptainHeightM = Config.Bind("View", "CaptainHeightM", 0f, "Raises (or lowers) the captain's eyes from their usual place (metres).");
            CaptainTurnsWithShip = Config.Bind("View", "CaptainTurnsWithShip", true, "The captain's view turns with the ship, as for a man standing on her deck. Off: it keeps its compass bearing, as the telescope does.");
            Verbose = Config.Bind("Debug", "VerboseLog", true, "Writes the tactics of every ship to BepInEx/Broadside.log every 10 s.");
            KeyWatchOn = Config.Bind("Debug", "KeyWatch", false, "Logs every press of the optical view key and of Esc, with the state of the game's key reader.");
            TerrainSurvey = Config.Bind("Debug", "TerrainSurvey", "", "For mission makers: \"lat,lon,halfSideNm,stepArcSec;...\" - 15 s into a mission the terrain heights the game uses there are written to BepInEx/terrain_<lat>_<lon>.csv (metres, rows north to south). Empty: off.");
            _logPath = Path.Combine(Paths.BepInExRootPath, "Broadside.log");
            try { File.WriteAllText(_logPath, $"{Name} {Version} {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"); } catch { }
            H = new Harmony(Guid);
            Patches.Install(H);
            Weapons.Install(H);
            Spyglass.Install(H);
            CaptainView.Install(H);
            KeyWatch.Install(H);
            Gunnery.Install(H);
            Mortar.Install(H);
            CloseAction.Install(H);
            PrizeCourt.Install(H);
            Fireship.Install(H);
            var go = new GameObject("Broadside_Runner"); DontDestroyOnLoad(go); go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Runner>();
            L.LogWarning(Name + " " + Version + " loaded");
        }

        internal static void Log(string s)
        {
            try { File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] {s}\n"); } catch { }
        }
    }
}

namespace Broadside
{
    /// <summary>Entry point when loaded from the Workshop by Anchor Chain.</summary>
    [AnchorChain.ACPlugin(Plugin.Guid, Plugin.Name, Plugin.Version)]
    public class AnchorChainEntry : AnchorChain.IAnchorChainMod
    {
        public void TriggerEntryPoint()
        {
            var mgr = BepInEx.Bootstrap.Chainloader.ManagerObject;
            if (mgr == null) { Debug.LogWarning("[Broadside] BepInEx manager object not found; not started."); return; }
            if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(Plugin.Guid) || mgr.GetComponent<Plugin>() != null)
            { Debug.LogWarning("[Broadside] already loaded (a copy is also in BepInEx/plugins); keep only one copy."); return; }
            mgr.AddComponent<Plugin>();
        }
    }
}
