using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// Pictures of the host's screens: `check.sh look host`, or `build host` for those of a real player. Every state that the home
    /// screen can be in is played to it, as there is nothing in this version that could be in one. Only a run that was started for
    /// pictures can get here, and its settings are in a profile of its own.
    /// </summary>
    public sealed partial class SnapshotRunner
    {
        /// <summary>It is the host's screens that are asked for, and not a world. No app is opened but the one that the pictures are of.</summary>
        public static bool OfHost { get; private set; }

        /// <summary>A small window, one as large as a laptop's screen has dots, and one that is wider and one that is higher than they are.</summary>
        static readonly Vector2Int[] Windows = { new Vector2Int(1280, 720), new Vector2Int(2560, 1440), new Vector2Int(1720, 720), new Vector2Int(1440, 1080) };

        sealed class Played : IReadiness
        {
            public readonly Standing[] Is = new Standing[4];
            public Standing Of(Part part) => Is[(int)part];
            public void Mend(Part part) { }

            public Played(Standing service = default, Standing speech = default, Standing provider = default, Standing headset = default)
            {
                Is[0] = service; Is[1] = speech; Is[2] = provider; Is[3] = headset;
            }
        }

        static Standing As(string state, string code = null, string message = null, bool retry = false, float? seen = null) =>
            new Standing { State = state, Code = code, Message = message, Retry = retry, Seen = seen };

        static readonly Dictionary<string, IReadiness> States = new Dictionary<string, IReadiness>
        {
            ["this-version"] = null,       // what this copy says by itself, with no service in it
            ["starting"] = new Played(As("starting"), As("loading"), As("unknown", "not_asked"), As("closed")),
            ["starting-again"] = new Played(As("starting", "again", "The service stopped by itself."), As(null), As(null), As("absent", null, "This version can't connect to a headset yet.")),
            ["already-open"] = new Played(As("failed", "already_running", "ImagineVR is already running for this user.", true), As(null), As(null), As("absent", null, "This version can't connect to a headset yet.")),
            ["ready"] = new Played(As("ready"), As("ready"), As("ready"), As("open", seen: 0.4f)),
            ["setup-needed"] = new Played(As("degraded"), As("missing", "no_weights"), As("not_ready", "no_key", "Add your OpenRouter key to build worlds."), As("open")),
            ["error-to-try-again"] = new Played(As("failed", "cannot_listen", "This Mac gave the service no port to listen on.", true), As(null), As(null), As(null)),
            ["error-for-good"] = new Played(As("failed", "wrong_catalog", "The app and its service are not of the same version. Install ImagineVR again."), As("failed", "load_failed", null, true), As("not_ready", "provider_down", "OpenRouter has a problem of its own. Your next request asks it again."), As("open", seen: 47f)),
            ["never-answers"] = new Played(),
            ["long-texts"] = new Played(
                As("failed", "data_folder", "The folder /Users/somebody-with-a-long-name/Library/Application Support/ImagineVR/service can't be written to. Make room on the disk, or see who owns it, and then try it again. Nothing that you made is lost.", true),
                As("failed", "library", "A library that speech needs can't be loaded on this Mac. Typing works as before, and everything else goes on.", true),
                As("not_ready", "model_unavailable", "OpenRouter doesn't offer some-maker/a-model-with-a-remarkably-long-name-2026-preview any more. Choose another one, and the next request is built with that."),
                As("open", null, "None has connected yet. Put the Quest on the same private Wi-Fi as this Mac, and keep both of them awake while you wait for it to be found.")),
        };

        RenderTexture _window;
        double _hostTime;

        /// <summary>What goes wrong in a frame is only logged, and the pictures of it are taken all the same: the run has failed.</summary>
        void Threw(string message, string stack, LogType type)
        {
            if (type == LogType.Exception && stack.Contains("ImagineVR.")) _code = Mathf.Max(_code, 1);
        }

        IEnumerator ShootHost()
        {
            Application.logMessageReceived += Threw;
            HostApp.Made = () => new HostService { Without = "The part of ImagineVR that builds and listens is not in this copy. You can look around, and nothing can be built." };
            // nothing is lit up because of where the mouse of this computer happens to be
            if (Mouse.current != null) InputSystem.DisableDevice(Mouse.current);
            foreach (Vector2Int size in Windows)
            {
                Width = size.x;
                Height = size.y;
                string at = Width + "x" + Height + "_";
                _window = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };

                HostApp host = Open();
                foreach (float t in new[] { 0f, 0.35f, 0.8f, 1.2f, 1.5f, 1.8f, 2.1f, 2.5f, 2.7f, 2.85f, 2.99f })
                    yield return Picture(host, at + "opening-" + t.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), t);
                yield return Close(host);

                var settings = new HostSettings(Path.Combine(ImagineApp.Data, "host.json")) { ReduceMotion = true };
                settings.Keep();
                host = Open();
                yield return Picture(host, at + "opening-reduced-motion", 1f);
                yield return Close(host);
                settings.ReduceMotion = false;
                settings.SkipOpening = true;
                settings.Keep();

                host = Open();
                foreach (KeyValuePair<string, IReadiness> state in States)
                {
                    host.Readiness = state.Value ?? host.Service;
                    yield return Picture(host, at + "home-" + state.Key, _hostTime);
                    if (state.Key == "never-answers") yield return Picture(host, at + "home-" + state.Key + "-after-a-while", _hostTime + Told.Patience);
                }
                host.Readiness = States["error-to-try-again"];
                yield return Focused(host, at + "home");
                host.Readiness = host.Service;
                foreach (HostPage page in new[] { HostPage.Hosting, HostPage.Settings, HostPage.Help })
                {
                    host.Screens.Go(page);
                    yield return Focused(host, at + page.ToString().ToLowerInvariant());
                }
                yield return Close(host);
                yield return Setups(at, size == Windows[0]);
                settings.SkipOpening = false;
                settings.Keep();
                _window.Release();
                Destroy(_window);
            }
            yield return ShootSpectator();
            Application.logMessageReceived -= Threw;
        }

        /// <summary>A local pose in a small world to check that the built player draws the wearer meshes and the eye view.</summary>
        IEnumerator ShootSpectator()
        {
            var stage = new GameObject("Spectator picture");
            World world = stage.AddComponent<World>();
            world.Init(null, null);
            world.Apply(Statement.Make("sky", "preset", "clear_noon", "t", 0.2));
            world.Apply(Statement.Make("terrain", "type", "flat", "material", "grass", "t", 0.2));
            while (world.Terrain.Generating) yield return null;
            world.Apply(Statement.Make("spawn", "asset", "pine_tree", "at", HostedState.Numbers(-3f, 0f, 6f)));
            world.Apply(Statement.Make("spawn", "asset", "pine_tree", "at", HostedState.Numbers(2f, 0f, 9f)));
            yield return new WaitForSeconds(1.6f);      // the first light lifts from the dark room
            Proxy wearer = Proxy.Of(world);
            SpectatorCamera view = SpectatorCamera.Of(stage.transform, world, wearer);
            var pose = new Wearer
            {
                Focus = true, Tracked = true, Head = Vector3.up * 1.6f, Turn = Quaternion.Euler(7f, 0f, 0f),
                Left = new Wearer.Hand { Tracked = true, At = new Vector3(-0.28f, 1.32f, 0.66f), Turn = Quaternion.identity, Points = Quaternion.identity },
                Right = new Wearer.Hand { Tracked = true, At = new Vector3(0.28f, 1.38f, 0.6f), Turn = Quaternion.identity, Points = Quaternion.identity }
            };

            foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Eyes, SpectatorCamera.ViewMode.Follow })
            {
                wearer.Posed(pose, 0);
                view.SetMode(mode);
                view.SetVisible(true);
                yield return null;
                yield return null;
                string name = "spectator-" + mode.ToString().ToLowerInvariant();
                Texture2D picture = SavedPicture(view.Texture, Path.Combine(OutputDir, name + ".png"));
                if (picture.GetPixel(picture.width * 9 / 10, picture.height * 9 / 10).grayscale < 0.15f)
                {
                    Debug.LogError("Snapshot: failed " + name + ": the sky and world should be lit");
                    _code = Mathf.Max(_code, 1);
                }
                Destroy(picture);
                Note("host", name, "file", name + ".png");
                view.SetVisible(false);
            }
            Destroy(stage);
            yield return null;
        }

        HostApp Open()
        {
            _hostTime = 0.0;
            HostApp host = new GameObject("Host").AddComponent<HostApp>();
            host.Clock = () => _hostTime;
            host.Camera.targetTexture = _window;
            return host;
        }

        IEnumerator Close(HostApp host)
        {
            host.Camera.targetTexture = null;
            Destroy(host.gameObject);
            yield return null;
        }

        /// <summary>One for every button that the keyboard comes to.</summary>
        IEnumerator Focused(HostApp host, string name)
        {
            yield return null;
            yield return null;
            for (int i = 0; i < host.Screens.Order.Count; i++)
            {
                yield return Picture(host, name + "-focus-" + (i + 1), _hostTime);
                host.Screens.Step(false);
            }
        }

        IEnumerator Picture(HostApp host, string name, double time)
        {
            _hostTime = time;
            yield return null;      // seen, then laid out for the window, then drawn
            yield return null;
            yield return null;
            Destroy(Drawn(host.Camera, Path.Combine(OutputDir, name + ".png")));
            Note("host", name, "file", name + ".png");
        }
    }
}
