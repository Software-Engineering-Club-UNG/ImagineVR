using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ImagineVR
{
    /// <summary>What the wearer can do about it. A screen has one button or picture for each, and offers them in the order in which they are given.</summary>
    public enum NextStep
    {
        /// <summary>The same once more: `MacLink.Again`.</summary>
        Again,
        /// <summary>Type the code that the Mac shows now: `MacLink.Type`.</summary>
        TypeCode,
        /// <summary>Scan the QR code on the Mac: `MacLink.Scan`.</summary>
        ScanQr,
        /// <summary>Choose from the list of computers nearby.</summary>
        Nearby,
        /// <summary>Open pairing on the Mac.</summary>
        OpenPairing,
        /// <summary>Open ImagineVR on the Mac, and its door to headsets.</summary>
        OpenOnMac,
        /// <summary>Have both on the same Wi-Fi, and none for guests, which keeps devices apart.</summary>
        SameNetwork,
        /// <summary>The Mac's Wi-Fi or its firewall keeps the headset out: let ImagineVR take connections, in the Mac's settings.</summary>
        AllowOnMac,
        /// <summary>Pair with it by its code, as with one that was never seen: `MacLink.PairAnew`.</summary>
        PairAnew,
        UpdateHeadset, UpdateMac,
        /// <summary>It goes on by itself in `MacLink.SecondsLeft`.</summary>
        Wait,
        WearIt, LookAround,
        /// <summary>Close this app and open it again.</summary>
        Restart,
        /// <summary>Back to the wearer's own place.</summary>
        GoHome
    }

    /// <summary>
    /// What went wrong between the headset and the Mac, so that a screen can say it and what to do next (docs/hosted-play.md, "Codes", and #312). `Code` is the
    /// Mac's or one of the headset's own, which are the first two groups below. It says what was seen and never guesses at a router.
    /// </summary>
    public sealed class Trouble
    {
        public readonly string Code, Message;
        public readonly NextStep[] Steps;
        /// <summary>For two that don't fit together: the build of each. Null otherwise.</summary>
        public string MacBuild, HeadsetBuild;

        Trouble(string code, string message, params NextStep[] steps) { Code = code; Message = message; Steps = steps; }

        const string Fault = "Something went wrong between the headset and the Mac.", Fit = "Install the matching app and headset build.", Unknown = "This Mac doesn't know this headset any more. Pair again.";

        static readonly Dictionary<string, Trouble> All = new Dictionary<string, Trouble>();

        static void Is(string code, string message, params NextStep[] steps) { All[code] = new Trouble(code, message, steps); }

        static Trouble()
        {
            // finding one, and getting there
            Is("no_network", "This headset isn't on a Wi-Fi network.", NextStep.SameNetwork, NextStep.Again);
            Is("cannot_search", "This headset can't look for computers on this network. The QR code on the Mac works without that.", NextStep.ScanQr);
            Is("none_found", "No Mac has answered yet. Open ImagineVR on the Mac and choose to play there, or scan the QR code that it shows.", NextStep.OpenOnMac, NextStep.SameNetwork, NextStep.ScanQr);
            Is("unreachable", "Your headset can't reach this Mac. Both have to be on the same Wi-Fi, and not on one for guests.", NextStep.SameNetwork, NextStep.AllowOnMac, NextStep.Again);
            Is("unreachable_qr", "The code worked. Your headset can't reach this Mac.", NextStep.SameNetwork, NextStep.AllowOnMac, NextStep.Again);      // and never: scan it again
            Is("nobody_there", "The Mac is there, but ImagineVR on it isn't open to a headset.", NextStep.OpenOnMac, NextStep.Again);
            Is("not_allowed", "The headset doesn't let this app use the network.", NextStep.Restart);
            Is("not_a_mac", "What answers there isn't ImagineVR.", NextStep.ScanQr, NextStep.Nearby);
            Is("another_mac", "This computer's identity has changed. Pair again to continue.", NextStep.PairAnew);
            Is("wrong_host", "What answered isn't the Mac that shows this code. Nothing was sent to it.", NextStep.SameNetwork, NextStep.ScanQr);
            Is("two_macs", "Two different computers have answered at this address. Close ImagineVR on the headset, open it again and scan the QR code.", NextStep.Restart, NextStep.ScanQr);
            Is("cut_off", "The Mac is there, but the connection breaks off before it stands.", NextStep.Again, NextStep.AllowOnMac);
            Is("bad_qr", "That isn't an ImagineVR code. Look at the one that the Mac shows.", NextStep.ScanQr, NextStep.Nearby);
            // this device, by what has to be tried first (docs/hosted-play.md): 5, 1, 2, 7
            Is("no_crypto", "This headset gets the sums wrong that keep a connection safe, so it makes none.", NextStep.Restart, NextStep.UpdateHeadset);
            Is("socket_failed", "This headset can't open a connection in this version of the app.", NextStep.Restart, NextStep.UpdateHeadset);
            Is("tls_failed", "This headset can't make a secure connection in this version of the app.", NextStep.Restart, NextStep.UpdateHeadset);
            Is("websocket_failed", "The connection to the Mac is secure, but this version of the app can't talk over it.", NextStep.Restart, NextStep.UpdateHeadset);
            Is("spare_failed", "Neither of the two ways to talk to the Mac works on this headset in this version of the app.", NextStep.Restart, NextStep.UpdateHeadset);
            Is("no_spare", "This headset has to talk to the Mac in another way, and the app on the Mac can't do that yet.", NextStep.UpdateMac, NextStep.Restart);
            Is("cannot_keep", "This headset couldn't write that down, so it has to pair again next time.", NextStep.Again);
            Is("world_broken", "The world didn't get here whole. Try again.", NextStep.Again);
            // the Mac's
            Is("wrong_version", Fit, NextStep.UpdateHeadset, NextStep.UpdateMac);
            Is("wrong_catalog", Fit, NextStep.UpdateHeadset, NextStep.UpdateMac);
            Is("lacks", Fit, NextStep.UpdateHeadset);
            Is("not_pairing", "Open pairing on the Mac.", NextStep.OpenPairing, NextStep.Again);
            Is("wrong_code", "That code wasn't right. Look at the Mac for a new one.", NextStep.TypeCode, NextStep.ScanQr);
            Is("wrong_proof", "Show a new code on the Mac.", NextStep.ScanQr);
            Is("expired", "Show a new code on the Mac.", NextStep.ScanQr);
            Is("wait", "There were too many wrong codes. Wait a little, or scan the QR code.", NextStep.Wait, NextStep.ScanQr);
            Is("busy", "Somebody else is pairing just now. Try again in a moment.", NextStep.Wait, NextStep.ScanQr);
            Is("unknown_device", Unknown, NextStep.PairAnew, NextStep.ScanQr);
            Is("forgotten", Unknown, NextStep.PairAnew, NextStep.ScanQr);
            Is("occupied", "Someone else is playing on this Mac.", NextStep.Again, NextStep.GoHome);
            Is("replaced", "This headset has connected again.");
            Is("left", "You left the world on the Mac.", NextStep.GoHome);
            Is("ended", "The Mac ended the session.", NextStep.GoHome);
            Is("world_gone", "The world on the Mac was closed.", NextStep.GoHome);
            Is("stopping", "ImagineVR on the Mac is closing.", NextStep.GoHome);
            Is("too_late", "The Mac waited a minute and closed the room.", NextStep.Again, NextStep.GoHome);
            Is("silent", "The headset and the Mac have lost each other.", NextStep.Again);
            foreach (string code in new[] { "too_long", "too_many", "too_fast", "out_of_order", "not_understood" }) Is(code, Fault, NextStep.Again);
            Is("not_ready", "Put the headset on first.", NextStep.WearIt);
            Is("not_tracked", "The headset doesn't know where it is. Look around for a moment.", NextStep.LookAround);
            Is("world_not_ready", "The world on the Mac isn't ready yet.", NextStep.Again);
            Is("too_slow", "The world didn't get here in time. Try again.", NextStep.Again);
            Is("too_big", "This world is too big to be sent to the headset.", NextStep.GoHome);
            Is("not_now", "That can't be done just now.", NextStep.Again);
            Is("not_saved", "The Mac couldn't write that down. Look whether its disk is full, then try again.", NextStep.Again);
        }

        /// <summary>Every code that there are words for.</summary>
        public static IEnumerable<string> Codes => All.Keys;

        /// <summary>What a Mac that is newer than this app says comes with a sentence of its own.</summary>
        public static Trouble Of(string code, string message = null)
        {
            if (code == null) return null;
            return All.TryGetValue(code, out Trouble known) ? known : new Trouble(code, string.IsNullOrEmpty(message) ? Fault : Sentence(message), NextStep.Again);
        }

        /// <summary>It is shown as it is, and by a text that reads what stands between angle brackets as orders.</summary>
        static string Sentence(string said)
        {
            string plain = Regex.Replace(said, @"[<>\p{C}]", " ");
            return plain.Length <= 200 ? plain : plain.Substring(0, 200);
        }

        /// <summary>Two builds that don't fit together. `update` is which of them is the older, as the Mac says, or null if nobody can tell.</summary>
        public static Trouble Builds(string code, string mac, string headset, string update)
        {
            Trouble known = Of(code);
            NextStep[] steps = update == "headset" ? new[] { NextStep.UpdateHeadset } : update == "mac" ? new[] { NextStep.UpdateMac } : new[] { NextStep.UpdateHeadset, NextStep.UpdateMac };
            return new Trouble(code, known.Message, steps) { MacBuild = mac, HeadsetBuild = headset };
        }
    }
}
