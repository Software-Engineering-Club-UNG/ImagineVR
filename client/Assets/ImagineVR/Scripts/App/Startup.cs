using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What a run of the app is. It is decided once, before anything is made, and does not change.</summary>
    public enum Role
    {
        /// <summary>Somebody plays here: in a headset, with Play in the editor, and at a desk if that is asked for.</summary>
        Player,
        /// <summary>Nobody is here and pictures are taken (SnapshotRunner).</summary>
        Pictures,
        /// <summary>The app on the Mac when somebody opens it. It hosts, and whoever plays has a headset on (HostApp).</summary>
        Host,
        /// <summary>The beta headset's choice of a Mac or standalone play.</summary>
        QuestLobby
    }

    /// <summary>
    /// The one thing in the scene. It says what this run is and makes the app for that and no other, so that a host has
    /// nothing of a player about it that would have to be switched off: no body, hands, microphone, saves or keys to play with.
    /// </summary>
    public sealed class Startup : MonoBehaviour
    {
        /// <summary>Given on the command line it opens the player at a desk, for a developer, where the app is otherwise the host.</summary>
        public const string AsPlayer = "-imaginePlayer";

        /// <summary>What this run is. (Only a test sets it.)</summary>
        public static Role Role { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void Decide() { Role = Of(Application.platform, SnapshotRunner.Asked, Environment.GetCommandLineArgs(), Application.identifier.EndsWith(".beta", StringComparison.Ordinal)); }

        /// <summary>Only the Mac's is a host so far: a Windows build opens as the player, as it did.</summary>
        public static Role Of(RuntimePlatform platform, bool pictures, string[] arguments, bool beta = false)
        {
            if (pictures) return Role.Pictures;
            if (platform == RuntimePlatform.Android && beta) return Role.QuestLobby;
            return platform == RuntimePlatform.OSXPlayer && Array.IndexOf(arguments, AsPlayer) < 0 ? Role.Host : Role.Player;
        }

        void Awake()
        {
            if (Role == Role.QuestLobby) { gameObject.AddComponent<QuestLobby>(); return; }
            if (Role == Role.Host) { gameObject.AddComponent<HostApp>(); return; }
            if (Role == Role.Pictures && SnapshotRunner.OfHost) return;     // it opens its own, one after the other
            WholeScreen();
            gameObject.AddComponent<ImagineApp>();
        }

        /// <summary>
        /// The window that the project asks for is the host's (HostApp.FirstWindow). A player at a desk has the whole screen, as before,
        /// unless the command line says otherwise.
        /// </summary>
        static void WholeScreen()
        {
#if UNITY_STANDALONE && !UNITY_EDITOR
            if (Application.isBatchMode || Array.Exists(Environment.GetCommandLineArgs(), each => each.StartsWith("-screen-"))) return;
            Screen.SetResolution(Display.main.systemWidth, Display.main.systemHeight, FullScreenMode.FullScreenWindow);
#endif
        }
    }
}
