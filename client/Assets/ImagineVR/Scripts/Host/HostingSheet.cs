using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>Opens the private room, displays the current invitation and manages remembered headsets.</summary>
    sealed class HostingSheet : HostSheet
    {
        const int PageSize = 3;
        readonly HostButton _open, _pair, _cancelPairing, _end, _close, _devices, _previous, _next, _back, _enlarge, _deleteResearch, _toReview, _toFeedback, _toExport, _toWatch;
        readonly HostButton[] _forget = new HostButton[PageSize];
        readonly TextMeshProUGUI _state, _network, _notice, _code, _asking;
        readonly Box _qrCard;
        readonly RawImage _qr;
        Texture2D _symbol;
        string _pattern;
        bool _large;
        readonly Dictionary<string, object>[] _deviceRows = new Dictionary<string, object>[PageSize];

        IReadOnlyList<object> _remembered = Array.Empty<object>();
        Dictionary<string, object> _room, _invitation;
        string _error, _forgetting, _researchNote;
        bool _busy, _reading, _openingPairing, _showDevices, _ending, _closing, _deletingResearch;
        int _page, _visit;
        float _poll, _expires;
        int _seconds = -1;

        public HostingSheet(HostScreens host) : base(host, HostPage.Hosting, "Host a session")
        {
            _state = Text("Room status", 23f, HostLook.Bright);
            _network = Text("Nearby discovery", 16f, HostLook.Dim);
            _notice = Text("Connection notice", 16f, HostLook.Yellow);
            _code = Text("Pairing code", 34f, HostLook.Bright);
            _asking = Text("Pending headset", 16f, HostLook.Text);
            _open = Button("Open to nearby headsets", 350f, () => Change("room/open", Room));
            _pair = Button("Pair a headset", 246f, OpenPairing);
            _cancelPairing = Button("Hide code", 190f, Hide);
            _end = Button("End session", 212f, End);
            _close = Button("Stop hosting", 212f, Close);
            _devices = Button("Remembered headsets", 260f, Devices);
            _previous = Button("Previous", 164f, () => _page--);
            _next = Button("Next", 164f, () => _page++);
            _back = Button("Back", 160f, Back);
            _enlarge = Button("Enlarge QR", 230f, () => _large = !_large);
            _deleteResearch = Button("Delete research", 220f, DeleteResearch);
            _toReview = Button("Review", 136f, () => Host.Go(HostPage.Review));
            _toFeedback = Button("Feedback", 148f, () => Host.Go(HostPage.Feedback));
            _toExport = Button("Export", 136f, () => Host.Go(HostPage.Export));
            _toWatch = Button("Live view", 144f, () => Host.Go(HostPage.Watch));
            for (int i = 0; i < _forget.Length; i++)
            {
                int row = i;
                _forget[i] = Button("Forget", Main, () => Forget(_deviceRows[row]), 42f);
            }

            Beside(("WATCHING ALONG", "Whoever wears the headset has to allow it: X, Watching & privacy, Watch on Mac. Then open Live view here."),
                ("FROM YOUR QUEST 3S", "Open Nearby computers, select this Mac and enter the six digits. Join the world on the headset when ready."),
                ("CONNECTION", "Use the same private Wi-Fi on both devices. If discovery is blocked, check Local Network permission for ImagineVR in Mac System Settings."));
            _qrCard = HostLook.Block(At, "Pairing QR", 696f, 16f, 428f, 474f, Pal.Hex("#0B0D12"));
            _qr = HostLook.Place(_qrCard.transform, "QR symbol", 0f, 20f, 0f, 0f).gameObject.AddComponent<RawImage>();
            _qr.raycastTarget = false;
            HostLook.Write(_qrCard.transform, "Scan guidance", 28f, 406f, 372f, 64f, 15f, HostLook.Text,
                "On the headset, choose Scan desktop QR. Keep both devices on the same network.", TextAlignmentOptions.Center);
            _qrCard.gameObject.SetActive(false);
        }

        public override void Opened()
        {
            base.Opened();
            _room = Service.HostedRoom;
            _error = null;
            _poll = 0f;
        }

        public override void Closed()
        {
            if (_invitation != null) Hide();
            _visit++;
            _invitation = null;
            ShowQr(null);
            _showDevices = _reading = _busy = _ending = _closing = _deletingResearch = false;
        }

        protected override void Move(float now)
        {
            if (!Service.Runs)
            {
                if (_room == null && _invitation == null) return;
                _room = _invitation = null;
                Again();
                return;
            }
            if (_seconds >= 0 && _seconds != Mathf.Max(0, Mathf.CeilToInt(_expires - now))) Again();
            if (_busy || _reading || now < _poll) return;
            _reading = true;
            _poll = now + 1f;
            int visit = _visit;
            Service.Hosting("room", false, null, room =>
            {
                if (_visit != visit) return;
                _reading = false;
                if (_busy) return;
                Room(room);
                if (_invitation == null || State != "waiting") return;
                _reading = true;
                Service.Hosting("pairing", false, null, answer =>
                {
                    if (_visit != visit) return;
                    _reading = false;
                    if (!_busy) Invitation(answer);
                });
            });
        }

        string State => _room.Text("state");
        static bool Seated(string state) => state == "connected" || state == "active" || state == "suspended" || state == "recovering" || state == "ending";

        void Room(ServiceAnswer answer)
        {
            if (answer.Good)
            {
                _room = answer.Said;
                if (State != "waiting") _invitation = null;
            }
            else
            {
                _room = _invitation = null;
                _error = answer.Message;
            }
            Again();
        }

        void Invitation(ServiceAnswer answer)
        {
            if (answer.Good)
            {
                _invitation = answer.Said;
                _expires = Host.Now + (float)(_invitation.Number("left_ms").GetValueOrDefault() / 1000);
                _seconds = -1;
            }
            else if (answer.Code != "not_pairing") _error = answer.Message;
            else _invitation = null;
            Again();
        }

        void Change(string route, Action<ServiceAnswer> then, Dictionary<string, object> body = null, bool post = true)
        {
            if (_busy || !Service.Runs) return;
            _busy = true;
            _error = null;
            int visit = _visit;
            Service.Hosting(route, post, body ?? (post ? new Dictionary<string, object>() : null), answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                then(answer);
                _poll = 0f;
                Again();
            });
        }

        void OpenPairing()
        {
            if (_busy || _openingPairing) return;
            _busy = _openingPairing = true;
            _error = null;
            int visit = _visit;
            Service.Hosting("pairing/open", true, null, answer =>
            {
                _openingPairing = false;
                if (_visit != visit)
                {
                    if (answer.Good) Hide();
                    return;
                }
                _busy = false;
                Invitation(answer);
            });
        }

        void Hide()
        {
            _invitation = null;
            Service.Hosting("pairing/close", true, null, _ => { });
            Again();
        }

        void Back()
        {
            if (_ending || _closing || _deletingResearch) { _ending = _closing = _deletingResearch = false; return; }
            if (_showDevices) { _showDevices = false; _forgetting = null; return; }
            Host.Back();
        }

        void DeleteResearch()
        {
            if (!_deletingResearch) { _deletingResearch = true; return; }
            _deletingResearch = false;
            _busy = true;
            _researchNote = null;
            int visit = _visit;
            Service.DeleteResearch(answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                if (answer.Good && answer.Said.Yes("ok")) _researchNote = "Research records for this session were deleted.";
                else _error = answer.Good ? "No research records were deleted." : answer.Message;
                _poll = 0f;
                Again();
            });
        }

        void End()
        {
            if (!_ending) { _ending = true; return; }
            _ending = false;
            Change("room/end", Room);
        }

        void Close()
        {
            if (Seated(State) && !_closing) { _closing = true; return; }
            _closing = false;
            Change("room/close", Room);
        }

        void Devices()
        {
            if (_invitation != null) Hide();
            _showDevices = true;
            _remembered = Array.Empty<object>();
            _page = 0;
            Change("devices", Remembered, post: false);
        }

        void Remembered(ServiceAnswer answer)
        {
            if (answer.Good) _remembered = answer.Items;
            else _error = answer.Message;
            _page = Mathf.Clamp(_page, 0, Mathf.Max(0, (_remembered.Count - 1) / PageSize));
            Again();
        }

        void Forget(Dictionary<string, object> device)
        {
            string id = device.Text("device");
            if (id == null) return;
            if (_forgetting != id) { _forgetting = id; return; }
            _forgetting = null;
            Change("devices/forget", Remembered, new Dictionary<string, object> { ["device"] = id });
        }

        protected override float Lay(float y)
        {
            _code.gameObject.SetActive(false);
            _asking.gameObject.SetActive(false);
            if (_invitation == null || State != "waiting" || _expires <= Host.Now) ShowQr(null);
            string state = State;
            string alias = _room.Text("alias");
            string label = _room.Text("label");
            string title = _showDevices ? "Remembered headsets" : state switch
            {
                "waiting" => alias,
                "connected" => "Headset connected",
                "active" => "Session active",
                "ending" => "Ending session",
                "suspended" or "recovering" => "Reconnecting",
                "closed" => "Ready to host",
                _ => Service.Runs ? "Checking the room…" : "Service unavailable"
            };
            y = Say(_state, title, Pad, y, Main, 8f);
            string saveLine = DescribeSave(_room.Under("save"));
            string researchLine = DescribeResearch(_room.Under("research"));
            string about = _showDevices ? "Forgetting a headset ends its access. It can pair again with a new code."
                : state == "closed" ? "Open the room when you're ready to connect a Quest 3S."
                : state == "waiting" ? ShowDiscovery(_room.Text("advertised"))
                : state == "ending" ? "Saving the world to the headset before closing…" + (saveLine != null ? "\n" + saveLine : "")
                : Seated(state) ? (Host.World?.Invoke() is HostWorld world && world.Watch.Watch ? "Live view allowed by the headset" : "Host only") + (label == null ? "" : " · Headset " + label) + (_room.Number("left_ms") is double left ? $" · {Mathf.CeilToInt((float)left / 1000f)} s left" : "") + (saveLine != null ? "\n" + saveLine : "") + (researchLine != null ? "\n" + researchLine : "")
                : Service.Runs ? null : NotUp;
            y = SayLines(_network, about, Pad, y, Main, 14f);
            y = Say(_notice, _ending || _closing ? "This will disconnect the headset and end its current session." : _deletingResearch ? "Delete research records for this session from this Mac? This cannot be undone." : _error ?? _researchNote, Pad, y, Main, 10f);

            if (_showDevices) y = LayDevices(y);
            else if (_ending || _closing || _deletingResearch)
            {
                HostButton confirm = _ending ? _end : _closing ? _close : _deleteResearch;
                confirm.Label.text = _ending ? "End this session" : _closing ? "Close room and end" : "Confirm delete research";
                Put(confirm, Pad, y, width: 320f);
                y += High + 10f;
            }
            else if (state == "closed" && !_busy) { Put(_open, Pad, y, true); y += High + 10f; }
            else if (state == "waiting") y = LayWaiting(y);
            else if (Seated(state) && !_busy)
            {
                _end.Label.text = "End session";
                _close.Label.text = "Stop hosting";
                _deleteResearch.Label.text = "Delete research";
                Put(_end, Pad, y, width: 184f);
                Put(_close, Pad + 196f, y, width: 194f);
                Put(_deleteResearch, Pad + 402f, y, width: 226f);
                y += High + 10f;
            }
            if (!_showDevices && !_ending && !_closing && !_deletingResearch && Service.Runs)
            {
                Put(_toReview, Pad, y, width: 134f);
                Put(_toFeedback, Pad + 146f, y, width: 150f);
                Put(_toExport, Pad + 308f, y, width: 134f);
                Put(_toWatch, Pad + 454f, y, width: 170f);
                y += High + 10f;
            }
            _back.Label.text = _ending || _closing || _deletingResearch ? "Cancel" : "Back";
            Put(_back, Pad, y);
            return y + High;
        }

        float LayWaiting(float y)
        {
            int seconds = Mathf.CeilToInt(_expires - Host.Now);
            string code = _invitation.Text("code");
            if (seconds > 0 && code != null)
            {
                y = Say(_code, code, Pad, y, Main, 5f);
                string asking = _invitation.Get("asking") is List<object> labels ? string.Join(", ", labels.OfType<string>()) : "";
                string pending = string.IsNullOrEmpty(asking) ? "Waiting for a headset…" : "Pairing request from " + asking;
                y = Say(_asking, pending + $" · {seconds / 60}:{seconds % 60:00} left", Pad, y, Main, 12f);
                _seconds = seconds;
                ShowQr(_invitation.Get("qr") as List<object>);
            }
            else _seconds = -1;
            if (_busy) return y;
            _pair.Label.text = _seconds < 0 ? "Pair a headset" : "New code";
            _close.Label.text = "Stop hosting";
            if (!_openingPairing) Put(_pair, Pad, y, true);
            if (_seconds >= 0)
            {
                Put(_cancelPairing, 294f, y);
                if (_symbol != null)
                {
                    _enlarge.Label.text = _large ? "Shrink QR" : "Enlarge QR";
                    Put(_enlarge, 500f, y, width: 172f);
                }
            }
            y += High + 10f;
            Put(_devices, Pad, y);
            Put(_close, 310f, y);
            return y + High + 10f;
        }

        float LayDevices(float y)
        {
            if (_remembered.Count == 0)
                return Say(_asking, _busy ? "Checking remembered headsets…" : "No headsets are remembered.", Pad, y, Main, 12f);
            if (_busy) return y;
            for (int i = 0; i < PageSize && _page * PageSize + i < _remembered.Count; i++)
            {
                var device = _deviceRows[i] = _remembered[_page * PageSize + i] as Dictionary<string, object>;
                string name = Terminal.Plain(device.Text("label") ?? "Headset");
                _forget[i].Label.text = (device.Text("device") == _forgetting ? "Confirm forget " : "Forget ") + name + (device.Yes("here") ? " · connected" : "");
                Put(_forget[i], Pad, y);
                y += 48f;
            }
            if (_page > 0) Put(_previous, Pad, y);
            if ((_page + 1) * PageSize < _remembered.Count) Put(_next, 220f, y);
            return _remembered.Count > PageSize ? y + High + 10f : y + 10f;
        }

        internal void DisposeQr() { if (_symbol != null) UnityEngine.Object.Destroy(_symbol); }

        void ShowQr(List<object> rows)
        {
            int side = rows?.Count ?? 0;
            string pattern = side >= 21 && side <= 57 && (side - 21) % 4 == 0 &&
                rows.All(row => row is string line && line.Length == side && line.All(c => c == '0' || c == '1'))
                ? string.Concat(rows.Cast<string>()) : null;
            if (_pattern != pattern)
            {
                _qr.texture = null;
                if (_symbol != null) UnityEngine.Object.Destroy(_symbol);
                _pattern = pattern;
                _symbol = null;
                if (pattern != null)
                {
                    const int border = 4;
                    int width = side + 2 * border;
                    var pixels = new Color32[width * width];
                    Array.Fill(pixels, new Color32(255, 255, 255, 255));
                    for (int y = 0; y < side; y++)
                        for (int x = 0; x < side; x++)
                            if (pattern[y * side + x] == '1')
                                pixels[(side - y - 1 + border) * width + x + border] = new Color32(0, 0, 0, 255);
                    _symbol = new Texture2D(width, width, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                    _symbol.SetPixels32(pixels);
                    _symbol.Apply(false, true);
                    _qr.texture = _symbol;
                }
            }
            _qrCard.gameObject.SetActive(_symbol != null);
            ShowBeside(_symbol == null);
            float size = _large ? 364f : 280f;
            HostLook.Move(_qr.rectTransform, (428f - size) / 2f, (404f - size) / 2f, size, size);
        }

        static string ShowDiscovery(string advertised) => advertised switch
        {
            "on" => "Visible in Nearby computers on this network.",
            "denied" => "Local Network permission is denied. Allow ImagineVR in Mac System Settings, then open pairing again.",
            "failed" => "Nearby discovery is unavailable. Check your Mac's network connection.",
            _ => "Waiting for the local network."
        };

        static string DescribeSave(Dictionary<string, object> save)
        {
            if (save == null) return null;
            string state = save.Text("state");
            string code = save.Text("code");
            string baseText = state switch
            {
                "pending" => "Saving to headset…",
                "interrupted" => "Save interrupted while headset was disconnected.",
                "unsaved" => save.Number("ago_ms") is double ago ? $"Unsaved changes · last saved on headset {FormatAgo(ago)}" : "Unsaved changes",
                "saved" => save.Number("ago_ms") is double ago ? $"Saved on headset {FormatAgo(ago)}" : "Saved on headset",
                _ => null
            };
            string err = code switch
            {
                "no_space" => "The headset is out of storage space.",
                "cannot_write" => "The headset could not write the save.",
                "not_whole" => "The last save transfer to the headset was incomplete.",
                "too_big" => "The world is too large to save on the headset.",
                "too_slow" => "The last save took too long.",
                "broke" => "The last save could not be prepared.",
                _ => null
            };
            return baseText != null && err != null ? baseText + " · " + err : baseText ?? err;
        }

        static string FormatAgo(double ms)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt((float)(ms / 1000.0)));
            return s < 5 ? "just now" : s < 60 ? s + " s ago" : (s / 60) + " min ago";
        }

        static string DescribeResearch(Dictionary<string, object> research)
        {
            if (research == null) return null;
            bool on = research.Yes("enabled");
            string version = research.Number("version") is double v ? $" (v{(long)v})" : "";
            return "Research recording: " + (on ? "On" : "Off") + version;
        }
    }
}
