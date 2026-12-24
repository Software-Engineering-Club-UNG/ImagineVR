using System;
using System.Collections.Generic;

namespace ImagineVR
{
    /// <summary>Everything that changed for good in one tick of the Mac's world (docs/hosted-play.md, "Commits"). They come in order, each once, and all of one is shown in one frame.</summary>
    public sealed class HostedCommit
    {
        public long G, Rev, Tick;
        public List<object> Changes, Events, Acts;
        /// <summary>How long the message was.</summary>
        public int Bytes;
    }

    /// <summary>A whole world: `Lines` are those of docs/hosted-play.md, "Snapshot". They have been held against the length and the digest that were announced.</summary>
    public sealed class HostedSnapshot
    {
        public string Id;
        public long G, Rev, Tick;
        public byte[] Lines;
    }

    /// <summary>
    /// Something that the wearer did once: what it was, and what the Mac says became of it. It is shown at once and believed when `Code` is `done`. For any other
    /// the thing goes back to where the last commit has it.
    /// </summary>
    public sealed class HostedAct
    {
        /// <summary>grab, release, use …</summary>
        public string Do;
        /// <summary>Null until the Mac has answered.</summary>
        public string Code;
        /// <summary>The commit that it is in, which has been shown by then. Null if it changed nothing.</summary>
        public long? Rev;
        /// <summary>The world that it was done in, and its number. That may still change as long as `Code` is null.</summary>
        public long G, Number;
        internal string Body;
    }

    /// <summary>
    /// The world as the headset shows it, which follows the one on the Mac and decides nothing by itself. What a commit does to it comes with #280 and #281; here
    /// is only when it is told what. All of it is called on the main thread, in `MacLink.Tick`.
    /// </summary>
    public interface IReplica
    {
        /// <summary>
        /// Builds this aside and puts it in the place of what is shown, over as many frames as it takes. `then` is called when it stands, or with false when it can't
        /// be made, and what is shown stays. Nothing else is told before that.
        /// </summary>
        void Whole(HostedSnapshot snapshot, Action<bool> then);
        void Commit(HostedCommit commit);
        /// <summary>The newest there is, at most once a frame. The object is used again: what is wanted of it later has to be copied.</summary>
        void Moves(HostedMotion motion);
        /// <summary>The Mac has answered.</summary>
        void Came(HostedAct act);
        /// <summary>The room is over, or it is another one: nothing that is shown is the wearer's any more.</summary>
        void Gone();
    }
}
