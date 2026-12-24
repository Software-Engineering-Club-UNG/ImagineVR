using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Words standing in the world (a name over a thing, a number off a blow): turned to the user,
    /// and sized so they look neither enormous from close to nor too small to read from far off.
    /// Right up against the face they fade away.
    /// </summary>
    public sealed class ReadableLabel : MonoBehaviour
    {
        // the height of the type as seen, in radians: about 1.3 to 2 degrees
        public const float Smallest = 0.022f, Largest = 0.036f;
        const float Farthest = 40f, Gone = 0.5f, Clear = 0.8f;

        /// <summary>Off for words that fade themselves.</summary>
        public bool Fades = true;
        TextMeshPro _text;
        float _alpha = 1f;

        /// <summary>What to scale type by, `em` metres high as made, seen from this far.</summary>
        public static float Scale(float em, float distance)
        {
            if (em <= 0f) return 1f;
            return Mathf.Clamp(1f, Smallest * Mathf.Min(distance, Farthest) / em, Largest * distance / em);
        }

        void LateUpdate()
        {
            Player player = World.Instance != null ? World.Instance.Player : null;
            if (player != null && player.Here) Face(player.Eyes);
        }

        public void Face(Vector3 eye)
        {
            if (_text == null && !TryGetComponent(out _text)) return;
            Vector3 away = transform.position - eye;
            float distance = away.magnitude;
            away.y = 0f;
            if (away.sqrMagnitude > 0.001f) transform.rotation = Quaternion.LookRotation(away);
            // whatever it hangs from may itself be scaled
            float parent = transform.parent != null ? Mathf.Abs(transform.parent.lossyScale.y) : 1f;
            if (parent > 0.001f) transform.localScale = Vector3.one * (Scale(_text.fontSize * 0.1f, distance) / parent);
            if (!Fades) return;
            float alpha = Mathf.Clamp01((distance - Gone) / (Clear - Gone));
            if (Mathf.Abs(alpha - _alpha) > 0.02f || alpha != _alpha && (alpha == 0f || alpha == 1f)) _text.alpha = _alpha = alpha;
        }
    }
}
