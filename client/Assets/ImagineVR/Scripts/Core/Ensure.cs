using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The component, added if it is not there. Never write `GetComponent() ?? AddComponent()`: in the
    /// editor a missing component comes back as an object that is not null to `??`, and throws when used.
    /// </summary>
    public static class Components
    {
        public static T Ensure<T>(this GameObject go) where T : Component => go.TryGetComponent(out T found) ? found : go.AddComponent<T>();
    }
}
