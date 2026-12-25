using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>
    /// The world on the Mac that whoever wears the headset plays in: docs/hosted-play.md, "The room". It is there as long as somebody may come, and stands until they are in
    /// it. Each has a new one, and nothing of it is left for the next. Nobody sees it here.
    /// </summary>
    public sealed class HostWorld : MonoBehaviour
    {
        Func<IAuthority, HostedWorld> _speaks;
        HostedWorld _up;
        string _whose;

        public World World { get; private set; }
        public Authority Authority { get; private set; }
        public SpectatorCamera Spectator { get; private set; }
        public WatchGrant Watch => _up != null ? _up.Watch : default;
        /// <summary>What a friend here has sent the wearer to see, what of it is on show in this world, and where more of it may go (#288).</summary>
        public Offers Offers => _up?.Offers;
        public PlayAlong Along { get; private set; }
        /// <summary>The toy car that a friend here drives (#289): what the service says of it. Where it is, is Authority's.</summary>
        public RoverAsks Rover => _up?.Rover;
        public Places Places { get; private set; }
        const float Looks = 0.25f;
        Hat.Finder _finder;
        float _look;
        /// <summary>It is known to the service, which lets nobody in before.</summary>
        public bool Connected => _up.Connected;
        public string RoomState => _up.RoomState;

        /// <param name="speaks">Makes the one that speaks with the service for a world.</param>
        public static HostWorld Of(Transform parent, Func<IAuthority, HostedWorld> speaks)
        {
            var it = new GameObject("Hosted world").AddComponent<HostWorld>();
            it.transform.SetParent(parent, false);
            it._speaks = speaks;
            it.Begin();
            return it;
        }

        void Begin()
        {
            Library.ForgetMade();
            World = new GameObject("World").AddComponent<World>();
            World.transform.SetParent(transform, false);
            World.Init(null, null);
            World.Roads = new RoadSystem(World);
            Authority = Authority.Of(World, new Ledger());
            _up = _speaks(Authority);
            _up.WatchChanged += OnWatchChanged;
            Authority.Speaks(_up);
            Along = new PlayAlong(World);
            Places = new Places(World, Authority.Wearer);
            _finder = new Hat.Finder(World);
            PlayAlong along = Along;
            _up.Offers.Began += effect => along.Show(effect);
            _up.Offers.Ended += (id, _) => along.Over(id);
            Authority authority = Authority;
            RoverAsks rover = _up.Rover;
            rover.Began += call => authority.SetsDown(call).Gone += () => rover.End("gone");
            rover.Ended += _ => authority.TakesAway();
            _up.Start();
            _whose = null;
        }

        void OnWatchChanged(WatchGrant grant)
        {
            if (!grant.Watch)
            {
                DropSpectator();
                return;
            }
            if (Spectator == null && World != null && Authority != null)
            {
                Authority authority = Authority;
                Spectator = SpectatorCamera.Of(transform, World, Authority.Wearer);
                Spectator.Car = () => authority != null ? authority.Rover : null;
            }
        }

        void DropSpectator()
        {
            if (Spectator == null) return;
            Spectator.SetVisible(false);
            Destroy(Spectator.gameObject);
            Spectator = null;
        }

        void Leave()
        {
            DropSpectator();
            Along.Dispose();
            if (_up != null)
            {
                _up.WatchChanged -= OnWatchChanged;
                _up.Dispose();
            }
            DestroyImmediate(Authority);        // the engine's clock is as it was, before anybody else takes it
            World.Props.SetGravity(1f);
            World.gameObject.SetActive(false);
            Object.Destroy(World.gameObject);
        }

        void Update()
        {
            string whose = _up.Participant;
            if (_whose != null && whose != _whose)
            {
                SessionLog.Write("hosted_world", "what", "anew");
                Leave();
                Begin();
            }
            else _whose = whose;
            PlaysAlong(PlayAlong.Passed);
            if (Spectator != null && (!Watch.Watch || RoomState != "active"))
                Spectator.SetVisible(false);
        }

        /// <summary>What is on show goes on, and what can't any more is ended here: only this world knows that its thing was taken, or that something stands in its way.</summary>
        void PlaysAlong(float dt)
        {
            Along.Tick(dt);
            if (Along.Count == 0 || (_look -= dt) > 0f) return;
            _look = Looks;
            for (int i = Along.Count - 1; i >= 0; i--)
            {
                Effect effect = Along.At(i);
                if (Places.Ends(effect, _finder) is string why) _up.Offers.End(effect.Id, why);
            }
        }

        /// <summary>It is over at once, with all that it had changed of the engine.</summary>
        public void End()
        {
            Leave();
            Library.ForgetMade();
            enabled = false;
            Destroy(gameObject);
        }
    }
}
