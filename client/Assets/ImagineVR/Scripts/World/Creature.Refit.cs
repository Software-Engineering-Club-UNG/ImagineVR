using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Creature
    {
        /// <summary>What it is was made again (see ObjectSystem.Refit): it looks and is built like that from now on, and goes on with what it was doing.</summary>
        public void Refit(AssetDef def)
        {
            _def = def;
            Mesh mesh = def.Mesh;
            _visual.GetComponent<MeshFilter>().sharedMesh = mesh;
            _renderer.sharedMaterials = _world.Objects.MaterialsFor(mesh);
            float was = _radius;
            Bounds b = def.Bounds;
            Fill(b);
            _stop += _radius - was;      // no nearer to the user, and no further off, than it kept before
            _shadow.Half = new Vector2(b.extents.x, b.extents.z) * _size;
            Limbs(b);
            Wings(b);
        }

        /// <summary>How tall and how wide it is, and its body with that.</summary>
        void Fill(Bounds b)
        {
            _height = Mathf.Max(0.3f, b.max.y * _size);
            _radius = Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) * _size * 0.8f, 0.25f, _height * 0.5f);
            _collider.radius = _radius;
            _collider.height = _height;
            _collider.center = new Vector3(0f, _height * 0.5f, 0f);
        }

        /// <summary>
        /// People and animals have legs to walk on; four of them when the body is longer than it is
        /// wide. Anything else that has been brought to life (a car, a ghost, a ball) just glides.
        /// </summary>
        void Limbs(Bounds b)
        {
            bool legged = !_def.Airborne && (_def.Category == "people" || _def.Category == "animals");
            _fourLegs = legged && _def.Category == "animals" && b.extents.z > b.extents.x * 1.25f ? 1f : 0f;
            _legs = legged ? b.max.y * (_fourLegs > 0f ? 0.42f : 0.47f) : 0f;
            _stride = _legs * 0.2f;
        }
    }
}
