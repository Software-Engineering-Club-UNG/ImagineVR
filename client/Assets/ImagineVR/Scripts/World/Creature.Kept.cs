using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Creature
    {
        /// <summary>Dead, and for good unless it is `Awaited`: then not to be found in a save.</summary>
        public bool Finished => StayDown || Health.IsDead(gameObject);
        /// <summary>Where it is, or where it will be back, if it is down for a moment.</summary>
        public Vector3 Home => Up ? transform.position : _centre;
        public float Size => _size;
        public string Role => _role;

        /// <summary>Stood where a save left it, without arriving again.</summary>
        public void Stand(Vector3 at, float yaw)
        {
            _state = State.Walking;
            _t = 0f;
            _renderer.enabled = true;
            _collider.enabled = true;
            _visual.localPosition = Vector3.zero;
            _visual.localRotation = Quaternion.identity;
            _visual.localScale = Vector3.one * _size;
            transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
            _asked = _centre = _goal = new Vector3(at.x, 0f, at.z);
            _madeAt = -1;
            _pause = 1f;
        }

        /// <summary>
        /// Its mind is in another world, and this only shows what it does there (`Does`), going at that pace. Where it is is for whoever says so.
        /// </summary>
        public void Follow(int does, float pace, float dt)
        {
            enabled = false;
            State now = does == 3 ? State.Falling : does == 4 ? State.Down : does == 5 ? State.Gone : State.Walking;
            if (now != _state)
            {
                if (now == State.Walking || _state == State.Gone) Stand(transform.position, transform.eulerAngles.y);
                (_state, _t) = (now, 0f);
                _shadow.Fade = now == State.Gone ? 0f : 1f;
                if (now == State.Gone) _renderer.enabled = false;
            }
            _t += dt;
            _going = does == 1 ? pace : 0f;
            _windupUntil = does == 2 ? float.MaxValue : -1f;
            if (now == State.Walking) Animate(pace, dt);
            else Fallen();
        }

        /// <summary>How it lies, or goes down, so long after it began to.</summary>
        void Fallen()
        {
            float f = _state == State.Falling ? Mathf.Clamp01(_t / FallSeconds) : 1f;
            _visual.localRotation = Quaternion.AngleAxis(86f * f * f, _fallAxis);
            if (_state != State.Down) return;
            if (_t > LieSeconds) _visual.localPosition = Vector3.down * ((0.4f + _radius) * (_t - LieSeconds) / SinkSeconds);
            _shadow.Fade = 1f - Mathf.Clamp01((_t - LieSeconds) / SinkSeconds);
        }

        /// <summary>Dead and out of sight, until the `respawn` that is on its way for it.</summary>
        public void StayAway()
        {
            StayDown = Awaited = true;
            Vanish();
        }
    }
}
