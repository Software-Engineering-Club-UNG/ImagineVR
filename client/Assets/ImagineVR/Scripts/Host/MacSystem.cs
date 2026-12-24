using System;
using System.Runtime.InteropServices;

namespace ImagineVR
{
    /// <summary>
    /// The two things that the host asks of the Mac and that Unity has no word for. They are asked through the system's own libraries,
    /// which are there in every Mac app, so no plug-in is needed. Anywhere else nothing is asked, and the answer is no.
    /// </summary>
    public static class MacSystem
    {
        /// <summary>How many have asked to be let go on and have not been done with it.</summary>
        public static int GoingOn { get; private set; }

#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX && !UNITY_EDITOR
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Get(IntPtr of, IntPtr what);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Get(IntPtr of, IntPtr what, IntPtr with);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Get(IntPtr of, IntPtr what, string with);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Get(IntPtr of, IntPtr what, ulong with, IntPtr and);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] static extern bool Is(IntPtr of, IntPtr what);

        static IntPtr Of(string type, string one) => Get(objc_getClass(type), sel_registerName(one));      // (a message to nothing is answered with nothing)

        /// <summary>It asks every app for less motion (System Settings, Accessibility).</summary>
        public static bool ReducesMotion()
        {
            try { return Is(Of("NSWorkspace", "sharedWorkspace"), sel_registerName("accessibilityDisplayShouldReduceMotion")); }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { return false; }
        }

        /// <summary>NSActivityUserInitiatedAllowingIdleSystemSleep: the app isn't slowed down. The Mac may still go to sleep when nobody uses it.</summary>
        const ulong Undisturbed = 0x00EFFFFF;

        /// <summary>
        /// An app whose window is minimised is slowed down after half a minute (App Nap), to a third of its frames. This says that it has
        /// something to do for somebody. What it returns is for Rest.
        /// </summary>
        public static IntPtr GoOn(string why)
        {
            GoingOn++;
            try
            {
                IntPtr reason = Get(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), why);
                IntPtr activity = Get(Of("NSProcessInfo", "processInfo"), sel_registerName("beginActivityWithOptions:reason:"), Undisturbed, reason);
                return Get(activity, sel_registerName("retain"));
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { return IntPtr.Zero; }
        }

        public static void Rest(IntPtr activity)
        {
            GoingOn--;
            if (activity == IntPtr.Zero) return;
            Get(Of("NSProcessInfo", "processInfo"), sel_registerName("endActivity:"), activity);
            Get(activity, sel_registerName("release"));
        }
#else
        public static bool ReducesMotion() => false;
        public static IntPtr GoOn(string why) { GoingOn++; return IntPtr.Zero; }
        public static void Rest(IntPtr activity) { GoingOn--; }
#endif
    }
}
