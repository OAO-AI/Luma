using System;
using System.Collections.Generic;

namespace Luma
{
    public enum DdcSupport
    {
        Unknown,
        Supported,
        Unsupported
    }

    public class DisplayModeInfo
    {
        public int Width;
        public int Height;
        public int RefreshRate;
    }

    public class DisplayInfo : IDisposable
    {
        public int Index;
        public string DeviceName = "";   // \\.\DISPLAY1
        public string FriendlyName = "";
        public string Description = "";
        public int Width, Height;
        public int RefreshRate = 60;
        public int BitsPerPel = 32;
        public bool IsPrimary;
        public List<DisplayModeInfo> Modes = new List<DisplayModeInfo>();

        public IntPtr HMonitor = IntPtr.Zero;
        public IntPtr HPhysical = IntPtr.Zero;
        /// <summary>dxva2 的物理显示器句柄在当前系统上可能为 0；不能用 IntPtr.Zero 判断无效。</summary>
        public bool HasPhysical;
        internal Native.PHYSICAL_MONITOR[] PhysArr;
        public uint PhysCount;

        public IntPtr Dc = IntPtr.Zero;
        public bool GammaOk = true;

        // DDC/CI capability
        public bool DdcBrightness;
        public bool DdcContrast;
        public int DdcMaxB = 100;
        public int DdcMaxC = 100;
        public int HwBrightRaw;
        public int HwContrastRaw;
        public bool UseDdcBrightness;

        // DDC/CI capability knowledge: distinguishes "not supported" from "no response".
        public DdcSupport BrightnessSupport = DdcSupport.Unknown;
        public DdcSupport ContrastSupport = DdcSupport.Unknown;
        public int LastBrightDdcError;
        public int LastContrastDdcError;
        public int BrightFailStreak;
        public int ContrastFailStreak;
        public DateTime BrightRetryAt = DateTime.MinValue;
        public DateTime ContrastRetryAt = DateTime.MinValue;
        public bool Probing;
        /// <summary>误从 DDC 回退到软件模式时先保持 Gamma 亮度中性，等用户主动调亮度后再按软件映射压暗。</summary>
        public bool NeutralGammaBrightness;

        // Live values
        public int Brightness = 100;
        public int Contrast = 50;
        public int Warmth = 0;

        // State
        public bool StateReady;
        public bool UserTouched;
        public bool HasSaved;
        public bool SavedHasContrast;
        public bool PendingBright;
        public bool PendingContrast;

        public string Key { get { return DeviceName + "|" + FriendlyName; } }

        public void DisposeHandles()
        {
            try
            {
                if (PhysArr != null && PhysCount > 0) Native.DestroyPhysicalMonitors(PhysCount, PhysArr);
            }
            catch { }
            PhysArr = null;
            PhysCount = 0;
            HPhysical = IntPtr.Zero;
            HasPhysical = false;
            try
            {
                if (Dc != IntPtr.Zero) Native.DeleteDC(Dc);
            }
            catch { }
            Dc = IntPtr.Zero;
        }

        public void Dispose()
        {
            DisposeHandles();
        }
    }

    public class ProbeResult
    {
        public bool DdcB;
        public bool DdcC;
        public bool UnsupportedB;
        public bool UnsupportedC;
        public int ErrB;
        public int ErrC;
        public int AttemptsB;
        public int AttemptsC;
        public int MaxB;
        public int CurB;
        public int MaxC;
        public int CurC;
    }
}
