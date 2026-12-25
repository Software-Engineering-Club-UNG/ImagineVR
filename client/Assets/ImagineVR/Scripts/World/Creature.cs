using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Something that is alive. Any asset can be: a zombie that shambles at the user, sheep that
    /// wander a field, deer that bolt when approached. Whatever it is, anything fired, thrown or
    /// swung at it knocks it over, and a moment later another one turns up.
    ///   chase   walks to the user and stops just out of reach
    ///   wander  strolls about near where it was put
    ///   flee    wanders, and runs when the user comes close
    /// One with a `team` also fights creatures of other teams (Seek), beside the user or without them.
    /// </summary>
    public sealed partial class Creature : MonoBehaviour
    {
        public const int MaxLive = 32;
        const float RiseSeconds = 1.6f, FallSeconds = 0.4f, LieSeconds = 1.1f, SinkSeconds = 0.8f;

        static int _alive, _downed;
        /// <summary>Every living thing in the world, for rules that are about them.</summary>
        public static readonly List<Creature> All = new List<Creature>();
        public AssetDef Def => _def;
        public string GroupId;
        public int Number { get; set; } = Rules.NextNumber();
        public float Height => _height;
        /// <summary>On its feet: not fallen, and not away waiting to come back.</summary>
        public bool Up => _state == State.Arriving || _state == State.Walking;

        enum Mode { Chase, Wander, Flee }
        enum State { Arriving, Walking, Falling, Down, Gone }

        World _world;
        AssetDef _def;
        Transform _visual;
        Renderer _renderer;
        CapsuleCollider _collider;
        Mode _mode;
        State _state;
        bool _rises;                 // climbs out of the ground, as the undead do
        float _going;                // how fast it means to go just now

        /// <summary>What it is doing, for whoever only shows it: 0 standing, 1 walking, 2 striking, 3 falling, 4 down, 5 out of sight until it comes back.</summary>
        public int Does =>
            _state == State.Falling ? 3 : _state == State.Down ? 4 : _state == State.Gone ? 5 : _state != State.Walking ? 0 : Time.time < _windupUntil ? 2 : _going > 0f ? 1 : 0;
        bool _still;

        public void SetBehavior(string behavior)
        {
            _role = behavior ?? "";
            _still = behavior == "still" || behavior == "guard";
            _mode = behavior == "wander" || behavior == "patrol" ? Mode.Wander : behavior == "flee" ? Mode.Flee : Mode.Chase;
            // how close it comes: to strike, to keep shooting from, or to stay at the user's side
            if (_collider != null)
                _stop = behavior == "attack" ? _collider.radius + 0.75f : behavior == "shoot" ? Mathf.Clamp(_sight * 0.35f, 6f, 14f) : behavior == "follow" ? _collider.radius + 1.6f : _collider.radius + Random.Range(2f, 2.9f);
        }

        // ---- the third version: creatures that fight back

        /// <summary>With health and dead: it lies where it fell and does not come back.</summary>
        public bool StayDown;
        /// <summary>Someone with a persona or a name: what the user says while facing them is said to them.</summary>
        public bool Talks;
        /// <summary>Whether a statement makes someone of what it is about.</summary>
        public static bool IsSomeone(Statement s) => s != null && (s.Has("persona") || s.Has("name"));
        string _role = "";
        float _damage = 8f, _sight = 30f, _readyAt, _windupUntil = -1f, _flinchUntil = -1f;

        /// <summary>What a spawn or a `modify` says about how it behaves: `behavior`, `speed`, `damage`, `sight`.</summary>
        public void Configure(Statement s)
        {
            if (IsSomeone(s)) Talks = true;
            if (s.Has("damage")) _damage = Mathf.Clamp(s.Num("damage"), 0f, 1000f);
            if (s.Has("sight")) { _sight = Mathf.Clamp(s.Num("sight"), 1f, 200f); _sighted = true; }
            if (s.Has("speed")) { _speed = Mathf.Clamp(s.Num("speed"), 0.1f, 6f); _paced = true; }
            if (s.Has("team")) Join(s.Str("team"));
            if (s.Has("behavior")) SetBehavior(s.Str("behavior"));
        }

        /// <summary>Hit, but not finished: it reels back a step and is slowed a moment.</summary>
        public void Flinch(Vector3? from = null)
        {
            if (Ordinary) Scare(from ?? User, 3f);
            _flinchUntil = Time.time + 0.35f;
            _windupUntil = -1f;
            Vector3 away = transform.position - (from ?? User);
            away.y = 0f;
            if (away.sqrMagnitude > 0.001f) transform.position += away.normalized * 0.25f;
            Fx.Burst(transform.position + Vector3.up * (_height * 0.6f), new Color(1f, 0.85f, 0.5f), Color.white, 8, 2f, 0.04f, 0.3f, 0.5f, true);
        }

        // ---- teams

        /// <summary>The team it fights for; empty for one with no team, which only ever minds the user.</summary>
        public string Side { get; private set; } = "";
        Creature _foe;               // the enemy it is after, when that is not the user
        int _hunters;                // how many are after this one
        float _seekAt;
        Vector3 _apart, _asked;      // away from friends it is standing in; where it was first put
        bool _ally, _sighted, _paced;
        int _madeAt;

        void Join(string team)
        {
            if (!TryGetComponent(out Health life)) life = Health.Give(gameObject, 1f);
            life.Team = team ?? "";
            Side = life.Team;
            _seekAt = Time.time + Random.Range(0f, 0.5f);      // an army made in one frame does not think in one frame
            if (_madeAt != Time.frameCount || Side.Length == 0) return;
            // a lone monster is brought in close, to be met; an army stands where it was put
            _centre = _goal = transform.position = _asked;
        }

        void Target(Creature foe)
        {
            if (foe == _foe) return;
            if (_foe != null) _foe._hunters--;
            _foe = foe;
            if (_foe != null) _foe._hunters++;
            _windupUntil = -1f;
        }

        /// <summary>Would someone of this team fight that creature? The user's own side also fights whatever attacks the user, team or none.</summary>
        bool Opposed(string team, Creature other)
        {
            if (other.Side.Length > 0) return other.Side != team;
            return team == _world.Play.Team && (other._role == "attack" || other._role == "shoot" || other._rises);
        }

        /// <summary>How far off it takes on an enemy: a soldier crosses the field, a companion stays by the user, a guard watches.</summary>
        float Reach()
        {
            switch (_role)
            {
                case "attack": case "shoot": case "chase": case "": return _sighted ? _sight : Mathf.Max(_sight, 60f);
                case "guard": return _sight;
                case "follow": case "patrol": return Mathf.Min(_sight, 12f);
                default: return 0f;
            }
        }

        /// <summary>
        /// Chooses whom to fight: the nearest enemy, sooner one that is not already surrounded, and
        /// not changing its mind for a step's difference. Looked at twice a second, each creature in
        /// its own time; between looks it only follows the one it chose.
        /// </summary>
        void Seek(Vector3 p, Vector3 user)
        {
            _seekAt = Time.time + Random.Range(0.4f, 0.6f);
            Side = TryGetComponent(out Health life) ? life.Team ?? "" : "";
            _ally = Side.Length > 0 && Side == _world.Play.Team;
            _apart = Vector3.zero;
            float range = Side.Length > 0 ? Reach() : 0f;
            if (range <= 0f) { Target(null); return; }
            user.y = 0f;
            Creature best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < All.Count; i++)
            {
                Creature other = All[i];
                if (other == null || other == this || !other.Up) continue;
                Vector3 at = other.transform.position, to = new Vector3(at.x - p.x, 0f, at.z - p.z);
                float d = to.magnitude, room = _radius + other._radius;
                if (d < room) _apart -= d > 0.01f ? to / d * (1f - d / room) : transform.right * 0.5f;
                if (d > range || !Opposed(Side, other)) continue;
                if (_role == "follow" && (new Vector3(at.x, 0f, at.z) - user).magnitude > range) continue;
                float score = d + 2f * other._hunters - (other == _foe ? 4f : 0f);
                if (score < bestScore) { bestScore = score; best = other; }
            }
            // the user is one more enemy, when they can be hurt
            if (best != null && !_ally && (_role == "attack" || _role == "shoot") && _world.Play.PlayerMax > 0f && (user - p).magnitude < bestScore) best = null;
            Target(best);
        }

        /// <summary>
        /// Struck by another creature. `damage` is out of the user's hundred, and `health` on a
        /// creature is the hits it takes: a blow of 10 is one hit, or a tenth of someone sturdier.
        /// </summary>
        void Blow(float damage, Vector3 from)
        {
            if (!Up || damage <= 0f) return;
            Rules.Subject hit = Rules.Of(this);
            hit.Amount = damage * Mathf.Max(TryGetComponent(out Health life) ? life.Max : 1f, 10f) / 100f;
            if (!Health.Strike(_world, hit, from)) Knock(transform.position - from, true);
        }

        /// <summary>Striking and shooting, at the user or (`foe`) at another creature. Telegraphed, so a quick user can step back or shoot first.</summary>
        void Fight(Vector3 to, Creature foe)
        {
            if (foe == null && _world.Play.PlayerMax <= 0f && _role != "shoot") return;     // nothing to hurt: it comes close and menaces, as before
            float d = to.magnitude;
            if (_role != "shoot")
            {
                float near = foe != null ? _radius + foe._radius + 0.35f : _stop;
                if (_windupUntil < 0f && d < near + 0.5f && Time.time >= _readyAt) { _windupUntil = Time.time + 0.45f; Sfx.Play("growl", transform.position + Vector3.up * _height, 0.6f, Random.Range(0.9f, 1.2f)); }
                if (_windupUntil > 0f && Time.time >= _windupUntil)
                {
                    _windupUntil = -1f;
                    _readyAt = Time.time + 1.2f;
                    if (!Lands(foe, d, near + 1f)) return;
                    if (foe != null) foe.Blow(_damage, transform.position);
                    else _world.Play.HurtPlayer(_damage, transform.position + Vector3.up * _height * 0.7f);
                }
            }
            else if (d < _sight && Time.time >= _readyAt)
            {
                if (_windupUntil < 0f) { _windupUntil = Time.time + 0.4f; Fx.Burst(transform.position + Vector3.up * _height * 0.8f + transform.forward * _radius, new Color(1f, 0.3f, 0.2f), Color.white, 6, 0.6f, 0.05f, 0.4f, 0f, true); }
                else if (Time.time >= _windupUntil)
                {
                    _windupUntil = -1f;
                    _readyAt = Time.time + Random.Range(1.4f, 2.4f);
                    Vector3 from = transform.position + Vector3.up * (_height * 0.75f) + transform.forward * (_radius + 0.3f);
                    Vector3 aim = foe != null ? foe.transform.position + Vector3.up * (foe._height * 0.6f) - from : User - from;
                    aim += Random.insideUnitSphere * aim.magnitude * 0.04f;      // not every shot finds its mark
                    _world.Props.Fire(from, aim, new Color(1f, 0.3f, 0.2f), null, null, _damage, !_ally, Side.Length > 0 ? this : null);
                }
            }
        }

        /// <summary>`modify scale`: so many times bigger than it is, within what a creature may be.</summary>
        public void Resize(float by)
        {
            float size = Mathf.Clamp(_size * by, 0.3f, 4f);
            by = size / _size;
            _size = size;
            _height *= by; _legs *= by; _stride *= by; _stop *= by;
            Bounds b = _def.Bounds;
            _radius = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) * size * 0.8f, 0.25f, Mathf.Max(0.25f, _height * 0.5f));
            _collider.radius = _radius;
            _collider.height = _height;
            _collider.center = new Vector3(0f, _height * 0.5f, 0f);
            _shadow.Half *= by;
            if (_state != State.Gone) _visual.localScale = Vector3.one * size;
        }

        public Color Tint { get; private set; } = Color.white;

        public void SetTint(Color tint)
        {
            Tint = tint;
            _props.SetColor("_Tint", tint);
            _renderer.SetPropertyBlock(_props);
        }

        public bool Awaited;        // a `respawn` is on its way: it is not destroyed for having died

        /// <summary>`respawn`: whole again, and back in a moment even if it has just died.</summary>
        public void Respawn()
        {
            if (TryGetComponent(out Health life)) life.Revive();
            StayDown = Awaited = false;
            Vanish();
        }

        /// <summary>Gone at once, to come back in a moment as a fresh one: what `respawn` and an explosion do to it.</summary>
        public void Vanish()
        {
            if (_state == State.Gone) return;
            _state = State.Gone;
            _t = 0f;
            _wait = Random.Range(2f, 4f);
            _renderer.enabled = false;
            _collider.enabled = false;
            _shadow.Fade = 0f;
            Target(null);
        }
        float _t, _wait, _height, _radius, _speed, _stop, _home, _phase, _nextSound, _lift, _pause, _size;
        Vector3 _centre, _goal;
        Vector3 _fallAxis = Vector3.right;
        static readonly int GaitId = Shader.PropertyToID("_Gait");
        MaterialPropertyBlock _props;
        ShadowCaster _shadow;
        float _stride, _legs, _fourLegs, _gait, _pace;   // the walk cycle: see the Lit shader

        /// <summary>The behaviour an asset has when a statement does not name one, or null for none.</summary>
        public static string DefaultFor(AssetDef def) => def.Behavior == "zombie" ? "chase" : null;

        /// <summary>Makes one creature standing at (position.x, position.z). The caller owns the returned object.</summary>
        public static GameObject Create(World world, AssetDef def, Vector3 position, float scale, Color tint, string behavior, string groupId = null)
        {
            if (_alive == 0) _downed = 0;
            scale = Mathf.Clamp(scale, 0.3f, 4f);
            var go = new GameObject("Creature_" + def.Id);
            go.transform.SetParent(world.transform, false);

            var visual = new GameObject("Visual");
            visual.transform.SetParent(go.transform, false);
            visual.transform.localScale = Vector3.one * scale;
            Mesh mesh = def.Mesh;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = visual.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sharedMaterials = world.Objects.MaterialsFor(mesh);
            var props = new MaterialPropertyBlock();
            props.SetColor("_Tint", tint);
            props.SetFloat("_Appear", 1f);
            mr.SetPropertyBlock(props);

            Bounds b = def.Bounds;
            CapsuleCollider capsule = go.AddComponent<CapsuleCollider>();
            capsule.direction = 1;
            go.AddComponent<Rigidbody>().isKinematic = true;

            Creature c = go.AddComponent<Creature>();
            c._world = world;
            c._def = def;
            c.GroupId = groupId;
            c._still = behavior == "still";
            c._visual = visual.transform;
            c._renderer = mr;
            c._collider = capsule;
            c._size = scale;
            c.Fill(b);
            c._mode = behavior == "wander" ? Mode.Wander : behavior == "flee" ? Mode.Flee : Mode.Chase;
            c._rises = def.Behavior == "zombie";
            // big things stride, small things scurry: roughly a body length every two seconds
            c._speed = Random.Range(0.55f, 0.95f) * Mathf.Clamp(c._height / 1.75f, 0.6f, 2.5f);
            c._stop = capsule.radius + Random.Range(2f, 2.9f);   // beyond arm's length, and beyond the terminal
            c.SetBehavior(behavior);
            c._phase = Random.value * 10f;
            c._lift = def.Airborne ? Mathf.Clamp(position.y, 1.5f, 6f) : 0f;
            c._props = props;
            c.Tint = tint;
            c._shadow = Shadows.Cast(go.transform, new Bounds(Vector3.zero, new Vector3(b.size.x, 0f, b.size.z) * scale));
            c.Limbs(b);
            c.Quicken(b);

            Vector2 flat = new Vector2(position.x, position.z);
            if (flat.sqrMagnitude < 0.01f) flat = Vector2.up;
            if (c._mode == Mode.Chase)
            {
                // wherever it was put, it starts close enough to arrive while the user is still watching
                c._home = Mathf.Clamp(flat.magnitude, 6f, 22f);
                flat = flat.normalized * Mathf.Clamp(flat.magnitude, World.SafeRadius + 1f + capsule.radius, 24f);
            }
            c._stands = world.SurfaceHeight(flat.x, flat.y) + Mathf.Max(0f, position.y);     // (put on a bridge, it starts up there)
            c._asked = new Vector3(position.x, 0f, position.z);
            c._madeAt = Time.frameCount;
            c._centre = new Vector3(flat.x, 0f, flat.y);
            go.transform.position = c._centre;
            go.transform.rotation = Quaternion.Euler(0f, Random.value * 360f, 0f);
            c.Arrive();
            return go;
        }

        void Awake() { _alive++; All.Add(this); }
        void OnDestroy() { _alive--; All.Remove(this); Target(null); }

        /// <summary>Further off than anything here reaches: with nobody here nobody is near, seen or followed.</summary>
        static readonly Vector3 Nowhere = new Vector3(100000f, 0f, 100000f);

        Vector3 User => _world.Player.Here ? _world.Player.Eyes : Nowhere;

        void Arrive()
        {
            _state = State.Arriving;
            _t = 0f;
            _nextSound = Random.Range(2f, 9f);
            _renderer.enabled = true;
            _collider.enabled = true;
            Settle();
            _visual.localRotation = Quaternion.identity;
            _visual.localPosition = _rises ? Vector3.down * _height : Vector3.zero;
            _visual.localScale = _rises ? Vector3.one * _size : Vector3.zero;
            _goal = transform.position;
            _pause = Random.Range(0f, 2f);
        }

        void Update()
        {
            if (Time.time < stasisUntil && _state == State.Walking) { Stride(0, 0); return; }
            float dt = Time.deltaTime;
            _t += dt;
            Vector3 p = transform.position;
            p.y = 0f;
            bool met = _world.Player.Here;
            Vector3 user = User;
            Vector3 toUser = new Vector3(user.x - p.x, 0f, user.z - p.z);
            Vector3 heading = Vector3.zero;

            switch (_state)
            {
                case State.Arriving:
                {
                    float f = Mathf.SmoothStep(0f, 1f, _t / RiseSeconds);
                    if (_rises) _visual.localPosition = Vector3.down * (_height * (1f - f));
                    else _visual.localScale = Vector3.one * (_size * Mathf.Clamp01(_t / 0.5f));
                    _shadow.Fade = _rises ? f : Mathf.Clamp01(_t / 0.5f);
                    if (_t >= (_rises ? RiseSeconds : 0.5f)) { _state = State.Walking; _t = 0f; _visual.localScale = Vector3.one * _size; _shadow.Fade = 1f; }
                    if (_mode == Mode.Chase && met) heading = toUser;
                    break;
                }
                case State.Walking:
                {
                    float pace = 0f;
                    if (Time.time >= _seekAt) Seek(p, user);
                    if (Time.time >= _thinkAt) Think(p, user);
                    if (_foe != null && !_foe.Up) { Target(null); _seekAt = 0f; }
                    bool battle = _foe != null;
                    Vector3 toFoe = battle ? _foe.transform.position - p : Vector3.zero;
                    toFoe.y = 0f;
                    if (Time.time < _flinchUntil) { }
                    else if (battle)
                    {
                        heading = toFoe;
                        float d = toFoe.magnitude;
                        if (!_still && d > (_role == "shoot" ? _stop : _radius + _foe._radius + 0.35f)) pace = _speed * (_paced ? 1f : d > 6f ? 2f : 1.4f);
                        _pause = 0.5f;
                    }
                    else if (Time.time < _scaredUntil && Live(p, user, dt, ref heading, ref pace)) { }
                    else if (_still) { if (_role == "guard" && toUser.magnitude < _sight) heading = toUser; }
                    else if (_mode == Mode.Chase)
                    {
                        if (met) heading = toUser;
                        if (met && toUser.magnitude > (_ally ? _radius + 1.8f : _stop)) pace = _speed;
                    }
                    else if (_mode == Mode.Flee && toUser.magnitude < 7f + _radius)
                    {
                        heading = -toUser;
                        pace = _speed * 2.4f;
                        _goal = p;
                        _pause = 0.5f;
                        _drift = heading.normalized * pace;
                        if (Ordinary) Scare(user, 1.2f);
                    }
                    else if (!Live(p, user, dt, ref heading, ref pace)) Roam(p, user, _centre, 9f, dt, ref heading, ref pace);
                    if (!battle && pace <= 0f && Time.time >= _flinchUntil) { _drift = Vector3.zero; Idle(met, toUser, ref heading); }
                    if (pace > 0f && heading.sqrMagnitude > 0.0001f) p += Steer(p, heading.normalized) * (pace * dt);
                    if (!_still) p += _apart * dt;
                    if (battle) Fight(toFoe, _foe);
                    else if (!met) _windupUntil = -1f;      // a blow begun at somebody who has gone is not struck when they are back
                    else if (!_ally && (_role == "attack" || _role == "shoot")) Fight(toUser, null);
                    if (p.magnitude > World.Radius - 4f) p = p.normalized * (World.Radius - 4f);
                    if (!battle && _mode != Mode.Chase && !Passable(p)) { p = new Vector3(transform.position.x, 0f, transform.position.z); _goal = p; _drift = Vector3.zero; }
                    if (_mode == Mode.Flee) _centre = Vector3.Lerp(_centre, p, dt * 0.5f);

                    _going = pace;
                    Animate(pace, dt);
                    if (_rises && _t > _nextSound)
                    {
                        _nextSound = _t + Random.Range(5f, 12f);
                        Sfx.Play("groan", p + Vector3.up * (_height * 0.9f), 0.5f, Random.Range(0.8f, 1.2f));
                    }
                    Struck();
                    break;
                }
                case State.Falling:
                {
                    float f = Mathf.Clamp01(_t / FallSeconds);
                    _visual.localRotation = Quaternion.AngleAxis(86f * f * f, _fallAxis);
                    if (_t >= FallSeconds)
                    {
                        _state = State.Down;
                        _t = 0f;
                        Sfx.Play("thud", transform.position, 0.7f, Mathf.Clamp(1.4f / Mathf.Max(_height, 0.5f), 0.5f, 1.4f));
                    }
                    break;
                }
                case State.Down:
                    if (_t > LieSeconds) _visual.localPosition = Vector3.down * ((0.4f + _radius) * (_t - LieSeconds) / SinkSeconds);
                    _shadow.Fade = 1f - Mathf.Clamp01((_t - LieSeconds) / SinkSeconds);
                    if (_t >= LieSeconds + SinkSeconds)
                    {
                        _state = State.Gone;
                        _t = 0f;
                        _wait = Random.Range(1.5f, 4f);
                        _renderer.enabled = false;
                        _shadow.Fade = 0f;
                    }
                    break;
                case State.Gone:
                    if (StayDown) { if (!Awaited) Destroy(gameObject); return; }
                    if (_t >= _wait && (met || _mode != Mode.Chase))        // (it comes back for somebody)
                    {
                        if (_mode == Mode.Chase)
                        {
                            // comes back from a new direction, mostly from where the user is looking
                            Vector3 look = _world.Player.Look;
                            float facing = Mathf.Atan2(look.x, look.z);
                            float angle = facing + Random.Range(-1.9f, 1.9f);
                            p = new Vector3(user.x + Mathf.Sin(angle) * _home, 0f, user.z + Mathf.Cos(angle) * _home);
                            if (p.magnitude > World.Radius - 4f) p = p.normalized * (World.Radius - 4f);
                            heading = new Vector3(user.x - p.x, 0f, user.z - p.z);
                        }
                        else
                        {
                            p = _centre;
                        }
                        transform.position = p;
                        Arrive();
                    }
                    break;
            }

            float ground = _world.SurfaceHeight(p.x, p.z);
            float water = _world.Terrain.WaterY;
            if (!float.IsNaN(water)) ground = Mathf.Max(ground, water - _height * 0.4f);   // wades, but does not walk the sea bed
            p.y = (_lift > 0f ? ground : Footing(p, ground, dt)) + _lift;
            transform.position = p;
            if ((_state == State.Arriving || _state == State.Walking) && heading.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(heading), 1f - Mathf.Exp(-dt * 5f));
        }

        float _stands;              // the height of what it stands on
        bool _onDeck, _dropping;    // on the deck of a raised road; on its way down from one

        /// <summary>What it stands on: the ground, or a deck it walked or was put on to.</summary>
        float Footing(Vector3 p, float ground, float dt)
        {
            if (!_onDeck && !_dropping && (_world.Roads == null || !_world.Roads.HasDecks)) return _stands = ground;
            float on = _world.Footing(new Vector3(p.x, _stands, p.z), ground);
            if (_onDeck && _stands - on > World.Step) _dropping = true;
            _onDeck = on > ground;
            if (_dropping) { on = Mathf.Max(on, _stands - 8f * dt); _dropping = on > ground && !_onDeck; }
            return _stands = on;
        }

        /// <summary>Out for a walk it does not step off the side of a bridge, nor in under one with no room for it.</summary>
        bool Passable(Vector3 p)
        {
            if (_lift > 0f || _world.Roads == null || !_world.Roads.HasDecks) return true;
            Vector3 from = transform.position, to = new Vector3(p.x, _stands, p.z);
            from.y = _stands;
            if (_onDeck && _world.Footing(to, float.NegativeInfinity) < _stands - World.Step && _world.SurfaceHeight(p.x, p.z) < _stands - World.Step) return false;
            float room = _world.Roads.Headroom(to);
            return room >= _height || room >= _world.Roads.Headroom(from) - 0.001f;
        }

        static readonly RaycastHit[] Feelers = new RaycastHit[4];

        /// <summary>
        /// Two feelers ahead, left and right: walls, solid scenery and parked cars are walked round,
        /// not through. Living things and loose props are ignored (they get knocked aside or knock it down).
        /// </summary>
        Vector3 Steer(Vector3 p, Vector3 heading)
        {
            Vector3 eye = p + Vector3.up * (Mathf.Clamp(_height * 0.5f, 0.3f, 2f) + _lift);      // a flyer looks where it flies
            float reach = _radius + 1.2f;
            if (!Blocked(eye, heading, reach)) return heading;
            Vector3 left = Quaternion.Euler(0f, -50f, 0f) * heading, right = Quaternion.Euler(0f, 50f, 0f) * heading;
            bool l = Blocked(eye, left, reach), r = Blocked(eye, right, reach);
            if (!l && !r) return (GetInstanceID() & 1) == 0 ? left : right;
            if (!l) return left;
            if (!r) return right;
            return Quaternion.Euler(0f, 100f, 0f) * heading;
        }

        bool Blocked(Vector3 from, Vector3 direction, float reach)
        {
            int n = Physics.RaycastNonAlloc(from, direction, Feelers, reach, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Feelers[i].collider;
                if (c == _collider || c is MeshCollider || c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue;
                if (c.GetComponentInParent<Creature>() != null || c.GetComponentInParent<Prop>() != null) continue;
                return true;
            }
            return false;
        }

        float stasisUntil;
        public void Stasis(float seconds) { stasisUntil = Mathf.Max(stasisUntil, Time.time + Mathf.Clamp(seconds, 0, 10)); }

        /// <summary>Poses the legs: where in the step they are, and how far they reach (0 stands still).</summary>
        void Stride(float phase, float reach)
        {
            if (_stride <= 0f && _wing <= 0f && _wave <= 0f) return;
            _props.SetVector(GaitId, new Vector4(phase, _stride * reach, _legs, _fourLegs));
            _props.SetVector(FlexId, Flex());
            _renderer.SetPropertyBlock(_props);
        }

        Prop _struckWith;       // in the swing that still goes on

        /// <summary>
        /// Hit by something the user is swinging: held things are moved by hand, so physics never reports them. One blow is one hit,
        /// however long it takes to go through. It is over when it is clear of them, or the arm has slowed: somebody big is not got clear of.
        /// </summary>
        void Struck()
        {
            bool clear = true;
            foreach (Prop prop in _world.Props.All)
            {
                if (prop == null || prop.Holder == null || prop.Visual == null) continue;
                Vector3 swing = prop.Holder.Swing;
                if (swing.magnitude < 1.3f) continue;
                Vector3 grip = prop.Visual.position, tip = grip + prop.Visual.up * prop.Length;
                if (Touches(tip) || Touches((grip + tip) * 0.5f) || Touches(grip))
                {
                    if (prop == _struckWith) { clear = false; continue; }
                    _struckWith = prop;
                    Rules.Subject struck = Rules.Of(this);
                    struck.Amount = Mathf.Max(prop.Def.Damage, 1f) * Mathf.Clamp(swing.magnitude * 0.4f, 0.5f, 3f);
                    if (!_world.Rules.Fire("hit", struck)) Knock(swing);
                    return;
                }
            }
            if (clear) _struckWith = null;
        }

        bool Touches(Vector3 point)
        {
            Vector3 local = point - transform.position;
            return local.y > -0.1f && local.y < _height + 0.1f && new Vector2(local.x, local.z).magnitude < _radius + 0.12f;
        }

        void OnCollisionEnter(Collision collision)
        {
            if (_state != State.Arriving && _state != State.Walking) return;
            Prop prop = collision.collider.GetComponentInParent<Prop>();
            if (prop != null && prop.Side.Length > 0 && prop.GroupId == "shot")
            {
                // fired by a creature with a team: it strikes that team's enemies and nobody else
                if (!Opposed(prop.Side, this)) return;
                Blow(prop.Damage, prop.transform.position - prop.Body.linearVelocity.normalized);
                Destroy(prop.gameObject);
                return;
            }
            if (prop == null || collision.relativeVelocity.magnitude < 2f || prop.Hostile) return;   // its own side's shots pass it by
            HeldItemRuntime payload = prop.GetComponent<HeldItemRuntime>();
            if (payload != null && payload.Profile.Action == "payload" && payload.Armed) { payload.Detonate(); return; }
            Vector3 away = transform.position - prop.transform.position;
            Rules.Subject hit = Rules.Of(this);
            hit.Amount = prop.GroupId == "shot" ? prop.Damage : collision.relativeVelocity.magnitude * 0.25f * Mathf.Clamp(prop.Body != null ? prop.Body.mass : 1f, 0.2f, 4f);
            bool taken = _world.Rules.Fire("hit", hit);
            if (prop.GroupId == "shot") Destroy(prop.gameObject);
            if (!taken) Knock(away);
        }

        /// <summary>Something ran or crashed into it: a rule for being hit has its say, and otherwise it goes down.</summary>
        public void Struck(Vector3 away)
        {
            if (_state != State.Arriving && _state != State.Walking) return;
            Rules.Subject hit = Rules.Of(this);
            hit.Amount = Mathf.Max(2f, away.magnitude * 0.3f);
            if (!_world.Rules.Fire("hit", hit)) Knock(away);
        }

        /// <summary>Knocks it flat, falling in the given direction.</summary>
        public void Knock(Vector3 direction, bool quiet = false)
        {
            if (_state != State.Arriving && _state != State.Walking) return;
            Target(null);
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) direction = -transform.forward;
            _fallAxis = Quaternion.Inverse(transform.rotation) * Vector3.Cross(Vector3.up, direction.normalized);
            _visual.localPosition = Vector3.zero;
            _visual.localScale = Vector3.one * _size;
            _state = State.Falling;
            _t = 0f;
            _collider.enabled = false;
            _pace = 0f;
            _sit = _graze = 0f;
            _drift = Vector3.zero;
            _mood = Mood.Stand;
            Stride(0f, 0f);
            Vector3 chest = transform.position + Vector3.up * (_height * 0.7f);
            Color a = _rises ? new Color(0.55f, 0.85f, 0.3f) : new Color(1f, 0.9f, 0.5f), b = _rises ? new Color(0.25f, 0.4f, 0.15f) : Color.white;
            Fx.Burst(chest, a, b, 22, 3f, 0.06f * Mathf.Clamp(_height, 0.6f, 3f), 0.6f, 0.8f, false);
            Sfx.Play("pop", chest, 0.8f, 0.7f);
            if (quiet) return;      // brought down by another creature: not the user's to count
            _downed++;
            _world.Emit(_downed == 1 ? _def.Id.Replace('_', ' ') + " down" : _downed + " down");
        }
    }
}
