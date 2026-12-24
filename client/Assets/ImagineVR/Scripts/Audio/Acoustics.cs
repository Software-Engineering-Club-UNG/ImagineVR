using UnityEngine;

namespace ImagineVR
{
    public enum Place { Outside, Indoors, Cave, Tunnel, Underwater }

    /// <summary>
    /// The sound of where the user's head is: a reverb zone that goes about with it and a low-pass on
    /// their ears, both built into Unity and needing no mixer. It looks a few times a second (a water
    /// level, the walls of a structure, a few rays) and eases from one sound to the next. Outside,
    /// both are switched off.
    /// </summary>
    public sealed class Acoustics
    {
        const float Open = 22000f, Silent = -10000f;

        /// <summary>The reverb of a place, in the units of AudioReverbZone.</summary>
        struct Sound
        {
            public float Room, RoomHF, Decay, DecayHF, Reflections, Reverb, Cutoff;
        }

        readonly World _world;
        readonly AudioReverbZone _zone;
        AudioLowPassFilter _muffle;
        Transform _ears;
        Sound _now = Of(Place.Outside, 0f), _want = Of(Place.Outside, 0f);
        float _lookAt;
        static readonly RaycastHit[] Hits = new RaycastHit[8];
        static readonly Vector3[] Sides = { Vector3.forward, Vector3.right, Vector3.back, Vector3.left };

        public Place Place { get; private set; }
        public float Cutoff => _now.Cutoff;
        public float Wet => _now.Room;

        public Acoustics(World world, Transform parent)
        {
            _world = world;
            var go = new GameObject("Acoustics");
            go.transform.SetParent(parent, false);
            _zone = go.AddComponent<AudioReverbZone>();
            _zone.minDistance = 50f;
            _zone.maxDistance = 60f;
            _zone.reverbPreset = AudioReverbPreset.User;
            _zone.enabled = false;
        }

        static Sound Of(Place place, float size)
        {
            float big = Mathf.Clamp01(size / 25f);
            switch (place)
            {
                case Place.Indoors: return new Sound { Room = -1100f, RoomHF = -600f, Decay = 0.4f + 1.4f * big, DecayHF = 0.6f, Reflections = -600f, Reverb = -200f, Cutoff = 18000f };
                case Place.Cave: return new Sound { Room = -800f, RoomHF = -500f, Decay = 1.8f + 2.5f * big, DecayHF = 0.9f, Reflections = -400f, Reverb = 100f, Cutoff = 11000f };
                case Place.Tunnel: return new Sound { Room = -850f, RoomHF = -700f, Decay = 2.4f, DecayHF = 0.55f, Reflections = 0f, Reverb = -100f, Cutoff = 10000f };
                case Place.Underwater: return new Sound { Room = -900f, RoomHF = -3000f, Decay = 1.5f, DecayHF = 0.2f, Reflections = -450f, Reverb = 600f, Cutoff = 900f };
                default: return new Sound { Room = Silent, RoomHF = -100f, Decay = 1f, DecayHF = 0.8f, Reflections = Silent, Reverb = Silent, Cutoff = Open };
            }
        }

        /// <summary>Where a head at this point is, and how big the place is across.</summary>
        public Place Sense(Vector3 head, out float size)
        {
            size = 10f;
            float water = _world.Terrain.WaterY;
            if (!float.IsNaN(water) && head.y < water && _world.Structures.CurrentRoom(head) == null) return Place.Underwater;
            Field field = _world.Play.Zones.At(head, head);
            if (field.Water && head.y < field.Surface) return Place.Underwater;
            string loop = _world.Ambience != null ? _world.Ambience.Current : null;
            if (loop == "underwater") return Place.Underwater;
            if (_world.Structures.Around(head, out bool corridor, out size))
                return corridor ? Place.Tunnel : _world.Structures.Theme == "dungeon" ? Place.Cave : Place.Indoors;

            // out in the world: is there a roof, and are there walls
            if (Look(head, Vector3.up, 25f, out RaycastHit roof))
            {
                int walls = 0, pairs = 0;
                float across = 0f;
                for (int i = 0; i < 4; i++)
                {
                    if (!Look(head, Sides[i], 12f, out RaycastHit wall)) continue;
                    walls |= 1 << i;
                    across += wall.distance;
                }
                if ((walls & 5) == 5) pairs++;
                if ((walls & 10) == 10) pairs++;
                size = Mathf.Max(across * 0.5f, roof.distance);
                if (pairs > 0)
                {
                    bool stony = StuffSense.Of(_world, roof.collider, roof.point) == Stuff.Stone;
                    bool through = walls == 5 || walls == 10;
                    return through ? Place.Tunnel : stony || loop == "cave_drips" ? Place.Cave : Place.Indoors;
                }
            }
            size = 12f;
            return loop == "cave_drips" ? Place.Cave : Place.Outside;
        }

        /// <summary>The nearest thing big enough to be part of a building: not the user, what they hold, or loose things.</summary>
        static bool Look(Vector3 from, Vector3 way, float reach, out RaycastHit best)
        {
            best = default;
            float nearest = float.MaxValue;
            int n = Physics.RaycastNonAlloc(from, way, Hits, reach, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                if (Hits[i].distance >= nearest || c is CharacterController || c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;
                Vector3 extent = c.bounds.size;
                if (Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z)) < 1.5f) continue;
                nearest = Hits[i].distance;
                best = Hits[i];
            }
            return nearest < float.MaxValue;
        }

        public void Tick(float dt)
        {
            if (!_world.Player.Here) return;
            Transform head = _world.Head;
            if (Time.time >= _lookAt)
            {
                _lookAt = Time.time + 0.25f;
                Place = Sense(head.position, out float size);
                _want = Of(Place, size);
            }
            float k = 1f - Mathf.Exp(-dt * 4f);
            _now.Room = Mathf.Lerp(_now.Room, _want.Room, k);
            _now.RoomHF = Mathf.Lerp(_now.RoomHF, _want.RoomHF, k);
            _now.Decay = Mathf.Lerp(_now.Decay, _want.Decay, k);
            _now.DecayHF = Mathf.Lerp(_now.DecayHF, _want.DecayHF, k);
            _now.Reflections = Mathf.Lerp(_now.Reflections, _want.Reflections, k);
            _now.Reverb = Mathf.Lerp(_now.Reverb, _want.Reverb, k);
            // pitch is heard in ratios, so the cutoff moves in them
            _now.Cutoff = Mathf.Exp(Mathf.Lerp(Mathf.Log(_now.Cutoff), Mathf.Log(_want.Cutoff), k));

            bool wet = _now.Room > -6000f;
            if (_zone.enabled != wet) _zone.enabled = wet;
            if (wet)
            {
                _zone.transform.position = head.position;
                _zone.room = (int)_now.Room;
                _zone.roomHF = (int)_now.RoomHF;
                _zone.decayTime = _now.Decay;
                _zone.decayHFRatio = _now.DecayHF;
                _zone.reflections = (int)_now.Reflections;
                _zone.reverb = (int)_now.Reverb;
            }

            bool muffled = _now.Cutoff < 20000f;
            if (_ears != head)
            {
                _ears = head;
                _muffle = null;
            }
            if (muffled && _muffle == null && head.TryGetComponent(out AudioListener _)) _muffle = head.gameObject.Ensure<AudioLowPassFilter>();
            if (_muffle != null)
            {
                _muffle.enabled = muffled;
                if (muffled) _muffle.cutoffFrequency = _now.Cutoff;
            }
        }
    }
}
