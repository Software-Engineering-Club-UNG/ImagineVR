using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ImagineVR
{
    /// <summary>
    /// Seconds since the app began, by a clock that goes on while the device sleeps, so that a headset that was asleep for ten minutes knows it.
    /// Unity's clock and .NET's stand still in sleep. Where the system has no such clock .NET's has to do.
    /// </summary>
    public static class HostedClock
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        const string C = "libc";
        const int GoesOn = 7;       // CLOCK_BOOTTIME
#else
        const string C = "/usr/lib/libSystem.dylib";
        const int GoesOn = 6;       // CLOCK_MONOTONIC, which on a Mac goes on in sleep
#endif

        [StructLayout(LayoutKind.Sequential)]
        struct Time { public IntPtr Seconds, Nanoseconds; }

        [DllImport(C)] static extern int clock_gettime(int clock, out Time time);

        static readonly Stopwatch Running = Stopwatch.StartNew();
        static readonly double? Began = Read();

        static double? Read()
        {
#if UNITY_ANDROID && !UNITY_EDITOR || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX && !UNITY_EDITOR
            try { if (clock_gettime(GoesOn, out Time time) == 0) return (long)time.Seconds + (long)time.Nanoseconds / 1e9; }
            catch (Exception) { /* there is none */ }
#endif
            return null;
        }

        public static double Now => Began.HasValue && Read() is double now ? now - Began.Value : Awake;

        /// <summary>The same without the time that the device slept: by this the system counts how long a connection has not been used.</summary>
        public static double Awake => Running.Elapsed.TotalSeconds;
    }
}
