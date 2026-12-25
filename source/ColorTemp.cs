using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Luma
{
    public partial class DisplayManager
    {
        private static double[] kelvinBase;

        // ------------------------------------------------------------------
        // Software control: gamma ramp (brightness when no DDC + color temp)
        // ------------------------------------------------------------------
        private static readonly object gammaCacheLock = new object();
        private static readonly Dictionary<long, ushort[]> gammaCache = new Dictionary<long, ushort[]>();

        public static void ApplyGamma(DisplayInfo m)
        {
            if (m.Dc == IntPtr.Zero)
            {
                m.GammaOk = false;
                return;
            }
            // Brightness factor 0.08 .. 1.0 for software dimming; neutral when DDC drives brightness.
            int bright = ClampPct(m.Brightness);
            bool neutral = m.UseDdcBrightness || m.NeutralGammaBrightness;
            int warmth = m.Warmth;
            long key = ((long)bright << 40) | ((long)(warmth & 0xFFFF) << 8) | (neutral ? 1L : 0L);
            ushort[] ramp;
            lock (gammaCacheLock) { gammaCache.TryGetValue(key, out ramp); }
            if (ramp == null)
            {
                ramp = BuildGammaRamp(bright, neutral, warmth);
                lock (gammaCacheLock)
                {
                    if (gammaCache.Count >= 128) gammaCache.Clear();
                    gammaCache[key] = ramp;
                }
            }
            // The cached ramp is shared and never mutated, SetDeviceGammaRamp only reads it.
            bool ok = false;
            try { ok = Native.SetDeviceGammaRamp(m.Dc, ramp); }
            catch { ok = false; }
            m.GammaOk = ok;
        }

        private static ushort[] BuildGammaRamp(int bright, bool neutral, int warmth)
        {
            double b = neutral ? 1.0 : (0.08 + 0.92 * (bright / 100.0));
            double[] mul = KelvinMultipliers(warmth);
            ushort[] ramp = new ushort[768];
            for (int ch = 0; ch < 3; ch++)
            {
                // Windows validates that every channel's maximum is >= 0x8000 (50%).
                // Linear scaling therefore only works down to 50%; below that we keep the
                // channel ceiling at 50% and bend the midtones with a power curve so the
                // perceived dimming still follows the slider smoothly.
                double gain = b * mul[ch];
                if (gain > 1.0) gain = 1.0;
                if (gain < 0.001) gain = 0.001;
                double top = Math.Max(0.5, gain);
                double exp;
                if (top >= 0.9999) exp = 1.0;
                else exp = Math.Log(gain) / Math.Log(top);
                if (exp < 1.0) exp = 1.0;
                int off = ch * 256;
                for (int i = 0; i < 256; i++)
                {
                    double v = i / 255.0;
                    double o = exp == 1.0 ? top * v : top * Math.Pow(v, exp);
                    ramp[off + i] = (ushort)Math.Round(o * 65535.0);
                }
            }
            return ramp;
        }

        public void RestoreNeutral()
        {
            ushort[] ramp = new ushort[768];
            for (int ch = 0; ch < 3; ch++)
            {
                for (int i = 0; i < 256; i++) ramp[ch * 256 + i] = (ushort)(i * 257);
            }
            foreach (DisplayInfo m in Monitors)
            {
                if (m.Dc == IntPtr.Zero) continue;
                try { Native.SetDeviceGammaRamp(m.Dc, ramp); }
                catch { }
            }
        }

        /// <summary>Approximate colour temperature for a warmth value 0..100 (0 = 6500K, 100 = 2700K).</summary>
        public static double KelvinRaw(int warmth)
        {
            int w = ClampPct(warmth);
            return 6500.0 - 38.0 * w;
        }

        public static int KelvinDisplay(int warmth)
        {
            return (int)Math.Round(KelvinRaw(warmth) / 100.0) * 100;
        }

        public static double[] KelvinMultipliers(int warmth)
        {
            int w = ClampPct(warmth);
            if (w <= 0) return new double[] { 1.0, 1.0, 1.0 };
            if (kelvinBase == null) kelvinBase = KelvinRgb(6500.0);
            double[] k = KelvinRgb(KelvinRaw(w));
            double[] mul = new double[3];
            for (int ch = 0; ch < 3; ch++)
            {
                double v = k[ch] / kelvinBase[ch];
                if (v < 0) v = 0;
                if (v > 1) v = 1;
                mul[ch] = v;
            }
            return mul;
        }

        // Tanner Helland's kelvin -> RGB approximation.
        private static double[] KelvinRgb(double kelvin)
        {
            double t = kelvin / 100.0;
            double r, g, b;
            if (t <= 66)
            {
                r = 255;
                g = 99.4708025861 * Math.Log(t) - 161.1195681661;
                b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            }
            else
            {
                r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);
                g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
                b = 255;
            }
            return new double[] { Clamp255(r), Clamp255(g), Clamp255(b) };
        }

        private static double Clamp255(double v)
        {
            if (v < 0) return 0;
            if (255 < v) return 255;
            return v;
        }
    }
}
