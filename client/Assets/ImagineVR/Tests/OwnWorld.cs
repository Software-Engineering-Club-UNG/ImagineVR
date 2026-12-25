using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The Mac's world as its app runs it, with nobody at the other end but a test: it goes on while `HasLease` says so, and all that it tells is written down (#280).</summary>
    public sealed class OwnWorld : IUplink, IDisposable
    {
        public const string Wish = "1111222233334444";

        public readonly World World;
        public readonly Authority Authority;
        public readonly Ledger Ledger = new Ledger();
        public readonly List<string> Commits = new List<string>();
        public readonly List<byte[]> Motions = new List<byte[]>();
        /// <summary>Whoever hears of each as it is told.</summary>
        public Action<string> Told = _ => { };
        public Action<byte[]> Moved = _ => { };
        public int Frames;
        int _line;
        long _committed;
        public long NewGeneration { get; private set; }

        public bool HasLease { get; set; }

        public OwnWorld()
        {
            var root = new GameObject("TheMacsWorld");
            World = root.AddComponent<World>();
            World.Init(null, null);
            World.Roads = new RoadSystem(World);
            Authority = Authority.Of(World, Ledger);
            Authority.Speaks(this);
        }

        void IUplink.Tick() { Frames++; }
        void IUplink.Commit(long rev, string commit)
        {
            Assert.AreEqual(++_committed, rev);
            Commits.Add(commit);
            Told(commit);
        }
        void IUplink.NewWorld(long generation, string why, string id, string request)
        {
            _committed = 0;
            NewGeneration = generation;
        }

        void IUplink.Moves(HostedMotion moves)
        {
            (moves.E, moves.N) = (1, Motions.Count + 1);
            Motions.Add(Wire.Motion(moves));
            Moved(Motions[Motions.Count - 1]);
        }

        /// <summary>The next lines of a wish. As in the app nothing is played before what was said last stands.</summary>
        public WorldWishQueue.Applied Play(string line) => PlayJson(line.Replace('\'', '"'));

        /// <summary>Plays a raw JSON statement without altering single quotes inside text fields.</summary>
        public WorldWishQueue.Applied PlayJson(string json)
        {
            Assert.IsTrue(Authority.Stands, "the ground is still being made");
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            return Authority.Play(s, Wish, ++_line);
        }

        /// <summary>All the changes there have been, or those of one kind.</summary>
        public List<Dictionary<string, object>> Changes(string c = null, int since = 0) =>
            Commits.Skip(since).SelectMany(each => MiniJson.ParseObject(each).Each("changes")).Where(each => c == null || each.Text("c") == c).ToList();
        public List<Dictionary<string, object>> Events(string act = null, int since = 0) =>
            Commits.Skip(since).SelectMany(each => MiniJson.ParseObject(each).Each("events")).Where(each => act == null || each.Text("act") == act).ToList();

        public Prop Only(string id) => World.Props.All.Single(p => p != null && p.GroupId == id);

        /// <summary>Kicked, as nobody has a hand here.</summary>
        public void Kick(string id, Vector3 v) { Prop p = Only(id); p.Unpark(); p.Body.WakeUp(); p.Body.linearVelocity = v; }

        /// <summary>A room with a door, a goal, and a rule that counts what goes in, opens the door a second later and gives something for it once.</summary>
        public static readonly string[] Goal =
        {
            "{'op':'sky','preset':'morning','t':0.1}",
            "{'op':'terrain','type':'flat','material':'concrete','t':0.1}",
            "{'op':'structure','id':'home','theme':'house','entry':'hall','frame':[0,14,0],'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}",
            "{'op':'var','name':'score','value':0,'label':'Goals'}",
            "{'op':'spawn','id':'ball','asset':'ball','at':[-6,0,-4],'physics':true}",
            "{'op':'scatter','id':'wood','asset':'pine_tree','count':12,'area':'ring','radius':[30,50],'seed':5}",
            "{'op':'zone','id':'goal','at':[-6,0,-9],'size':[3,2,1.5]}",
            "{'op':'when','id':'scored','event':'enter','target':'ball','zone':'goal','do':[{'act':'add','var':'score'},{'act':'banner','text':'Goal!'},{'act':'door','id':'way','state':'open','delay':1}]}",
            "{'op':'when','id':'prize','event':'enter','target':'ball','zone':'goal','once':true,'do':[{'act':'spawn','id':'cup','asset':'apple','at':[-3,0,-4]}]}",
        };

        public void Dispose()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(World.gameObject);
        }
    }
}
