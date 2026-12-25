using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What a friend at the Mac sends the wearer to see (#288): how it looks. The pictures are left in $CHECK_OUT/play-along, to be looked at.</summary>
    public sealed class PlayAlongTests
    {
        static readonly string[] Field =
        {
            "{'op':'sky','preset':'clear_noon','t':0.1}",
            "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
        };

        World _world;

        [TearDown]
        public void Over()
        {
            Library.ForgetMade();
            if (_world != null) Object.DestroyImmediate(_world.gameObject);
            _world = null;
        }

        /// <summary>A world by itself, with nobody in it, which goes on by the engine's own clock.</summary>
        IEnumerator Build(IEnumerable<string> lines)
        {
            _world = new GameObject("World").AddComponent<World>();
            _world.Init(null, null);
            _world.Roads = new RoadSystem(_world);
            foreach (string line in lines)
            {
                for (int i = 0; i < 2000 && _world.Terrain.Generating; i++) yield return null;
                Says(line);
            }
            for (int i = 0; i < 2000 && _world.Terrain.Generating; i++) yield return null;
            yield return Passes(2.5f);
        }

        void Says(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Passes(float seconds) { for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until;) yield return null; }

        /// <summary>A picture of the world from there, `down` degrees down.</summary>
        internal static void Photo(string name, World world, Vector3 from, Vector3 to, float wide = 60f, int w = 1280, int h = 720, string folder = "play-along")
        {
            var target = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            Camera camera = new GameObject("Photographer").AddComponent<Camera>();
            try
            {
                camera.enabled = false;
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.farClipPlane = 900f;
                camera.nearClipPlane = 0.05f;
                camera.fieldOfView = wide;
                camera.transform.position = from;
                camera.transform.LookAt(to);
                camera.targetTexture = target;
                camera.Render();
                RenderTexture was = RenderTexture.active;
                RenderTexture.active = target;
                var into = new Texture2D(w, h, TextureFormat.RGB24, false);
                into.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                into.Apply();
                RenderTexture.active = was;
                if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept)
                {
                    Directory.CreateDirectory(Path.Combine(kept, folder));
                    File.WriteAllBytes(Path.Combine(kept, folder, name + ".png"), into.EncodeToPNG());
                }
                Object.DestroyImmediate(into);
            }
            finally
            {
                camera.targetTexture = null;
                Object.DestroyImmediate(camera.gameObject);
                target.Release();
            }
        }

        static Effect Sends(string kind, uint seed, int ms, int i = 0, params Vector3[] points)
        {
            var e = new Effect { Id = Guid.NewGuid().ToString("N").Substring(0, 16), Kind = kind, G = 1, Seed = seed, Ms = ms, I = i };
            e.Points.AddRange(points);
            return e;
        }

        static Effect[] OneOfEach(World world, int wears) => new[]
        {
            Sends(Effect.Ducks, 7, 15000, 0, new Vector3(-7.5f, 0f, -6f), new Vector3(-4f, 0f, -6f)),      // right across the way of the ball
            Sends(Effect.Hat, 9, 15000, wears),
            Sends(Effect.Fireflies, 81321, 14000, 0, new Vector3(-6f, 0f, -3f), new Vector3(-6f, 0f, -9f)),
            Sends(Effect.Fireflies, 5, 12000, 0, new Vector3(2f, 0f, 4f)),
        };

        [UnityTest]
        public IEnumerator ThereIsNothingOfThemInTheWorldButWhatIsSeen()
        {
            using var mac = new OwnWorld();
            mac.HasLease = true;
            yield return Stands(mac, OwnWorld.Goal);
            yield return Later(mac, 1.5f);
            Prop ball = mac.Only("ball");
            var along = new PlayAlong(mac.World);
            int colliders = Object.FindObjectsByType<Collider>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length, kept = mac.Commits.Count;
            long rev = mac.Authority.Revision;
            string Saved() => string.Join("\n", System.Text.Encoding.UTF8.GetString(mac.Authority.Snapshot()).Split('\n').Skip(1).Where(line => !line.Contains("\"k\":\"now\"")));
            string save = Saved(), statements = mac.Authority.Statements(), chance = JsonUtility.ToJson(UnityEngine.Random.state);
            foreach (Effect each in OneOfEach(mac.World, ball.Number)) along.Show(each);
            Assert.AreEqual(4, along.Count);
            Sight[] looks = Enumerable.Range(0, 4).Select(i => along.LooksOf(along.At(i).Id)).ToArray();
            for (int i = 0; i < 124; i++) along.Tick(0.1f);
            Assert.Greater(looks.Sum(each => each.Said), 3, "the ducks and the hat are heard");
            Assert.AreEqual(3, along.Count, "the light was for 12 s");
            Assert.AreEqual(chance, JsonUtility.ToJson(UnityEngine.Random.state), "what happens by chance in the world would happen otherwise");
            yield return Later(mac, 0.5f);
            Transform root = mac.World.transform.Find("Play along");
            CollectionAssert.IsSubsetOf(root.GetComponentsInChildren<Component>(true).Select(each => each.GetType()).Distinct(), new[] { typeof(Transform), typeof(AudioSource), typeof(MeshFilter), typeof(MeshRenderer) });
            Assert.AreEqual(colliders, Object.FindObjectsByType<Collider>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length);
            Assert.AreEqual((rev, kept), (mac.Authority.Revision, mac.Commits.Count), "it is nothing that has happened");
            Assert.AreEqual(save, Saved(), "it is in the save");
            Assert.AreEqual(statements, mac.Authority.Statements(), "the builder would hear of it");
            for (int i = 0; i < 30; i++) along.Tick(0.4f);
            Assert.AreEqual(0, along.Count);
            yield return null;
            Assert.AreEqual(0, root.childCount, "something is left of it");
            along.Dispose();
        }

        static IEnumerator Stands(OwnWorld mac, IEnumerable<string> lines)
        {
            foreach (string line in lines)
            {
                yield return PlayedService.Until(() => { mac.World.Shows(); return mac.Authority.Stands && !mac.World.Terrain.Settling; }, "the ground is there");
                mac.Play(line);
            }
            yield return PlayedService.Until(() => { mac.World.Shows(); return mac.Authority.Stands && !mac.World.Terrain.Settling; }, "all of it is there");
        }

        static IEnumerator Later(OwnWorld mac, float seconds)
        {
            for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until;) { mac.World.Shows(); yield return null; }
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator AGameEndsTheSameWithAndWithoutThem()
        {
            var ends = new List<(string Save, string Score, string Changes)>();
            foreach (bool sent in new[] { false, true })
            {
                using var mac = new OwnWorld();
                mac.HasLease = true;
                // (ground that nobody gave a seed gets one by chance)
                yield return Stands(mac, OwnWorld.Goal.Select(line => line.Replace("'type':'flat',", "'type':'flat','seed':5,")));
                yield return Later(mac, 1.5f);
                var along = new PlayAlong(mac.World);
                Prop ball = mac.Only("ball");
                if (sent) foreach (Effect each in OneOfEach(mac.World, ball.Number)) along.Show(each);
                int before = mac.Commits.Count;
                mac.Kick("ball", new Vector3(0f, 0.4f, -7.5f));
                string saved = null;
                for (float until = Time.realtimeSinceStartup + 20f; mac.World.Objects.Get("cup") == null && !mac.World.Props.All.Any(p => p != null && p.GroupId == "cup");)
                {
                    Assert.Less(Time.realtimeSinceStartup, until, "the ball did not get there" + (sent ? ": the ducks are in its way" : ""));
                    along.Tick(PlayAlong.Passed);
                    mac.World.Shows();
                    yield return null;
                }
                for (float until = Time.realtimeSinceStartup + 2.5f; Time.realtimeSinceStartup < until;) { along.Tick(PlayAlong.Passed); mac.World.Shows(); yield return null; }
                Assert.AreEqual(sent ? 4 : 0, along.Count, "they were to be there all the while");
                // where a ball lies in the end is a matter of the frames that the engine had
                ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
                ball.transform.SetPositionAndRotation(new Vector3(-6f, 0.5f, -9f), Quaternion.identity);
                ball.Park();
                yield return Later(mac, 0.3f);
                saved = string.Join("\n", System.Text.Encoding.UTF8.GetString(mac.Authority.Snapshot()).Split('\n').Skip(1).Where(line => !line.Contains("\"k\":\"now\"") && !line.Contains("\"ball\"")));
                // (things are numbered on and on, in one world after the other)
                var numbers = new List<string>();
                saved = Regex.Replace(saved, "(?<=\"(i|first)\":)\\d+", m => { if (!numbers.Contains(m.Value)) numbers.Add(m.Value); return "#" + numbers.IndexOf(m.Value); });
                string score = MiniJson.Serialize(mac.World.Play.Progress().Under("vars"));
                string changes = string.Join(" ", mac.Changes(null, before).Select(each => each.Text("c")).Where(c => c != "set").Concat(mac.Events(null, before).Select(each => each.Text("act"))));
                ends.Add((saved, score, changes));
                along.Dispose();
                Library.ForgetMade();
                yield return null;
            }
            StringAssert.Contains("score", ends[0].Score);
            Assert.AreEqual(ends[0].Score, ends[1].Score);
            Assert.AreEqual(ends[0].Changes, ends[1].Changes);
            Assert.AreEqual(ends[0].Save, ends[1].Save);
        }

        static readonly string[] Wear = { "horse", "dog", "cat", "chicken", "oak_tree", "pine_tree", "car", "street_lamp", "table", "boulder", "snowman", "barrel", "cow", "giraffe", "person", "rabbit", "elephant", "mailbox" };

        /// <summary>One of each, in rows of six.</summary>
        static IEnumerable<string> Yard => Wear.Select((asset, k) => "{'op':'spawn','id':'w" + k + "','asset':'" + asset + "','at':["
            + ((k % 6 - 2.5f) * 3.2f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + ",0," + (8 + k / 6 * 8) + "]}");

        [UnityTest]
        public IEnumerator AHatSitsOnWhatWearsItAndLeansWithIt()
        {
            yield return Build(Field.Concat(Yard));
            var along = new PlayAlong(_world);
            var finder = new Hat.Finder(_world);
            var wrong = new List<string>();
            var probe = new GameObject("Probe").AddComponent<MeshCollider>();
            probe.transform.SetParent(_world.transform, false);
            for (int j = 0; j < Wear.Length; j++)
            {
                Group g = _world.Objects.Get("w" + j);
                int number = g != null && g.Items.Count > 0 ? g.Items[0].Number : Creature.All.First(c => c.GroupId == "w" + j).Number;
                Effect sent = Sends(Effect.Hat, 9, 15000, number);
                along.Show(sent);
                var hat = (Hat)along.LooksOf(sent.Id);
                hat.Show(3f, 15f);
                Assert.IsTrue(finder.Find(number, out Hat.Thing thing), Wear[j]);
                // the engine's own ray, down through the middle of the hat, onto the thing's own faces
                probe.sharedMesh = thing.Mesh;
                probe.transform.SetPositionAndRotation(thing.At, thing.Turn);
                probe.transform.localScale = thing.Scale;
                Physics.SyncTransforms();
                Vector3 up = hat.Upright;
                bool on = probe.Raycast(new Ray(hat.Rim + up * (hat.Wide * 3f), -up), out RaycastHit hit, hat.Wide * 6f);
                float reaches = on ? Vector3.Dot(hit.point - hat.Rim, up) / hat.Wide : float.NaN, slopes = on ? Vector3.Angle(hit.normal, up) : float.NaN;
                Debug.Log("HAT " + Wear[j] + " reaches in " + reaches.ToString("0.00") + ", leans " + Vector3.Angle(up, Vector3.up).ToString("0") + ", off by " + slopes.ToString("0"));
                if (!(reaches >= 0f && reaches <= 0.85f)) wrong.Add(Wear[j] + " reaches " + reaches.ToString("0.00") + " into its hat");
                Vector3 aside = (Vector3.right * 1.5f + Vector3.back + Vector3.up * 0.7f) * (hat.Wide * 4f);
                Photo("sits-" + Wear[j], _world, hat.Rim + aside, hat.Rim, 60f, 500, 400);
            }
            CollectionAssert.IsEmpty(wrong);
            along.Dispose();
        }

        /// <summary>The loudest twentieth of a second of a clip, as an even level.</summary>
        static float Level(AudioClip clip, float volume)
        {
            var data = new float[clip.samples * clip.channels];
            clip.GetData(data, 0);
            int wide = Mathf.Min(data.Length, clip.frequency * clip.channels / 20);
            float sum = 0f, most = 0f;
            for (int i = 0; i < data.Length; i++)
            {
                sum += data[i] * data[i];
                if (i >= wide) sum -= data[i - wide] * data[i - wide];
                most = Mathf.Max(most, sum);
            }
            return Mathf.Sqrt(most / wide) * volume;
        }

        [Test]
        public void WhatIsHeardOfThemIsSofterThanAFootstepAndStartlesNobody()
        {
            Soundscape.PrepareNow();
            // what somebody hears of his own feet, as Soundscape.UserStep plays it, on the softest ground there is
            float[] steps = Enumerable.Range(0, Clatter.Treads).Select(i => Level(Soundscape.Clip(Clatter.TreadAt + i), 0.45f)).ToArray();
            Debug.Log("HEARD steps " + string.Join(" ", steps.Select((x, i) => (Tread)i + " " + x.ToString("0.0000"))));
            float step = steps.Min();
            foreach ((string name, float volume) in new[] { ("quack", 0.105f), ("peep", 0.13f), ("plop", 0.14f) })
            {
                AudioClip clip = Sfx.Get(name);
                var data = new float[clip.samples];
                clip.GetData(data, 0);
                float peak = data.Max(Mathf.Abs), first = data.Take(clip.frequency / 200).Max(Mathf.Abs), end = data.Skip(clip.samples - clip.frequency / 500).Max(Mathf.Abs), level = Level(clip, volume);
                Debug.Log("HEARD " + name + " peak " + (peak * volume).ToString("0.000") + ", level " + level.ToString("0.0000") + " beside a step's " + step.ToString("0.0000") + ", starts at " + (first / peak).ToString("0.00"));
                if (Environment.GetEnvironmentVariable("CHECK_OUT") is string at)
                {
                    Directory.CreateDirectory(Path.Combine(at, "play-along"));
                    File.WriteAllLines(Path.Combine(at, "play-along", name + ".txt"), data.Select(x => (x * volume).ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture)));
                }
                Assert.Less(level, step * 0.8f, name);
                Assert.Less(first, peak * 0.4f, name + " begins with a knock");
                Assert.Less(end, peak * 0.1f, name + " is cut off");
            }
        }

        [UnityTest]
        public IEnumerator TheyAreHeardWhileTheyAreThereAndNeverMoreThanAFew()
        {
            yield return Build(Field.Append("{'op':'spawn','id':'cow','asset':'cow','at':[0,0,6]}"));
            Group herd = _world.Objects.Get("cow");
            int cow = herd != null && herd.Items.Count > 0 ? herd.Items[0].Number : Creature.All.First(c => c.GroupId == "cow").Number;
            var along = new PlayAlong(_world);
            Effect Parade(uint seed) => Sends(Effect.Ducks, seed, 15000, 0, new Vector3(-2.2f, 0f, 3f), new Vector3(2.2f, 0f, 3f));
            int Voices() => _world.transform.Find("Play along").GetComponentsInChildren<AudioSource>().Length;

            // the same for the same seed, by the mother, the others and the last one
            var other = new PlayAlong(_world);
            (Effect one, Effect two) = (Parade(7), Parade(7));
            along.Show(one);
            other.Show(two);
            List<Sight.Cue> cues = along.LooksOf(one.Id).Cues;
            CollectionAssert.AreEqual(cues, other.LooksOf(two.Id).Cues);
            other.Dispose();
            Debug.Log("HEARD cues " + string.Join(" ", cues.Select(c => FormattableString.Invariant($"{c.Name},{c.At:0.00},{c.Volume},{c.Pitch:0.00}"))));
            Assert.IsTrue(cues.Any(c => c.Who == 0 && c.At < 1f) && cues.Any(c => c.Who > 0 && c.Who < Ducks.Many - 1) && cues.Count(c => c.Who == Ducks.Many - 1) >= 4);
            Assert.IsTrue(cues.All(c => c.At < 15f && c.Volume <= (c.Name == "quack" ? 0.105f : 0.13f)), "louder than what the other test has measured, or loud when the world has a sound of its own by that name");

            Effect hat = Sends(Effect.Hat, 9, 15000, cow);
            along.Show(hat);
            (Sight ducks, Sight wears) = (along.LooksOf(one.Id), along.LooksOf(hat.Id));
            int most = 0;
            for (float t = 0f; t < 7f; t += 1f / 72f)
            {
                along.Tick(1f / 72f);
                yield return null;
                most = Mathf.Max(most, ducks.Speaking + wears.Speaking);
            }
            Assert.AreEqual(1, wears.Said, "a hat lands once");
            Assert.Greater(ducks.Said, 2);
            Assert.That(most, Is.InRange(1, 3));
            Assert.AreEqual(3, Voices());

            // sent away in the middle of a word
            along.Clear();
            Effect again = Parade(8);
            along.Show(again);
            ducks = along.LooksOf(again.Id);
            for (int i = 0; i < 200 && ducks.Speaking == 0; i++) { along.Tick(1f / 72f); yield return null; }
            Assert.AreEqual(1, ducks.Speaking);
            along.Clear();
            Assert.AreEqual(0, Voices(), "it is sent away and still speaks");
            int said = ducks.Said;
            for (int i = 0; i < 72; i++) { along.Tick(1f / 72f); yield return null; Assert.AreEqual(0, Voices()); }
            Assert.AreEqual(said, ducks.Said);

            // all of them at once
            Effect crowd = Parade(7);
            along.Show(crowd);
            ducks = along.LooksOf(crowd.Id);
            for (int i = 0; i < 6; i++) ducks.Cues.Add(new Sight.Cue { At = 0.5f, Name = "quack", Volume = 0.05f, Pitch = 1f });
            for (int i = 0; i < 40; i++) along.Tick(1f / 72f);
            Assert.AreEqual(2, ducks.Speaking, "a heap of voices");
            along.Clear();

            // a world that is silent, and somebody who comes when most of it is over
            _world.Quiet = true;
            Effect still = Parade(7);
            along.Show(still);
            for (int i = 0; i < 100; i++) along.Tick(1f / 72f);
            Assert.AreEqual(0, along.LooksOf(still.Id).Said, "the world's own sounds are off");
            _world.Quiet = false;
            along.Clear();
            Effect late = Parade(7);
            along.Show(late, 13.9f);
            Assert.AreEqual(0, along.LooksOf(late.Id).Said, "all that was missed is said at once");
            along.Dispose();
        }

        [UnityTest]
        public IEnumerator PicturesOfEachOfThem()
        {
            yield return Build(Field.Concat(Yard));
            var along = new PlayAlong(_world);
            var log = new List<string>();
            Effect parade = Sends(Effect.Ducks, 7, 15000, 0, new Vector3(-2.2f, 0f, 3f), new Vector3(2.2f, 0f, 3f));
            along.Show(parade);
            Sight ducks = along.LooksOf(parade.Id);
            log.Add("ducks " + ducks.Triangles + " triangles " + ducks.Draws + " draws");
            foreach (float t in new[] { 0.5f, 2f, 5f, 6.5f, 7.5f, 9f, 10f, 13.5f })
            {
                ducks.Show(t, 15f);
                yield return null;
                ducks.Show(t, 15f);
                Photo("ducks-" + t.ToString("00.0").Replace(',', '.'), _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 0.1f, 3f), 62f);
            }
            ducks.Show(6.5f, 15f);
            Photo("ducks-close", _world, new Vector3(0f, 0.7f, 1.5f), new Vector3(0f, 0.15f, 3f), 50f);
            along.Clear();

            for (int k = 0; k < Hat.Kinds.Length; k++)
            {
                uint seed = 0;
                while (Hat.KindOf(seed) != Hat.Kinds[k]) seed++;
                var hats = new List<Effect>();
                var here = new List<Vector3>();
                for (int j = 0; j < Wear.Length; j++)
                {
                    int number = 0;
                    Group g = _world.Objects.Get("w" + j);
                    if (g != null && g.Items.Count > 0) number = g.Items[0].Number;
                    else number = Creature.All.First(c => c.GroupId == "w" + j).Number;
                    Effect hat = Sends(Effect.Hat, seed, 15000, number);
                    along.Show(hat);
                    hats.Add(hat);
                }
                foreach (Effect hat in hats) along.LooksOf(hat.Id).Show(3f, 15f);
                Sight one = along.LooksOf(hats[0].Id);
                log.Add("hat " + Hat.Kinds[k] + " " + one.Triangles + " triangles " + one.Draws + " draws");
                Photo("hats-" + Hat.Kinds[k] + "-1", _world, new Vector3(-3.2f, 1.9f, 3f), new Vector3(-3.2f, 1.3f, 8f), 70f, 1600, 700);
                Photo("hats-" + Hat.Kinds[k] + "-2", _world, new Vector3(0f, 2.2f, 10f), new Vector3(0f, 1.6f, 16f), 88f, 1600, 700);
                Photo("hats-" + Hat.Kinds[k] + "-3", _world, new Vector3(0f, 2.2f, 18f), new Vector3(0f, 1.8f, 24f), 88f, 1600, 700);
                along.Clear();
                yield return null;
            }

            foreach (bool night in new[] { false, true })
            {
                if (night)
                {
                    Says("{'op':'sky','preset':'starry_night','t':0.1}");
                    yield return Passes(2.5f);
                }
                string when = night ? "night" : "day";
                Effect trail = Sends(Effect.Fireflies, 81321, 14000, 0, new Vector3(0.2f, 0f, 1f), new Vector3(-1f, 0f, 3.5f), new Vector3(0.6f, 0f, 5.5f), new Vector3(1.5f, 0f, 11f));
                along.Show(trail);
                Sight flies = along.LooksOf(trail.Id);
                log.Add("fireflies " + flies.Triangles + " triangles " + flies.Draws + " draws");
                foreach (float t in new[] { 1.5f, 3f, 5.5f, 12.6f })
                {
                    flies.Show(t, 14f);
                    Photo("flies-" + when + "-" + t.ToString("00.0").Replace(',', '.'), _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 0.4f, 5f), 70f);
                }
                along.Clear();
                Effect light = Sends(Effect.Fireflies, 5, 12000, 0, new Vector3(1.5f, 0f, 12f));
                along.Show(light);
                along.LooksOf(light.Id).Show(4f, 12f);
                Photo("beacon-" + when, _world, new Vector3(0f, 1.6f, 0f), new Vector3(0f, 1f, 5f), 70f);
                along.Clear();
            }
            Debug.Log("PLAY ALONG COSTS\n" + string.Join("\n", log));
            if (Environment.GetEnvironmentVariable("CHECK_OUT") is string at) File.WriteAllLines(Path.Combine(at, "play-along", "costs.txt"), log);
            along.Dispose();
        }
    }
}
