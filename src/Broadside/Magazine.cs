using System;
using SeaPower;
using UnityEngine;

namespace Broadside
{
    /// <summary>
    /// The powder magazine. A severe fire left burning works its way down: after MagazineFireMinutes the hands are warned
    /// ("the fire is spreading toward the magazine"), and from then, every 30 seconds, MagazineChance that it reaches the
    /// powder - and the ship blows up, like L'Orient at the Nile: a huge explosion that damages everything close alongside,
    /// her crew lost, the wreck going down. The magazine can be flooded (menu; an AI captain may order it): the danger is
    /// gone, and so is the powder of the guns.
    /// Unit ini, [Particles]: MagazineExplosionEffect=... (default the game's ammunition ship explosion).
    /// </summary>
    internal partial class Ship
    {
        double _severeSince = -1, _nextMagRoll; bool _magWarned, _blown;
        public bool MagazineFlooded;
        public bool MagazineThreatened => _magWarned && !MagazineFlooded && !_blown;

        void MagazineWatch(double now)
        {
            if (_blown || MagazineFlooded) return;
            bool severe = false;
            try { foreach (var sc in V.Compartments._systemCompartments) if (sc.FireState == DamageValues.FireType.Severe) { severe = true; break; } } catch { }
            if (!severe)
            {
                if (_magWarned) Ui.Alert(V, $"{Name}: the fire is under control, the magazine is safe");
                _severeSince = -1; _magWarned = false; return;
            }
            if (_severeSince < 0) _severeSince = now;
            double min = (now - _severeSince) / 60.0, lim = Plugin.MagazineFireMinutes.Value;
            if (!_magWarned && min >= 0.6 * lim)
            {
                _magWarned = true;
                Ui.Alert(V, $"{Name}: the fire is spreading toward the magazine!");
                Plugin.Log($"{Name}: severe fire for {min:0.0} min, the magazine is threatened");
                if (!IsPlayer && UnityEngine.Random.value < 0.6f) FloodMagazine("her captain orders the magazine flooded");
            }
            if (min < lim || now < _nextMagRoll) return;
            _nextMagRoll = now + 30.0;
            if (UnityEngine.Random.value < Plugin.MagazineChance.Value) BlowUp();
        }

        public void FloodMagazine(string why)
        {
            if (MagazineFlooded || _blown) return;
            MagazineFlooded = true;
            foreach (var b in Bats)
            {
                try
                {
                    var mag = b.W._vwp._associatedMagazine; if (mag == null) continue;
                    foreach (var a in mag._ammunitionList) { string n = a?._ap?._ammunitionFileName; if (n != null) mag.setAmmunitionCount(n, 0); }
                }
                catch { }
            }
            Ui.Alert(V, $"{Name}: magazine flooded ({why}): only the rounds already at the guns are left");
            Plugin.Log($"{Name}: magazine flooded ({why})");
        }

        void BlowUp()
        {
            _blown = true;
            var tr = ((Component)V).transform; Vector3 pos = tr.position + tr.up * (2f * Constants.METER_TO_UNITY);
            Plugin.Log($"{Name}: THE FIRE HAS REACHED THE MAGAZINE - she blows up");
            Ui.Alert(V, $"{Name} has blown up: the fire reached her magazine!");
            try
            {
                var ini = V._obp?.Simple?._ini;
                Effect fx = ini != null ? new Effect(ini, "Particles", "MagazineExplosionEffect") : null;
                if (fx == null || !fx._isAvailable)
                {
                    fx = new Effect(ini, "Particles", "MagazineExplosionEffect_");          // empty: fall back to the game's
                    fx._singleEffect = Singleton<ResourceLoader>.Instance.getGameObjectResource("effects/explosions/emitters/Ammo_ship_explosion_1", suppressError: true);
                    fx._isAvailable = fx._singleEffect != null;
                }
                if (fx._isAvailable) Singleton<EffectsManager>.Instance.spawnEffect(new EffectParameters(fx, pos, true, 1f));
            }
            catch (Exception e) { Plugin.Log("magazine effect: " + e.Message); }
            try
            {
                var ap = new AmmunitionParameters { _addFire = 3, _impactSizeUnity = 80f * Constants.METER_TO_UNITY, _impactSize = AmmunitionParameters.ImpactSize.VeryLarge,
                                                    _penetration = AmmunitionParameters.Penetration.Always, _warheadPower = 40f };
                var bz = new Blastzone(ap, pos, Vector3.zero, V) { _isSecondaryExplosion = true };
                bz.CreateExplosion();
            }
            catch (Exception e) { Plugin.Log("magazine blast: " + e.Message); }
            SailLink.CrewHit(V, 100000, "magazine explosion");
            try { V.Compartments.Sink(Compartments.SinkFocus.All, maxFlood: true); } catch (Exception e) { Plugin.Log("magazine sink: " + e.Message); }
        }
    }
}
