using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>Where the key is that the service has, as far as this app gave it one.</summary>
    public enum KeyPlace
    {
        None,
        /// <summary>The Keychain is being asked for it, and it may be asking somebody.</summary>
        Reading,
        /// <summary>It is used until the app is closed.</summary>
        Session,
        /// <summary>It is kept in the Keychain, and used again the next time.</summary>
        Keychain
    }

    /// <summary>The key for the AI provider: from the field to the service, and to the Keychain and back. It goes nowhere else, and nothing here can show it.</summary>
    public sealed partial class HostService
    {
        public IKeyStore Keys = new NoKeychain();

        public KeyPlace Key { get; private set; }
        /// <summary>What was found out about the Keychain last: `Done` when there is a key in it.</summary>
        public KeyAnswer Kept { get; private set; } = KeyAnswer.NotThere;

        string _key;            // one that is used until the app is closed: every new service has to be given it
        bool _forgotten;        // somebody said so, and until they put in another none is taken from the Keychain, even if one couldn't be removed
        int _giving;            // keys that are on their way to the service
        int _keys;              // goes up with each change: what was begun before it has nothing to say any more

        /// <summary>What may take long, or ask somebody, on a thread of its own; `then` is called in a later Tick.</summary>
        void Aside(Func<KeyAnswer> slow, Action<KeyAnswer> then)
        {
            Task.Run(() =>
            {
                KeyAnswer answer = KeyAnswer.Unavailable;
                try { lock (Keys) answer = slow(); }
                catch (Exception) { /* whatever it was, it isn't to be had */ }
                _done.Enqueue(() => then(answer));
            });
        }

        /// <summary>To a service that has just come up, and has none.</summary>
        void GiveKey()
        {
            int turn = ++_keys;
            if (_key != null) { Give(_key, turn, KeyPlace.Session, null); return; }
            if (_forgotten) return;
            Key = KeyPlace.Reading;
            string found = null;
            Aside(() => Keys.Read(out found), answer =>
            {
                if (turn != _keys) return;
                Kept = answer;
                if (answer == KeyAnswer.Done) Give(found, turn, KeyPlace.Keychain, null);
                else Key = KeyPlace.None;
                News++;
            });
        }

        /// <summary>Asks the Keychain once more, after it was locked or somebody said no.</summary>
        public void ReadKeychain() { if (Runs && Key == KeyPlace.None && !_forgotten) GiveKey(); }

        void Give(string key, int turn, KeyPlace from, Action<ServiceAnswer> then)
        {
            _giving++;
            Ask("/control/key", true, new Dictionary<string, object> { ["key"] = key }, 15f, answer =>
            {
                _giving--;
                if (turn == _keys)
                {
                    if (answer.Good)
                    {
                        Key = from;
                        _key = from == KeyPlace.Session ? key : null;
                        _forgotten = false;
                    }
                    else if (Key == KeyPlace.Reading) Key = KeyPlace.None;
                }
                Heard("generation", answer);
                then?.Invoke(answer);
            });
        }

        /// <summary>
        /// Puts in a key, the first or another. `then` is told what the service said, and, if it is to be remembered and was taken, what the Keychain did.
        /// One that couldn't be kept is used until the app is closed.
        /// </summary>
        public void UseKey(string key, bool remember, Action<ServiceAnswer, KeyAnswer?> then)
        {
            Give(key, ++_keys, KeyPlace.Session, answer =>
            {
                if (!answer.Good || !remember) { then(answer, null); return; }
                Aside(() => Keys.Keep(key), kept =>
                {
                    if (_key == key && kept == KeyAnswer.Done)
                    {
                        Kept = kept;
                        Key = Key == KeyPlace.Session ? KeyPlace.Keychain : Key;
                        _key = null;
                    }
                    else if (kept != KeyAnswer.Done && Kept != KeyAnswer.Done) Kept = kept;
                    News++;
                    then(answer, kept);
                });
            });
        }

        /// <summary>First out of use, at once, and then out of the Keychain. `then` is told how that went: if not well, it is still kept.</summary>
        public void ForgetKey(Action<KeyAnswer> then)
        {
            _keys++;
            _key = null;
            _forgotten = true;
            Key = KeyPlace.None;
            News++;
            TakeKeyAway(() => Aside(() => Keys.Forget(), answer =>
            {
                if (answer == KeyAnswer.Done || answer == KeyAnswer.NotThere) Kept = KeyAnswer.NotThere;
                News++;
                then(answer);
            }));
        }

        /// <summary>It has a key all the same: it couldn't be told, or didn't hear.</summary>
        void Forgotten() { if (_forgotten && _giving == 0 && Building.Text("key") == "set") TakeKeyAway(null); }

        void TakeKeyAway(Action then)
        {
            Ask("/control/key/forget", true, null, 15f, answer =>
            {
                Heard("generation", answer);
                then?.Invoke();
            });
        }

        /// <summary>Asks the provider whether it takes the key, which costs nothing. Only because somebody pressed for it.</summary>
        public void CheckKey(Action<ServiceAnswer> then)
        {
            Ask("/control/key/check", true, null, 40f, answer =>
            {
                if (answer.Good) Heard("generation", new ServiceAnswer(200, answer.Said.Under("generation")));
                then(answer);
            });
        }
    }
}
