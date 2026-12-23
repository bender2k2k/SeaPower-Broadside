// Broadside 0.5.5 - fireship arithmetic, with no Unity and no game types: the same file is compiled into Broadside
// and into the test bench (bs_cs/fsim), so what is simulated on the bench is what runs in the game.
// Plane coordinates in metres: x east, y north. Headings in degrees true, clockwise from north.
using System;
using System.Collections.Generic;

namespace Broadside
{
    internal interface IFireshipSpeed
    {
        /// <summary>Steady speed (kn) with all sail at this true wind angle; 0 inside the no-go zone.</summary>
        float Kn(float twaDeg);
        /// <summary>Rate of turn (deg/s) at this speed.</summary>
        float TurnDps(float kn);
    }

    internal struct P2
    {
        public double X, Y;
        public P2(double x, double y) { X = x; Y = y; }
        public static P2 operator +(P2 a, P2 b) => new P2(a.X + b.X, a.Y + b.Y);
        public static P2 operator -(P2 a, P2 b) => new P2(a.X - b.X, a.Y - b.Y);
        public static P2 operator *(P2 a, double k) => new P2(a.X * k, a.Y * k);
        public double Len => Math.Sqrt(X * X + Y * Y);
        public static P2 Dir(double hdgDeg) { double r = hdgDeg * Math.PI / 180.0; return new P2(Math.Sin(r), Math.Cos(r)); }
        public double Bearing => (Math.Atan2(X, Y) * 180.0 / Math.PI + 360.0) % 360.0;
    }

    /// <summary>The state of the run: where she is, where she heads, how fast.</summary>
    internal struct FsState
    {
        public P2 Pos; public double Hdg, Kn;
    }

    internal sealed class FsGuide
    {
        /// <summary>0 = not chosen yet, +1 = keep the wind on the starboard bow side (heading = wind + close), -1 = the other side.</summary>
        public int Side;
        public double Margin = 5.0;   // degrees off the close-hauled line, so she keeps her way
    }

    internal static class FireshipCalc
    {
        public const double KN = 0.514444;
        /// <summary>Time constant (s) of her speed: a ship gathers and loses way slowly.</summary>
        public const double TauS = 45.0;

        public static double Norm(double a) { a %= 360.0; return a < 0 ? a + 360.0 : a; }
        public static double Diff(double a, double b) { double d = Norm(a - b); return d > 180.0 ? d - 360.0 : d; }   // a - b in (-180, 180]
        public static double Twa(double hdg, double windFrom) => Math.Abs(Diff(hdg, windFrom));

        /// <summary>One second (or dt) of the run: turn toward the wanted heading, gather or lose way toward the polar speed.</summary>
        public static FsState Step(FsState s, double wantHdg, double windFrom, IFireshipSpeed m, double dt)
        {
            double rate = Math.Max(0.05, m.TurnDps((float)s.Kn));
            double d = Diff(wantHdg, s.Hdg), turn = Math.Max(-rate * dt, Math.Min(rate * dt, d));
            s.Hdg = Norm(s.Hdg + turn);
            double vt = m.Kn((float)Twa(s.Hdg, windFrom));
            s.Kn += (vt - s.Kn) * (1.0 - Math.Exp(-dt / TauS));
            if (s.Kn < 0) s.Kn = 0;
            s.Pos = s.Pos + P2.Dir(s.Hdg) * (s.Kn * KN * dt);
            return s;
        }

        /// <summary>Where she can be after t seconds on each heading (no-go headings: she luffs and loses her way):
        /// the "cardioid" drawn on the map before the order. n points, closed.</summary>
        public static List<P2> Isochrone(FsState s0, double windFrom, double closeDeg, IFireshipSpeed m, double t, int n = 72)
        {
            var pts = new List<P2>(n + 1);
            for (int i = 0; i < n; i++)
            {
                double hdg = 360.0 * i / n;
                var s = s0; double left = t;
                while (left > 0) { double dt = Math.Min(2.0, left); s = Step(s, hdg, windFrom, m, dt); left -= dt; }
                pts.Add(s.Pos);
            }
            pts.Add(pts[0]);
            return pts;
        }

        /// <summary>The heading the fireship steers for the aim point: straight at it, or as close to it as the wind allows,
        /// on the side chosen at the first need (a fireship does not tack: nobody is aboard to work her).</summary>
        public static double Steer(FsState s, P2 aim, double windFrom, double closeDeg, FsGuide g)
        {
            double brg = (aim - s.Pos).Bearing;
            double lim = closeDeg + g.Margin;
            if (Twa(brg, windFrom) >= lim) { return brg; }
            // the side she is already on: no going about through the wind (nobody aboard to work her round)
            if (g.Side == 0) g.Side = Diff(s.Hdg, windFrom) >= 0 ? 1 : -1;
            return Norm(windFrom + g.Side * lim);
        }

        /// <summary>The aim point on a moving target: where she will be when the fireship gets there (a few passes).</summary>
        /// <summary>True when the fireship is close enough to hook on (grapple) the target ship.</summary>
        public static bool Contact(P2 own, P2 tgt, double contactM) => (tgt - own).Len <= contactM;

        public static P2 Lead(FsState s, P2 tgt, P2 tgtVelMs, double ownKn)
        {
            double v = Math.Max(1.0, ownKn * KN);
            P2 aim = tgt;
            for (int i = 0; i < 4; i++) { double tt = (aim - s.Pos).Len / v; if (tt > 1800) tt = 1800; aim = tgt + tgtVelMs * tt; }
            return aim;
        }

        /// <summary>The run as it would go from now: positions every dt, and where she is at the two times (fire, explosion).
        /// The target moves on a straight line at its velocity.</summary>
        public static List<P2> Run(FsState s0, P2 tgt, P2 tgtVelMs, bool lead, double windFrom, double closeDeg, IFireshipSpeed m,
                                   double tFire, double tBlow, out P2 fireAt, out P2 blowAt, FsGuide g = null, double dt = 2.0,
                                   bool shipTarget = true, double contactM = 40.0)
        {
            g = g ?? new FsGuide();
            var g2 = new FsGuide { Side = g.Side, Margin = g.Margin };
            var pts = new List<P2> { s0.Pos };
            var s = s0; double t = 0; fireAt = s0.Pos; blowAt = s0.Pos; bool fired = tFire <= 0; bool hooked = false; P2 off = new P2(0, 0);
            if (fired) fireAt = s0.Pos;
            while (t < tBlow)
            {
                P2 tp = tgt + tgtVelMs * t;
                // grappled: she lies alongside her target and goes where it goes
                if (shipTarget && !hooked && (tp - s.Pos).Len <= contactM) { hooked = true; off = s.Pos - tp; }
                if (hooked)
                {
                    double hh = Math.Min(dt, tBlow - t);
                    if (!fired && t + hh >= tFire) hh = Math.Max(0.01, tFire - t);
                    t += hh; s.Pos = tgt + tgtVelMs * t + off; s.Kn = tgtVelMs.Len / KN;
                    if (!fired && t >= tFire - 1e-6) { fired = true; fireAt = s.Pos; }
                    pts.Add(s.Pos); continue;
                }
                P2 aim = lead ? Lead(s, tp, tgtVelMs, Math.Max(s.Kn, 3.0)) : tp;
                double want = Steer(s, aim, windFrom, closeDeg, g2);
                double h = Math.Min(dt, tBlow - t);
                if (!fired && t + h >= tFire) h = Math.Max(0.01, tFire - t);
                s = Step(s, want, windFrom, m, h); t += h;
                if (!fired && t >= tFire - 1e-6) { fired = true; fireAt = s.Pos; }
                pts.Add(s.Pos);
            }
            blowAt = s.Pos;
            return pts;
        }
    }
}
