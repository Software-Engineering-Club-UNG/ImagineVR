using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Profiling;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A long evening: wishes, changes, one that is stopped, a ball, saves, a friend who watches and drives, a line that breaks, and then another world, over and over, with the
    /// real service between the two. `IMAGINE_PLAY_SECONDS=1800` is how long it goes on; without that it is three rounds. Whoever writes the worlds is this test.
    /// </summary>
    public sealed partial class HostedRunTests
    {
        /// <summary>The place of a round. Each has things that the one before had not.</summary>
        static string[] Place(int n)
        {
            string sky = new[] { "morning", "clear_noon", "starry_night" }[n % 3];
            var lines = new List<string>
            {
                "{'op':'sky','preset':'" + sky + "','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
                "{'op':'var','name':'score','value':0,'label':'Score'}",
                "{'op':'spawn','id':'ball','asset':'basketball','at':[0.3,0,2.2],'physics':true}",
                "{'op':'spawn','id':'man" + n + "','asset':'snowman','at':[-3,0,6]}",
                "{'op':'spawn','id':'ann','asset':'knight','name':'Ann','persona':'She keeps the mill.','behavior':'wander','at':[4,0,8]}",
                "{'op':'scatter','id':'wood" + n + "','asset':'pine_tree','count':" + (60 + n % 5 * 20) + ",'area':'ring','radius':[18,60],'seed':" + n + "}",
                "{'op':'zone','id':'goal','at':[0,0,-6],'size':[3,2,1.5]}",
                "{'op':'when','id':'scored','event':'enter','target':'ball','zone':'goal','do':[{'act':'add','var':'score'},{'act':'banner','text':'Goal!'}]}",
            };
            if (n % 2 == 0) lines.Add("{'op':'road','id':'street','kind':'street','points':[[-60,0,40],[60,0,40]],'traffic':{'count':3},'buildings':{'density':0.7}}");
            else lines.Add("{'op':'structure','id':'home','theme':'house','entry':'hall','frame':[0,24,0],'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}");
            return lines.ToArray();
        }

        /// <summary>The same in both, but for what never stands still: that is where it was a moment before.</summary>
        IEnumerator Alike(string when)
        {
            string differ = "no world";
            double until = Time.realtimeSinceStartupAsDouble + 15.0;
            yield return Until(() =>
            {
                if (_follower.World != null)
                    differ = string.Join("\n", Followed.Differ(_real.World, _follower.World, _real.Authority.Tick, _follower.Clock).Split('\n').Where(each => each.Length > 0 && !Passes(each)));
                return differ == "" || Time.realtimeSinceStartupAsDouble > until;
            }, "", 20.0);
            if (differ != "") Assert.Fail(when + "\n" + differ);
        }

        /// <summary>How many there are of each name, without the numbers in it.</summary>
        static Dictionary<string, int> Named(Type kind) => Resources.FindObjectsOfTypeAll(kind).GroupBy(each => System.Text.RegularExpressions.Regex.Replace(each.name, "[0-9]+", "#")).ToDictionary(each => each.Key, each => each.Count());

        static string More(Type kind, Dictionary<string, int> than) => string.Join(", ", Named(kind).Select(each => (each.Key, More: each.Value - than.GetValueOrDefault(each.Key))).Where(each => each.More > 0).OrderByDescending(each => each.More).Take(14).Select(each => each.Key + " +" + each.More));

        static readonly System.Text.RegularExpressions.Regex Went = new System.Text.RegularExpressions.Regex(@"^(creature|mover) .*: at \((.*?)\) \| \((.*?)\)$");

        static bool Passes(string line)
        {
            System.Text.RegularExpressions.Match m = Went.Match(line.Trim());
            if (!m.Success) return false;
            Vector3 At(int i) { float[] n = m.Groups[i].Value.Split(',').Select(each => float.Parse(each, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); return new Vector3(n[0], n[1], n[2]); }
            return Vector3.Distance(At(2), At(3)) < 2.5f;
        }

        static readonly Type[] Kinds = { typeof(GameObject), typeof(Mesh), typeof(Material), typeof(Texture2D), typeof(RenderTexture), typeof(AudioClip) };

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted, and with IMAGINE_PLAY_SECONDS=1800 before a build is given to anybody")]
        [Timeout(7200000)]
        public IEnumerator ALongEveningLeavesNothingBehind()
        {
            double seconds = double.TryParse(Environment.GetEnvironmentVariable("IMAGINE_PLAY_SECONDS"), out double told) ? told : 0.0;
            yield return Meets(false, new[] { "{'op':'sky','preset':'morning','t':0.1}" }, saves: folder => new HostedSaveDisk(Directory.CreateDirectory(Path.Combine(folder, "saves")).FullName));
            _link.Rover += _play.Drives;
            _link.Sent += _play.Sees;
            string[] writes = null;
            bool hangs = false;
            _provider.Auto = request =>
            {
                if (request.Path != "/chat/completions") { request.Answer(404, "{}"); return; }
                string[] now = System.Threading.Interlocked.Exchange(ref writes, null);
                if (hangs && now != null) { request.Send(Writes(now).Split(new[] { "data: {\"choices\":[{\"delta\":{},\"finish" }, StringSplitOptions.None)[0]); return; }     // and there it stays
                request.Answer(200, Writes(now ?? new[] { "{'op':'say','text':'There you are.'}" }));
            };
            var ended = new List<WishNotice>();
            _link.WishChanged += notice => { if (notice.State is "done" or "stopped" or "failed") ended.Add(notice); };
            var saves = new List<string>();
            _link.SaveChanged += (name, code) => saves.Add(code);

            IEnumerator Wishes(string words, params string[] lines)
            {
                int before = ended.Count;
                writes = lines;
                _rig.DesktopLookAt(180f, 0f);       // (so that it is no word for Ann)
                yield return Waits(0.3);
                Assert.IsTrue(_play.Type(words), words);
                yield return Until(() => ended.Count > before, "it never ends: " + words, 60.0);
                Assert.AreEqual("done", ended.Last().State, words + ": " + ended.Last().Code + " " + ended.Last().Message);
                _rig.DesktopLookAt(0f, 0f);
                yield return Until(() => _real.Authority.Stands, "the ground is not made");
            }

            IEnumerator Anew(Action does, string what)
            {
                yield return Until(() => _link.State == LinkState.Playing && _real.Authority.Wearer.Here && _real.Authority.Stands, "the Mac does not see them");
                long g = _real.Authority.Generation;
                does();
                yield return Until(() => _real.Authority.Generation > g && _link.State == LinkState.Playing && _real.Authority.Stands && _real.Authority.Wearer.Here && _follower.World != null, what, 40.0);
            }

            string file = Environment.GetEnvironmentVariable("CHECK_OUT") is string kept ? Path.Combine(kept, "long-evening.ndjson") : null;
            if (file != null) File.Delete(file);
            var counts = new List<long[]>();
            double from = Time.realtimeSinceStartupAsDouble;
            int round = 0, worst = 0;
            Dictionary<string, int>[] early = null;
            do
            {
                double began = Time.realtimeSinceStartupAsDouble;
                yield return Wishes("a place to play in, number " + round, Place(round));
                yield return Alike("round " + round + ", built");
                yield return Wishes("a red one, and no snowman, number " + round, "{'op':'remove','id':'man" + round + "'}",
                    "{'op':'spawn','id':'apples" + round + "','asset':'apple','count':3,'at':[2,0,4],'physics':true}", "{'op':'update','id':'ball','color':'#ff3322'}");
                yield return Alike("round " + round + ", changed");

                // one is stopped halfway
                int before = ended.Count;
                (hangs, writes) = (true, new[] { "{'op':'spawn','id':'half" + round + "','asset':'pine_tree','at':[-5,0,3]}" });
                _rig.DesktopLookAt(180f, 0f);
                yield return Waits(0.3);
                Assert.IsTrue(_play.Type("a forest without an end, number " + round));
                yield return Until(() => _follower.World.Objects.Get("half" + round) != null, "the first of it does not come", 30.0);
                _link.StopWishes();
                yield return Until(() => ended.Count > before, "it does not stop", 20.0);
                Assert.AreEqual("stopped", ended.Last().State);
                (hangs, writes) = (false, null);
                _rig.DesktopLookAt(0f, 0f);

                // the ball, into a hand and out of it
                Prop Ball() => _follower.World.Props.All.Single(p => p.GroupId == "ball");
                yield return Until(() => _real.World.Props.All.Single(p => p.GroupId == "ball").Body.linearVelocity.magnitude < 0.05f, "the ball rolls on");
                PointsAt(Ball().transform.position);
                yield return Waits(0.4);
                InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
                yield return Waits(0.1);
                typeof(HostedPlay).GetMethod("Take", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(Grabber), typeof(Prop), typeof(bool) }, null)
                    .Invoke(_play, new object[] { _rig.RightGrabber, Ball(), false });       // (its body in the headset's world is switched off here: Follows)
                yield return Until(() => _rig.RightGrabber.Held != null && _real.World.Props.All.Any(p => p.Held), "nothing is in the hand in both");
                _rig.DesktopLookAt(0f, 0f);
                yield return Waits(0.3);
                InputSystem.QueueStateEvent(_keys, new KeyboardState());
                yield return Until(() => _rig.RightGrabber.Held == null && !_real.World.Props.All.Any(p => p.Held), "it is not let go of");

                // a friend watches, in every way there is, and drives about
                _link.SetWatch(true, true, true, true);
                yield return Until(() => _real.Spectator != null && _real.Rover.No == null, "they may not watch: " + _real.Rover.No);
                _real.Spectator.SetVisible(true);
                foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Eyes, SpectatorCamera.ViewMode.Follow, SpectatorCamera.ViewMode.Free, SpectatorCamera.ViewMode.Tabletop })
                {
                    _real.Spectator.SetMode(mode);
                    yield return Waits(0.3);
                }
                Places.Choice where = _real.Places.Under(Effect.Fireflies, new Ray(new Vector3(-2f, 6f, 5f), Vector3.down), 7);
                if (where.No == null)
                {
                    var flies = new Effect { Kind = Effect.Fireflies, Seed = 7, Ms = 3000, I = where.I };
                    flies.Points.AddRange(where.Points);
                    _real.Offers.Ask(flies, _real.Authority.Generation);
                }
                Assert.IsTrue(_real.Rover.Ask(new Vector3(-1.2f, 0f, 2.6f), 0f, (uint)round, _real.Authority.Generation));
                yield return Until(() => _real.Authority.Rover != null && _follower.Rover != null, "no car in both: " + _real.Rover.Why);
                (_real.Authority.Rover.Gas, _real.Authority.Rover.Steer) = (1f, 0.5f);
                yield return Waits(1.5);

                // it is kept, the line breaks and the friend with it, and every other time it is brought back
                saves.Clear();
                Assert.IsNotNull(_link.SaveWorld("evening", true));
                yield return Until(() => saves.Contains("saved"), "it is not saved: " + string.Join(", ", saves), 30.0);
                _reach.Stop();
                yield return Until(() => _link.State != LinkState.Playing && _follower.Rover == null && _real.Authority.Rover == null && _real.Spectator == null, "nobody noticed");
                yield return Until(LinkState.Playing, 30.0);
                yield return Alike("round " + round + ", after the line broke");
                if (round % 2 == 1)
                {
                    saves.Clear();
                    yield return Anew(() => Assert.IsNotNull(_link.BringWorld("evening")), "it is not brought back");
                    yield return Until(() => saves.Contains("loaded"), "nobody said that it is there");
                    yield return Alike("round " + round + ", brought back");
                }
                bool? marked = null;
                _link.SendFeedback("liked", null, null, (ok, _) => marked = ok);
                yield return Until(() => marked != null, "no answer to a mark");
                yield return Anew(() => Assert.IsNotNull(_link.Act("reset", null)), "no new world");
                yield return Alike("round " + round + ", emptied");
                yield return Waits(1.0);

                // (what this test alone keeps: all that was sent, and all that was asked of the model)
                _commits.Clear();
                _provider.Forget();
                ended.Clear();
                GC.Collect();
                long[] now = Kinds.Select(kind => (long)Resources.FindObjectsOfTypeAll(kind).Length).Concat(new[] { Profiler.GetTotalAllocatedMemoryLong() >> 10, GC.GetTotalMemory(true) >> 10 }).ToArray();
                counts.Add(now);
                if (round == 1) early = Kinds.Select(Named).ToArray();
                else if (round > 1 && file != null)
                    File.WriteAllLines(Path.ChangeExtension(file, "txt"), Kinds.Select((kind, i) => kind.Name + " since the second round, after " + round + ": " + More(kind, early[i])));
                if (file != null) File.AppendAllText(file, "{\"round\":" + round + ",\"at_s\":" + (int)(Time.realtimeSinceStartupAsDouble - from) + ",\"took_s\":" + (Time.realtimeSinceStartupAsDouble - began).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + "," + string.Join(",", Kinds.Select((kind, i) => "\"" + kind.Name + "\":" + now[i])) + ",\"native_kb\":" + now[Kinds.Length] + ",\"managed_kb\":" + now[Kinds.Length + 1] + "}\n");
                // three wishes in a round, and no more in a minute than the service takes from anybody (TURNS_PER_MINUTE): nobody speaks as fast as this
                double rest = began + 10.5 - Time.realtimeSinceStartupAsDouble;
                if (rest > 0.0) yield return Waits(rest);
                round++;
            }
            while (round < 3 || Time.realtimeSinceStartupAsDouble - from < seconds);

            Note(round + " rounds in " + (int)(Time.realtimeSinceStartupAsDouble - from) + " s");
            if (round < 8) yield break;       // too few to tell what stays from what comes and goes
            int half = counts.Count / 2;
            for (int i = 0; i < Kinds.Length; i++)
            {
                // the least of the last four, against the least of four in the middle: what is only not yet swept up is not counted
                double grew = (counts.Skip(counts.Count - 4).Min(c => c[i]) - counts.Skip(half - 2).Take(4).Min(c => c[i])) / (double)(counts.Count - half - 1);
                Note(Kinds[i].Name + ": " + grew.ToString("0.00") + " more in each round");
                Note("  since the second: " + More(Kinds[i], early[i]));
                if (grew > 1.0) { worst++; Note("  too many"); }
            }
            Assert.AreEqual(0, worst, "something of each world stays when it is gone");
        }
    }
}
