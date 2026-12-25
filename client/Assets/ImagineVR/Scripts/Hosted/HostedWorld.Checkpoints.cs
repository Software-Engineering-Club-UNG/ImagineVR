using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ImagineVR
{
    public sealed partial class HostedWorld
    {
        const int CheckpointBytes = 4 * 1024 * 1024;
        const double SaveEvery = 30000, FinishWish = 5000, SaveBackoff = 60000;

        sealed class Checkpoint
        {
            public string Id, Snapshot;
            public long G, Rev, Tick;
            public double Asked;
            public bool Automatic, Begun;
            public byte[] Data;
            public Link Announced;
        }

        readonly List<Checkpoint> _checkpoints = new List<Checkpoint>();
        readonly HashSet<string> _known = new HashSet<string>();
        Checkpoint _uploading;
        long _changed = -1, _safeGeneration, _safeRevision = -1;
        double _savedAt = double.NegativeInfinity, _trySavingAt = double.NegativeInfinity;
        bool _cannotAutoSave, _workshop, _wishWorkshop;
        string _savedBeforeWish;

        void AskForCheckpoint(Dictionary<string, object> said)
        {
            if (said.Number("e") != _e || said.Number("g") != _world.Generation) return;
            string id = said.Text("id");
            if (id == null || !_known.Add(id)) return;
            _checkpoints.Add(new Checkpoint { Id = id, G = _world.Generation, Asked = _clock() });
        }

        void Safe(Dictionary<string, object> said)
        {
            if (said.Number("e") is double e && e != _e) return;
            if (said.Number("g") is double g && said.Number("rev") is double rev &&
                (g > _safeGeneration || g == _safeGeneration && rev > _safeRevision))
                (_safeGeneration, _safeRevision) = ((long)g, (long)rev);

            Checkpoint save = _checkpoints.Find(each => each.Id == said.Text("id"));
            if (save == null) return;
            _checkpoints.Remove(save);
            string code = said.Text("code");
            if (!save.Automatic || code == null) return;
            if (code == "lacks") _cannotAutoSave = true;
            _trySavingAt = _clock() + SaveBackoff;
        }

        void NewCheckpointGeneration(string why)
        {
            _checkpoints.Clear();      // the service keeps what it already announced to the headset
            _changed = why == "history" ? 0 : -1;
            _savedBeforeWish = null;
        }

        void CheckpointParticipant()
        {
            NewCheckpointGeneration("reset");
            _known.Clear();
            (_safeGeneration, _safeRevision) = (0, -1);
            _savedAt = _trySavingAt = double.NegativeInfinity;
            _cannotAutoSave = _workshop = _wishWorkshop = false;
        }

        void CheckpointChange(long revision, string commit)
        {
            foreach (Dictionary<string, object> change in MiniJson.ParseObject(commit).Each("changes"))
            {
                if (change.Text("c") == "game" && ClockOnly(change)) continue;
                _changed = revision;
                return;
            }
        }

        static bool ClockOnly(Dictionary<string, object> change)
        {
            foreach (string key in change.Keys)
                if (key != "c" && key != "elapsed" && key != "down" && key != "hour") return false;
            return true;
        }

        void AutomaticCheckpoint(double now, bool beforeWish)
        {
            if (_cannotAutoSave || _workshop || _wishWorkshop || _checkpoints.Count != 0 || now < _trySavingAt || Participant == null ||
                RoomState != "active" && RoomState != "suspended" || !_world.Stands || _changed < 0 ||
                _safeGeneration == _world.Generation && _changed <= _safeRevision) return;
            if (!beforeWish && (_queue.Current != null || now - _savedAt < SaveEvery)) return;

            string id = Crypto.Hex(Crypto.Random(8));
            _known.Add(id);
            var save = new Checkpoint { Id = id, G = _world.Generation, Asked = now, Automatic = true };
            _checkpoints.Add(save);
            Capture(save, false);
        }

        WorldWishQueue.Applied PlayLine(Statement line)
        {
            WorldWishQueue.Wish wish = _queue.Current;
            if (line.IsWorld && !Authority.Told(line.Op) && wish.Request != _savedBeforeWish)
            {
                _savedBeforeWish = wish.Request;
                AutomaticCheckpoint(_clock(), true);
            }
            return _world.Play(line, wish.Request, wish.Line + 1);
        }

        void SaveTick(double now)
        {
            if (!Connected || _link == null || _uploading != null) return;
            AutomaticCheckpoint(now, false);
            Checkpoint save = _checkpoints.Find(each => each.Announced != _link);
            if (save == null || save.G != _world.Generation) return;
            if (save.Data == null)
            {
                if (!_world.Stands) return;
                bool begun = _queue.Current != null;
                if (begun && HasLease && now - save.Asked < FinishWish) return;
                if (!Capture(save, begun)) return;
            }
            Upload(save);
        }

        bool Capture(Checkpoint save, bool begun)
        {
            try { save.Data = _world.Snapshot(); }
            catch (Exception e)
            {
                SessionLog.Write("checkpoint", "what", "capture_failed", "error", e.GetType().Name);
                FailedCheckpoint(save, "broke");
                return false;
            }
            if (save.Data.Length > CheckpointBytes) { FailedCheckpoint(save, "too_big"); return false; }
            (save.Rev, save.Tick, save.Begun) = (_world.Revision, _world.Tick, begun);
            save.Snapshot = Crypto.Hex(Crypto.Random(8));
            return true;
        }

        void Upload(Checkpoint save)
        {
            _uploading = save;
            Link link = _link;
            long epoch = _e;
            Task.Run(async () =>
            {
                int status = await Puts(save.Snapshot, save.Data).ConfigureAwait(false);
                _came.Enqueue(() =>
                {
                    _uploading = null;
                    if (!_checkpoints.Contains(save) || link != _link || epoch != _e) return;
                    if (status != 204) { FailedCheckpoint(save, status == 413 ? "too_big" : "broke"); return; }
                    SavePutDown(save, link);
                });
            });
        }

        void SavePutDown(Checkpoint save, Link link)
        {
            if (RoomState == "active") Send();
            Say(new Dictionary<string, object>
            {
                ["k"] = "saving", ["id"] = save.Id, ["g"] = save.G, ["rev"] = save.Rev, ["tick"] = save.Tick,
                ["snapshot"] = save.Snapshot, ["begun"] = save.Begun
            });
            save.Announced = link;
            _savedAt = _clock();
        }

        void FailedCheckpoint(Checkpoint save, string code)
        {
            _checkpoints.Remove(save);
            if (save.Automatic) _trySavingAt = _clock() + SaveBackoff;
            if (Connected && _link != null)
                Say(new Dictionary<string, object> { ["k"] = "cannot", ["id"] = save.Id, ["code"] = code });
        }

        void LoadCheckpoint(Dictionary<string, object> said)
        {
            string id = said.Text("id"), sha = said.Text("sha256"), request = said.Text("request");
            if (id == null || !_known.Add(id)) return;
            int bytes = said.Number("bytes") is double size && size >= 0 && size <= CheckpointBytes ? (int)size : -1;
            if (bytes <= 0 || sha == null) { CannotLoad(id); return; }
            Link link = _link;
            long epoch = _e;
            string participant = Participant;
            Task.Run(async () =>
            {
                byte[] data = await Gets(id, bytes).ConfigureAwait(false);
                bool whole = data != null && data.Length == bytes && Crypto.Hex(Crypto.Sha256(data)) == sha;
                _came.Enqueue(() =>
                {
                    if (_disposed || participant != Participant) return;
                    if (!whole || !_world.Load(data, id, request))
                    {
                        if (link == _link && epoch == _e) CannotLoad(id);
                        return;
                    }
                    _checkpoints.Clear();
                });
            });
        }

        void CannotLoad(string id)
        {
            if (Connected && _link != null)
                Say(new Dictionary<string, object> { ["k"] = "cannot", ["id"] = id, ["code"] = "cannot_load" });
        }

        async Task<byte[]> Gets(string name, int expected)
        {
            try
            {
                using (var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "http://127.0.0.1:" + _door.Port + "/control/world/snapshot/" + name))
                {
                    request.Headers.Add("X-App-Token", _token);
                    using (var until = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(_over.Token))
                    {
                        until.CancelAfter(TimeSpan.FromSeconds(15));
                        using (System.Net.Http.HttpResponseMessage answer = await _http.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseContentRead, until.Token).ConfigureAwait(false))
                        {
                            if ((int)answer.StatusCode != 200) return null;
                            byte[] data = await answer.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            return data.Length <= CheckpointBytes && data.Length == expected ? data : null;
                        }
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }
}
