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
                Spectator = SpectatorCamera.Of(transform, World, Authority.Wearer);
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
            if (Spectator != null && (!Watch.Watch || RoomState != "active"))
                Spectator.SetVisible(false);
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
