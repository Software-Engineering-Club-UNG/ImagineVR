using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>
    /// What a friend at the Mac is about to send (#288): of which kind, where to, and how that would look. What is seen of it before it is sent is only in this Mac's own
    /// picture. One press is one question to the service, and nothing is kept for later.
    /// </summary>
    public sealed class Tray : IDisposable
    {
        /// <summary>In seconds: how often it is looked at again what is under the pointer, at most, and how much longer than that took nothing more is done of it.</summary>
        const float Often = 0.08f, Rests = 6f;

        readonly HostWorld _world;
        Sight _looks;
        Effect _of;
        Transform _root;
        uint _seed;
        float _next;

        public Tray(HostWorld world) { _world = world; }

        public HostWorld World => _world;
        /// <summary>What is chosen, or null.</summary>
        public string Kind { get; private set; }
        /// <summary>What is under the pointer, or null when that is nowhere.</summary>
        public Places.Choice Choice { get; private set; }
        public bool Shows => _looks != null;
        /// <summary>How it would look there, or null.</summary>
        public Sight Preview => _looks;

        /// <summary>Another one, or the same again and then it looks different.</summary>
        public void Take(string kind)
        {
            Drop();
            Kind = kind;
            _seed = BitConverter.ToUInt32(Crypto.Random(4), 0);
        }

        /// <summary>Let it be. Nobody hears of it.</summary>
        public void Drop()
        {
            Kind = null;
            Choice = null;
            _next = 0f;
            Hides();
        }

        /// <summary>Each frame: where the pointer is in the world, or null when it is not over the picture.</summary>
        public void Point(Ray? ray, float now)
        {
            if (Kind == null) return;
            if (ray == null || _world.World == null)
            {
                Choice = null;
                Hides();
                return;
            }
            if (now >= _next)
            {
                double began = Time.realtimeSinceStartupAsDouble;
                Looks(ray.Value);
                _next = now + Mathf.Max(Often, Rests * (float)(Time.realtimeSinceStartupAsDouble - began));
            }
            _looks?.Show(_of.Kind == Effect.Ducks ? 7f : 5f, _of.Seconds);      // (what wears a hat may walk)
        }

        /// <summary>Asks for it there. Null: it won't do there, which `Choice` says, or nothing can be sent just now.</summary>
        public Offers.Offer Send(Ray ray)
        {
            if (Kind == null || _world.Offers == null) return null;
            Looks(ray);
            if (!Choice.Good) return null;
            Offers.Offer sent = _world.Offers.Ask(Made(Choice), _world.Authority.Generation);
            if (sent != null) Drop();
            return sent;
        }

        void Looks(Ray ray)
        {
            Choice = _world.Places.Under(Kind, ray, _seed, Wears);
            if (!Choice.Good) { Hides(); return; }
            Effect would = Made(Choice);
            if (_looks != null && Same(would, _of)) return;
            Hides();
            _of = would;
            if (_root == null)
            {
                _root = new GameObject("Would be sent").transform;
                _root.SetParent(_world.World.transform, false);
            }
            _looks = PlayAlong.Of(_world.World, would, _root);
            if (_looks != null) _looks.Silent = true;
        }

        bool Wears(int i)
        {
            foreach (Offers.Offer o in _world.Offers.OnShow) if (o.Is.Kind == Effect.Hat && o.Is.I == i) return true;
            return false;
        }

        Effect Made(Places.Choice choice)
        {
            var effect = new Effect { Id = "", Kind = choice.Kind, Seed = _seed, Ms = choice.Kind == Effect.Fireflies ? 14000 : Effect.Longest, I = choice.Kind == Effect.Hat ? choice.I : 0 };
            effect.Points.AddRange(choice.Points);
            return effect;
        }

        static bool Same(Effect a, Effect b)
        {
            if (a.I != b.I || a.Seed != b.Seed || a.Points.Count != b.Points.Count) return false;
            for (int i = 0; i < a.Points.Count; i++) if ((a.Points[i] - b.Points[i]).sqrMagnitude > 0.0025f) return false;
            return true;
        }

        void Hides()
        {
            _looks?.Release();
            _looks = null;
        }

        public void Dispose()
        {
            Drop();
            if (_root != null) Object.Destroy(_root.gameObject);
            _root = null;
        }
    }
}
