using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Vehicle
    {
        ShadowCaster _shadow;
        Vector3? _seatAsked;    // the seat a `ride` named, which stands whatever is ridden looks like
        float _eyes;            // how high the rider's eyes were over the rig when they got in

        /// <summary>
        /// What is being ridden was made again (see ObjectSystem.Refit): it is drawn anew round the
        /// rider, who goes on driving it as they were, with the shots they had left.
        /// </summary>
        public bool Refit(AssetDef was, AssetDef now)
        {
            if (!Riding || _def != was) return false;
            _def = now;
            _model?.Fit(now);
            float sat = _seat;
            Surround();
            // it stays on the ground it is on: the rider is raised or lowered to where the seat now is
            Vector3 raised = Vector3.up * (_seat - sat);
            _height += raised.y;
            _rig.transform.position += raised;
            _terminal?.Carry(raised, 0f, _rig.transform.position);
            return true;
        }

        /// <summary>Puts what is ridden round the rider: the seat under them, the body, whatever moves on it, its guns.</summary>
        void Surround()
        {
            AssetDef def = _def;
            Bounds b = def.Bounds;
            float top = b.max.y;
            // sit inside a vehicle, just under its roof; sit on top of an animal; stand in a balloon's basket
            bool enclosed = def.Category == "vehicles";
            _seat = top > 6f ? 0.3f : (enclosed ? top - 0.25f : top + 0.45f) - _eyes;
            // where the driver sits: the seat it says, else behind the wheel (left of centre in a car), else on top
            Vector3 seatAt = new Vector3(b.center.x, top - 0.25f, b.center.z - b.extents.z * (enclosed ? 0.12f : 0.2f));
            bool seated = _seatAsked.HasValue || def.HasSeat;
            if (seated) seatAt = _seatAsked ?? def.Seat;
            else if (_model != null && (_model.Kind == "car" || _model.Kind == "tank") && b.size.x > 1.3f && top < 4f) { seatAt.x = b.center.x - b.extents.x * 0.32f; seatAt.y = Mathf.Min(top - 0.2f, 1.1f); seatAt.z = b.center.z - b.extents.z * 0.1f; seated = true; }
            // something invented says little or nothing about where a head goes: see that they can look out of it
            bool made = def.Made && enclosed;
            if (made)
            {
                bool spoken = seated && !def.Marks.Exists(m => m.Key == "seat" && (m.Value + Vector3.up * 0.75f - seatAt).sqrMagnitude < 0.0001f);
                seatAt = Seats.Clear(def, seatAt, spoken);
                seated = true;
            }
            if (seated) _seat = seatAt.y - _eyes;

            // the user sits a little behind the middle, with the nose out in front
            _visualHome = seated ? new Vector3(-seatAt.x, -_seat, -seatAt.z) : new Vector3(-b.center.x, -_seat, -b.center.z + b.extents.z * (enclosed ? 0.12f : 0.2f));
            _visual.transform.localPosition = _visualHome;
            // the body, and whatever moves on it: wheels that roll and steer, rotors, a steering wheel to hold
            _parts = Articulated.Attach(_visual, def, _tint);
            _guns?.Dispose();
            _guns = Gunnery.For(_rig, _world, def, _parts);
            MeshRenderer mr = _visual.GetComponent<MeshRenderer>();
            var props = new MaterialPropertyBlock();
            props.SetColor("_Tint", _tint);
            props.SetFloat("_Appear", 1f);
            _body = mr;
            Transform bar = _visual.transform.Find("GrabBar");
            if (bar != null) DestroyImmediate(bar.gameObject);
            if (made && !Seats.SomethingToHold(def, seatAt)) Seats.AddBar(_visual.transform, seatAt, mr.sharedMaterials[0]);
            _bodyProps = props;
            _wheel = null;
            _wheelPart = null;
            for (int i = 0; i < def.Parts.Count; i++)
                if (def.Parts[i].Role == "steer") { _wheelPart = def.Parts[i]; _wheel = _visual.transform.Find("Part_steer" + i); break; }
            SessionLog.Write("drive", "asset", def.Id, "model", _model != null ? _model.Kind : "simple", "seat", seatAt, "seated", seated, "parts", def.Parts.Count);
            // an animal being ridden walks on its own legs, as one roaming free does
            bool legged = !def.FliesRidden && def.Category == "animals";
            _fourLegs = legged && b.extents.z > b.extents.x * 1.25f ? 1f : 0f;
            _legs = legged ? top * (_fourLegs > 0f ? 0.42f : 0.47f) : 0f;
            if (_shadow == null || _shadow.Target != _visual.transform) _shadow = Shadows.Cast(_visual.transform, b);
            else _shadow.Half = new Vector2(b.extents.x, b.extents.z);
        }
    }
}
