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
        Checkpoint _uploading;
        long _changed = -1, _safeGeneration, _safeRevision = -1;
        double _savedAt = double.NegativeInfinity, _trySavingAt = double.NegativeInfinity;
        bool _cannotAutoSave;
        string _savedBeforeWish;

        void AskForCheckpoint(Dictionary<string, object> said)
        {
            if (said.Number("e") != _e || said.Number("g") != _world.Generation) return;
            string id = said.Text("id");
            if (id == null || _checkpoints.Exists(save => save.Id == id)) return;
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
            (_safeGeneration, _safeRevision) = (0, -1);
            _savedAt = _trySavingAt = double.NegativeInfinity;
            _cannotAutoSave = false;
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
            if (_cannotAutoSave || _checkpoints.Count != 0 || now < _trySavingAt || Participant == null ||
                RoomState != "active" && RoomState != "suspended" || !_world.Stands || _changed < 0 ||
                _safeGeneration == _world.Generation && _changed <= _safeRevision) return;
            if (!beforeWish && (_queue.Current != null || now - _savedAt < SaveEvery)) return;

            var save = new Checkpoint { Id = Crypto.Hex(Crypto.Random(8)), G = _world.Generation, Asked = now, Automatic = true };
            _checkpoints.Add(save);
            Capture(save, false);
        }

        WorldWishQueue.Applied PlayLine(Statement line)
        {
            WorldWishQueue.Wish wish = _queue.Current;
            if (line.IsWorld && wish.Request != _savedBeforeWish)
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
    }
}
