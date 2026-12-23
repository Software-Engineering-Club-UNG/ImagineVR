using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the user stands on, on foot or in a ride: the ground, or the deck of a raised road. Which
    /// of the two depends on how high they already are, so a bridge carries what drove on to it and
    /// lets through what comes along beneath.
    /// </summary>
    public sealed partial class Vehicle
    {
        float _footing;     // the height of what is stood on; under a flyer, of what it flies over
        bool _onDeck;       // that is the deck of a raised road
        bool _laid;         // being carried along a road by a route laid on it

        /// <summary>The height of what is under the ride at a place near it.</summary>
        float Below(Vector3 at) => Below(at, _world.SurfaceHeight(at.x, at.z));

        // (already on a deck, what is a little way along it may be well above or below: it slopes)
        float Below(Vector3 at, float ground) => _world.Footing(new Vector3(at.x, _footing, at.z), ground, _onDeck ? World.Step + 1f : World.Step);

        /// <summary>The height of what the user on foot has under them.</summary>
        float Underfoot()
        {
            Vector3 head = _rig.Head.position;
            return _world.Footing(new Vector3(head.x, _rig.transform.position.y, head.z), _world.SurfaceHeight(head.x, head.z));
        }

        static readonly RaycastHit[] Beneath = new RaycastHit[16];

        /// <summary>
        /// The height of what would hold someone let down from `from`: the highest thing under it that stays put,
        /// or else the ground, the floor, the deck or the water there. Never below the ground, whatever `from` is.
        /// </summary>
        public float Landing(Vector3 from)
        {
            float ground = _world.Footing(from, _world.SurfaceHeight(from.x, from.z), 0.05f), water = _world.Terrain.WaterY;
            if (!float.IsNaN(water) && water > ground && water <= from.y + 0.05f) ground = water;
            float reach = from.y + 0.05f - ground, y = ground;
            if (reach <= 0f) return ground;
            int n = Physics.RaycastNonAlloc(from + Vector3.up * 0.05f, Vector3.down, Beneath, reach, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Beneath[i].collider;
                if (c.attachedRigidbody == null && c != walker && c.GetComponentInParent<Creature>() == null) y = Mathf.Max(y, Beneath[i].point.y);
            }
            return y;
        }

        /// <summary>The edge of a low deck in the way of someone walking: they step up on to it, as they would on to a pavement.</summary>
        bool KerbAhead(Vector3 movement)
        {
            movement.y = 0f;
            if (_world.Roads == null || !_world.Roads.HasDecks || movement.sqrMagnitude < 1e-8f) return false;
            Vector3 to = _rig.Head.position + movement.normalized * (walker.radius + 0.1f);
            to.y = _rig.transform.position.y;
            return _world.Footing(to, float.NegativeInfinity) > to.y + 0.1f;
        }

        /// <summary>Is the deck the ride is on there too, this far to the right of the user?</summary>
        bool DeckBy(float right)
        {
            Vector3 at = _rig.transform.position + _rig.transform.right * right;
            return Below(at, float.NegativeInfinity) > _footing - World.Step;
        }

        /// <summary>
        /// Would this step take the ride in under a deck that is lower than the ride is tall? One that
        /// is under such a deck already may always go where there is more room.
        /// </summary>
        bool TooLow(Vector3 from, Vector3 step)
        {
            if (_world.Roads == null || !_world.Roads.HasDecks) return false;
            Vector3 nose = from + step.normalized * Mathf.Clamp(_def.Bounds.extents.z * 0.8f, 0.3f, 3f), to = nose + step;
            float aloft = _altitude + _hoist;
            nose.y = Below(nose) + aloft;
            to.y = Below(to) + aloft;
            float room = _world.Roads.Headroom(to);
            return room < _def.Bounds.max.y && room < _world.Roads.Headroom(nose) - 0.001f;
        }

        /// <summary>
        /// The height of what the ride stands on or flies over at `p`, having gone so far since the last
        /// frame: `ground` (or water), or a deck that is under it and above that.
        /// </summary>
        float Stand(Vector3 p, float ground, float went)
        {
            float was = _footing;
            if (_route != null && _route.Laid)
            {
                // the road's own height, which `Update` has read off the route: nothing to smooth, and the
                // ride may not fall behind it on a climb
                _footing = _railHeight;
                if (_laid) _height += _footing - was;
                _laid = true;
                _onDeck = false;
                _railHeight = 0f;
                return _footing;
            }
            _laid = false;
            bool flies = _model != null ? _model.Flies : _def.FliesRidden, before = _onDeck;
            float aloft = (_model != null ? _model.Altitude : _altitude) + _hoist;
            _footing = ground;
            _onDeck = false;
            if (_world.Roads != null && _world.Roads.HasDecks
                && _world.Roads.Deck(p.x, p.z, was + aloft + World.Step + (before ? went : 0f), out float deck, out _) && deck > ground)
            {
                _footing = deck;
                _onDeck = true;
            }
            float change = _footing - was;
            if (flies && (before || _onDeck) && Mathf.Abs(change) > 0.3f)
            {
                // coming in over a bridge, or out from over it, does not move what is in the air
                if (_model != null) _model.Altitude = Mathf.Max(0f, _model.Altitude - change);
                else _altitude = Mathf.Max(0f, _altitude - change);
            }
            else if (before && _onDeck) _height += change;      // wheels stay on a deck as it climbs
            return _footing;
        }
    }
}
