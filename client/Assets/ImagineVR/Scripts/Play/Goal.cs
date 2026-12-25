using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Where the thing or the zone is that the objective in view is about, in the world that this app shows (#262, shared/goal-cases.json). It is looked for by
    /// its name now and then, since it may be built later, taken away, or be the nearest of several; what was found is followed in between.
    /// </summary>
    public sealed class Goal
    {
        const float Again = 0.25f;
        /// <summary>Of several of one name another one is meant only when it is so much nearer: between two of them the mark would jump from one to the other.</summary>
        const float Nearer = 0.8f;

        readonly World _world;
        readonly PlaySystem _play;
        readonly Hat.Finder _finder;
        string _name;
        int _number;
        float _looked = float.MinValue;
        bool _had;

        internal Goal(World world, PlaySystem play) { (_world, _play, _finder) = (world, play, new Hat.Finder(world)); }

        /// <summary>It is a zone, and no thing.</summary>
        public bool Zone { get; private set; }

        /// <summary>The space that it takes up. False when the objective is about nothing, about what isn't there, or about what they hold or ride.</summary>
        public bool Find(out Bounds at)
        {
            at = default;
            if (_play.Mark != _name) (_name, _number, Zone, _looked, _had) = (_play.Mark, 0, false, float.MinValue, false);
            if (_name == null) return false;
            bool found = Followed(out at);
            // (taken just now, the next of several is looked for at once, or the mark would blink)
            if (found == _had && Time.time - _looked < Again) return found;
            Look(found, at);
            return _had = Followed(out at);
        }

        bool Followed(out Bounds at)
        {
            at = default;
            return Zone ? _play.Zones.Extent(_name, out at) : _finder.Find(_number, out Hat.Thing thing) && !thing.Held && !thing.Ridden && Of(thing, out at);
        }

        void Look(bool had, Bounds was)
        {
            _looked = Time.time;
            int number = _world.Rules.NearestMarked(_name, out bool its);
            bool zone = !its && _play.ZoneCentre(_name, out _);
            Vector3 eyes = _world.Player.Eyes;
            if (had && !zone && !Zone && number != 0 && number != _number && _finder.Find(number, out Hat.Thing other) && Of(other, out Bounds there)
                && Vector3.Distance(there.ClosestPoint(eyes), eyes) > Nearer * Vector3.Distance(was.ClosestPoint(eyes), eyes)) return;
            (Zone, _number) = (zone, zone ? 0 : number);
        }

        static bool Of(in Hat.Thing thing, out Bounds at)
        {
            at = default;
            if (thing.Looks != null) { at = thing.Looks.bounds; return true; }
            if (thing.Mesh == null) return false;
            Bounds own = thing.Mesh.bounds;
            Matrix4x4 there = Matrix4x4.TRS(thing.At, thing.Turn, thing.Scale);
            at = new Bounds(there.MultiplyPoint3x4(own.center), Vector3.zero);
            for (int k = 0; k < 8; k++)
                at.Encapsulate(there.MultiplyPoint3x4(own.center + Vector3.Scale(own.extents, new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1))));
            return true;
        }
    }
}
