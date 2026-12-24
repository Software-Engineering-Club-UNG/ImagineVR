using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Reading again what has gone by in the terminal, while the building goes on.
    ///
    ///             headset                        desktop
    ///   earlier   right stick up (on foot)       Page Up
    ///   later     right stick down               Page Down
    ///   latest    Y                              End, or C
    ///
    /// Held, it turns page after page. The right stick does nothing else up and down unless the user is riding, when
    /// it may climb and dive: then it is left to that.
    /// </summary>
    public sealed class ReadBack : MonoBehaviour
    {
        const float First = 0.5f, Then = 0.25f;     // seconds from one page to the next while it is held

        Rig _rig;
        Terminal _terminal;
        World _world;
        int _way;
        float _again;

        public void Init(Rig rig, Terminal terminal, World world)
        {
            _rig = rig;
            _terminal = terminal;
            _world = world;
        }

        void Update()
        {
            _terminal.SetPageKey(_rig.XrActive ? Controls.StickR.Name(true) + " up" : Controls.Earlier.Name(false));
            if (_rig.LatestPressed && _terminal.Reading) _terminal.Latest();
            int way = _rig.XrActive && _world.Vehicle != null && _world.Vehicle.Riding ? 0 : _rig.Paging;
            if (way != 0 && (way != _way || Time.unscaledTime >= _again))
            {
                _again = Time.unscaledTime + (way != _way ? First : Then);
                if (_terminal.Page(way > 0)) _rig.Haptic(true, 0.2f, 0.02f);
            }
            _way = way;
        }
    }
}
