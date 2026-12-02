using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRTasks
{
    public enum VizMode
    {
        Normal,           // opaque hand
        ContactHighlight, // contacting fingers colored + outlined
        Transparent,      // whole hand semi-transparent
        Partial           // only fingertips of contacting fingers shown, rest ghosted
    }

    /// <summary>
    /// Procedural hand built from joint spheres and bone cylinders, driven by HandTracking.
    /// Every piece has its own material so color, alpha and outline can change per finger.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class HandVisual : MonoBehaviour
    {
        public HandSide side;
        public Shader surfaceShader;
        public Shader outlineShader;

        public Color skinColor = new Color(0.93f, 0.77f, 0.66f, 1f);
        public Color highlightColor = new Color(0.10f, 0.85f, 1.00f, 1f);
        public Color outlineColor = new Color(0.00f, 1.00f, 0.90f, 1f);
        [Range(0, 1)] public float transparentAlpha = 0.2f;
        [Range(0, 1)] public float partialGhostAlpha = 0.06f;
        public float fadeSpeed = 10f;
        public float outlineWidth = 0.0025f;

        class Piece
        {
            public Transform t;
            public Renderer r;
            public Material surf, outline;
            public int finger;       // 0..4, 5 = palm/wrist
            public bool tip;         // distal segment (used by Partial mode)
            public int a = -1, b = -1;
            public float radius;
            public bool palmBox;
            public float alpha = 1f, tgtAlpha = 1f, hl, tgtHl;
            public bool outlineOn;
        }

        readonly List<Piece> m_Pieces = new List<Piece>();
        readonly float[] m_JointRadius = new float[HJ.Count];
        readonly Material[] m_One = new Material[1];
        readonly Material[] m_Two = new Material[2];
        GameObject m_Root;
        VizMode m_Mode = VizMode.Normal;
        int m_Mask;

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionId = Shader.PropertyToID("_Emission");
        static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
        static readonly int WidthId = Shader.PropertyToID("_Width");

        public VizMode Mode => m_Mode;

        /// <summary>contactMask: bit f set = finger f (0 thumb .. 4 little).</summary>
        public void SetAppearance(VizMode mode, int contactMask)
        {
            m_Mode = mode;
            m_Mask = contactMask;
        }

        void Awake() => Build();

        void Build()
        {
            m_Root = new GameObject(side + "HandVisual");
            m_Root.transform.SetParent(transform, false);

            m_JointRadius[HJ.Wrist] = 0.018f;
            float[] thumbR = { 0.014f, 0.0105f, 0.009f, 0.0078f };
            float[] fingerR = { 0.012f, 0.0095f, 0.0085f, 0.0078f, 0.0072f };
            for (int k = 0; k < 4; k++) m_JointRadius[HJ.ThumbMeta + k] = thumbR[k];
            for (int f = 1; f <= 4; f++)
            {
                float s = f == 4 ? 0.85f : f == 3 ? 0.93f : 1f;
                int baseJ = HJ.IndexMeta + (f - 1) * 5;
                for (int k = 0; k < 5; k++) m_JointRadius[baseJ + k] = fingerR[k] * s;
            }

            // Joint spheres (skip palm joint; the palm box covers it).
            for (int j = 0; j < HJ.Count; j++)
            {
                if (j == HJ.Palm) continue;
                int f = HJ.FingerOf(j);
                bool tip = j == HJ.Tips[Mathf.Min(f, 4)] || (f < 5 && j == HJ.Distals[f]);
                if (f == 5) tip = false;
                var p = Make(PrimitiveType.Sphere, "J" + j, f, tip);
                p.a = j;
                p.radius = m_JointRadius[j];
            }

            // Finger bone chains.
            Bone(HJ.ThumbMeta, HJ.ThumbProx, 0, false);
            Bone(HJ.ThumbProx, HJ.ThumbDist, 0, false);
            Bone(HJ.ThumbDist, HJ.ThumbTip, 0, true);
            for (int f = 1; f <= 4; f++)
            {
                int m = HJ.IndexMeta + (f - 1) * 5;
                Bone(m, m + 1, f, false);
                Bone(m + 1, m + 2, f, false);
                Bone(m + 2, m + 3, f, false);
                Bone(m + 3, m + 4, f, true);
            }

            // Wrist to metacarpals and knuckle line (palm group).
            Bone(HJ.Wrist, HJ.ThumbMeta, 5, false);
            Bone(HJ.Wrist, HJ.IndexMeta, 5, false);
            Bone(HJ.Wrist, HJ.MiddleMeta, 5, false);
            Bone(HJ.Wrist, HJ.RingMeta, 5, false);
            Bone(HJ.Wrist, HJ.LittleMeta, 5, false);
            Bone(HJ.IndexProx, HJ.MiddleProx, 5, false);
            Bone(HJ.MiddleProx, HJ.RingProx, 5, false);
            Bone(HJ.RingProx, HJ.LittleProx, 5, false);

            var palm = Make(PrimitiveType.Cube, "Palm", 5, false);
            palm.palmBox = true;
            palm.a = HJ.Palm;
        }

        void Bone(int a, int b, int finger, bool tip)
        {
            var p = Make(PrimitiveType.Cylinder, "B" + a + "_" + b, finger, tip);
            p.a = a;
            p.b = b;
            p.radius = Mathf.Min(m_JointRadius[a], m_JointRadius[b]) * 0.9f;
        }

        Piece Make(PrimitiveType type, string name, int finger, bool tip)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            var col = go.GetComponent<Collider>();
            if (col) Destroy(col);
            go.transform.SetParent(m_Root.transform, false);
            var r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            var p = new Piece
            {
                t = go.transform,
                r = r,
                surf = new Material(surfaceShader),
                outline = new Material(outlineShader),
                finger = finger,
                tip = tip
            };
            p.outline.SetFloat(WidthId, outlineWidth);
            m_One[0] = p.surf;
            r.sharedMaterials = m_One;
            m_Pieces.Add(p);
            return p;
        }

        void LateUpdate()
        {
            var ht = HandTracking.Instance;
            var s = ht != null ? ht.hands[(int)side] : null;
            bool vis = s != null && s.tracked;
            if (m_Root.activeSelf != vis) m_Root.SetActive(vis);
            if (!vis) return;

            float k = 1f - Mathf.Exp(-fadeSpeed * Time.deltaTime);
            int partialMask = m_Mask != 0 ? m_Mask : 0b11; // default: thumb + index

            foreach (var p in m_Pieces)
            {
                // Pose
                if (p.b >= 0)
                {
                    if (!s.valid[p.a] || !s.valid[p.b]) { p.r.enabled = false; continue; }
                    Vector3 pa = s.pos[p.a], pb = s.pos[p.b];
                    Vector3 d = pb - pa;
                    float len = d.magnitude;
                    if (len < 1e-4f) { p.r.enabled = false; continue; }
                    p.t.SetPositionAndRotation((pa + pb) * 0.5f, Quaternion.FromToRotation(Vector3.up, d / len));
                    p.t.localScale = new Vector3(p.radius * 2f, len * 0.5f, p.radius * 2f);
                }
                else if (p.palmBox)
                {
                    if (!s.valid[HJ.Palm]) { p.r.enabled = false; continue; }
                    float w = Vector3.Distance(s.pos[HJ.IndexProx], s.pos[HJ.LittleProx]) + 0.012f;
                    float l = Vector3.Distance(s.pos[HJ.Wrist], s.pos[HJ.MiddleProx]) * 0.8f;
                    p.t.SetPositionAndRotation(s.pos[HJ.Palm], s.rot[HJ.Palm]);
                    p.t.localScale = new Vector3(w, 0.022f, l);
                }
                else
                {
                    if (!s.valid[p.a]) { p.r.enabled = false; continue; }
                    p.t.position = s.pos[p.a];
                    p.t.localScale = Vector3.one * (p.radius * 2f);
                }

                // Appearance target
                bool inMask = p.finger < 5 && (m_Mask & (1 << p.finger)) != 0;
                switch (m_Mode)
                {
                    case VizMode.ContactHighlight:
                        p.tgtAlpha = 1f; p.tgtHl = inMask ? 1f : 0f; break;
                    case VizMode.Transparent:
                        p.tgtAlpha = transparentAlpha; p.tgtHl = 0f; break;
                    case VizMode.Partial:
                        bool show = p.tip && p.finger < 5 && (partialMask & (1 << p.finger)) != 0;
                        p.tgtAlpha = show ? 0.95f : partialGhostAlpha;
                        p.tgtHl = show ? 1f : 0f;
                        break;
                    default:
                        p.tgtAlpha = 1f; p.tgtHl = 0f; break;
                }
                p.alpha = Mathf.Lerp(p.alpha, p.tgtAlpha, k);
                p.hl = Mathf.Lerp(p.hl, p.tgtHl, k);

                bool visible = p.alpha > 0.01f;
                p.r.enabled = visible;
                if (!visible) continue;

                var c = Color.Lerp(skinColor, highlightColor, p.hl);
                c.a = p.alpha;
                p.surf.SetColor(ColorId, c);
                p.surf.SetColor(EmissionId, highlightColor * (0.35f * p.hl));

                bool wantOutline = p.hl > 0.3f && !p.palmBox;
                if (wantOutline)
                {
                    var oc = outlineColor;
                    oc.a = p.alpha * p.hl;
                    p.outline.SetColor(OutlineColorId, oc);
                }
                if (wantOutline != p.outlineOn)
                {
                    p.outlineOn = wantOutline;
                    if (wantOutline) { m_Two[0] = p.surf; m_Two[1] = p.outline; p.r.sharedMaterials = m_Two; }
                    else { m_One[0] = p.surf; p.r.sharedMaterials = m_One; }
                }
            }
        }
    }
}
