using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A character's `says`: a line called out as the user comes up to them, and now and then while
    /// they are near, as any other speech (a bubble, and their voice). Never two at once.
    /// </summary>
    public sealed class Chatter : MonoBehaviour
    {
        const float Close = 4f, Hearing = 12f, Gap = 10f, Rest = 20f;
        static World _quietWorld;
        static float _quietUntil;

        World _world;
        Creature _who;
        readonly List<string> _lines = new List<string>();
        string _voice;
        int _next;
        float _lookAt, _dueAt, _spokeAt = -100f;
        bool _near;

        public static void Tell(World world, Creature who, Statement s)
        {
            Chatter c = who.gameObject.Ensure<Chatter>();
            c._world = world;
            c._who = who;
            c._lines.Clear();
            // as the server sends them: a list, kept as written
            if (s.Fields.TryGetValue("says", out object v))
            {
                if (v is List<object> list) foreach (object item in list) { if (item is string line) c._lines.Add(line); }
                else if (v is string one) c._lines.Add(one);
            }
            c._voice = s.Str("voice", c._voice);
            c._next = 0;
            c._dueAt = Time.time + Random.Range(6f, 15f);
        }

        void Update()
        {
            if (_world == null || _lines.Count == 0 || Time.time < _lookAt) return;
            _lookAt = Time.time + 0.5f;
            Transform head = _world.Head;
            if (head == null || !_who.Up) return;
            Vector3 to = head.position - transform.position;
            to.y = 0f;
            float d = to.magnitude;
            if (d > Close + 1f) _near = false;
            bool arrived = d < Close && !_near && Time.time > _spokeAt + Rest;
            if (d > Hearing || !arrived && Time.time < _dueAt) return;
            if (_quietWorld == _world && Time.time < _quietUntil) return;
            // of a crowd under one id, the line is the nearest one's to say
            if (_world.Play.Speaker(_who.GroupId) != transform) return;
            _near = d < Close;
            _spokeAt = Time.time;
            _dueAt = Time.time + Random.Range(25f, 45f);
            _quietWorld = _world;
            _quietUntil = Time.time + Gap;
            _world.Play.CallOut(_who.GroupId, _lines[_next++ % _lines.Count], _voice);
        }
    }
}
