using UnityEngine;

namespace VRTasks
{
    /// <summary>Fits an imported prop of unknown scale/orientation onto a surface.</summary>
    public static class PropFitter
    {
        public enum Axis { Thinnest }

        /// <summary>
        /// Rotates obj so its thinnest bounding axis follows localNormal, scales it so its largest
        /// in-plane extent equals size, and rests it on the surface point localPos (all in parent space).
        /// </summary>
        public static void Fit(Transform obj, Transform parent, Vector3 localPos, Vector3 localNormal, float size,
            Axis mode = Axis.Thinnest, bool flip = false, float spinDeg = 0f)
        {
            obj.SetParent(parent, false);
            obj.localPosition = Vector3.zero;
            obj.localRotation = Quaternion.identity;
            obj.localScale = Vector3.one;

            if (!TryLocalBounds(obj, out Bounds b)) { obj.localPosition = localPos; return; }

            Vector3 e = b.size;
            int thin = e.x <= e.y && e.x <= e.z ? 0 : (e.y <= e.z ? 1 : 2);
            Vector3 axis = thin == 0 ? Vector3.right : thin == 1 ? Vector3.up : Vector3.forward;
            if (flip) axis = -axis;
            float other = Mathf.Max(thin == 0 ? e.y : e.x, thin == 2 ? e.y : e.z);
            float s = other > 1e-6f ? size / other : 1f;

            Vector3 n = localNormal.normalized;
            Quaternion r = Quaternion.AngleAxis(spinDeg, n) * Quaternion.FromToRotation(axis, n);
            float minAlong = Vector3.Dot(b.center, axis) - e[thin] * 0.5f;
            Vector3 lateral = b.center - axis * Vector3.Dot(b.center, axis);

            obj.localRotation = r;
            obj.localScale = Vector3.one * s;
            obj.localPosition = localPos - r * (lateral * s) - n * (minAlong * s);
        }

        static bool TryLocalBounds(Transform root, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                if (!mf.sharedMesh) continue;
                var mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = root.InverseTransformPoint(mf.transform.TransformPoint(c));
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return any;
        }
    }
}
