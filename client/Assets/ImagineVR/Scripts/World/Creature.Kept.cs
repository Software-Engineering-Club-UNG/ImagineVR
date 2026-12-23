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

        /// <summary>Dead and out of sight, until the `respawn` that is on its way for it.</summary>
        public void StayAway()
        {
            StayDown = Awaited = true;
            Vanish();
        }
    }
}
