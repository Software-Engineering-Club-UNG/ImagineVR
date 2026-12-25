using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    /// <summary>The older versions of the saves, on the panel: first which world, then which of its versions, to be opened as a copy.</summary>
    public sealed partial class QuestLobby
    {
        /// <summary>The saves that have older versions, looked up with the saves themselves and no more often.</summary>
        List<((string Path, string Name) Save, List<Saves.Older> Versions)> _withOlder;
        string _olderWorld;     // the file of the one whose versions are on show; null for the list of worlds

        List<((string Path, string Name) Save, List<Saves.Older> Versions)> WithOlder() =>
            _withOlder ??= _saves.Select(save => (save, Saves.OlderOf(save.Path))).Where(each => each.Item2.Count > 0).ToList();

        void OfOlder(out string title, out string text)
        {
            var world = WithOlder().Find(each => each.Save.Path == _olderWorld);
            if (world.Versions == null)
            {
                title = "Older versions";
                text = "What a world was before it was saved over. Choose the world.";
                List(WithOlder(), each => each.Save.Name + " · " + each.Versions.Count + " older", each => { _olderWorld = each.Save.Path; _selected = _listPage = 0; });
            }
            else
            {
                title = world.Save.Name;
                text = _saveNotice ?? "Open as a copy: the newest stays as it is, and the copy is saved under its own name.";
                var labels = new List<(string Label, Saves.Older Version)>();
                foreach (Saves.Older version in world.Versions)
                {
                    string label = "Open as a copy · " + (version.Saved is System.DateTime saved ? When(saved) : "of unknown date");
                    for (int n = 2; labels.Any(each => each.Label == label); n++) label = label.Split('(')[0].TrimEnd() + " (" + n + ")";      // two in one minute are two
                    labels.Add((label, version));
                }
                List(labels, each => each.Label, each => OpenCopy(each.Version, world.Save.Name));
            }
            Option("Back", BackFromOlder);
        }

        void BackFromOlder()
        {
            if (_olderWorld == null) { Go(Page.Saves); return; }
            _olderWorld = null;
            _selected = _listPage = 0;
        }

        void OpenCopy(Saves.Older version, string name)
        {
            bool inWorld = _savesFrom == Page.Connecting && _link.State == LinkState.Playing;
            string copy = Saves.CopyOlder(version.Path, name, out string why);
            _looked = false;
            if (copy == null) Notice(why);
            else if (_link.BringWorld(copy) == null) Notice("Saved as \"" + copy + "\" on this headset, but it can't be sent to the Mac just now.");
            else
            {
                Notice("Sending \"" + copy + "\" to the Mac…");
                Go(_savesFrom);
                if (inWorld) _menu = false;
            }
        }
    }
}
