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
        Partial,          // only the contacting fingers shown, rest ghosted
        Hidden            // whole hand invisible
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
        bool m_Highlight;

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionId = Shader.PropertyToID("_Emission");
        static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
        static readonly int WidthId = Shader.PropertyToID("_Width");

        public VizMode Mode => m_Mode;

        /// <summary>contactMask: bit f set = finger f (0 thumb .. 4 little).</summary>
        public void SetAppearance(VizMode mode, int contactMask) =>
            SetAppearance(mode == VizMode.ContactHighlight ? VizMode.Normal : mode, contactMask, mode == VizMode.ContactHighlight);

        /// <summary>
        /// mode sets the hand representation (V1); highlight overlays color + outline on the
        /// contacting fingers (V2) on top of any mode.
        /// </summary>
        public void SetAppearance(VizMode mode, int contactMask, bool highlight) =>
            SetAppearance(mode, contactMask, highlight, highlightColor, outlineColor);

        /// <summary>Same, with a custom highlight / outline tint (e.g. V4 input level).</summary>
        public void SetAppearance(VizMode mode, int contactMask, bool highlight, Color tint, Color outlineTint)
        {
            m_Mode = mode;
            m_Mask = contactMask;
            m_Highlight = highlight;
            m_TgtHL = tint;
            m_TgtOL = outlineTint;
        }

        Color m_TgtHL, m_TgtOL, m_CurHL, m_CurOL;

        void UpdateTint(float k)
        {
            m_CurHL = Color.Lerp(m_CurHL, m_TgtHL, k);
            m_CurOL = Color.Lerp(m_CurOL, m_TgtOL, k);
        }

        /// <summary>Target alpha of finger group g (0..4, 5 palm) for the current mode.</summary>
        float GroupAlpha(int g)
        {
            switch (m_Mode)
            {
                case VizMode.Transparent: return transparentAlpha;
                case VizMode.Hidden: return 0f;
                case VizMode.Partial:
                    int pm = m_Mask != 0 ? m_Mask : 0b11;
                    return g < 5 && (pm & (1 << g)) != 0 ? 0.95f : partialGhostAlpha;
                default: return 1f;
            }
        }

        float GroupHighlight(int g) => m_Highlight && g < 5 && (m_Mask & (1 << g)) != 0 ? 1f : 0f;

        [Header("Skinned hand (default hand model)")]
        [Tooltip("XR Hands sample 'Left/Right Hand Tracking' prefab. When set, it replaces the procedural hand.")]
        public GameObject skinnedHandPrefab;
        public Shader skinShader;

        SkinnedMeshRenderer m_Skin;
        Material m_SkinMat;
        readonly float[] m_AB = new float[6], m_AT = new float[6], m_HB = new float[6], m_HT = new float[6];
        static readonly int SkinColorId = Shader.PropertyToID("_SkinColor"), HLColorId = Shader.PropertyToID("_HLColor"),
            OutlineId = Shader.PropertyToID("_OutlineColor"), OutlineWidthId = Shader.PropertyToID("_OutlineWidth"),
            AB0 = Shader.PropertyToID("_AB0"), AB1 = Shader.PropertyToID("_AB1"), AT0 = Shader.PropertyToID("_AT0"), AT1 = Shader.PropertyToID("_AT1"),
            HB0 = Shader.PropertyToID("_HB0"), HB1 = Shader.PropertyToID("_HB1"), HT0 = Shader.PropertyToID("_HT0"), HT1 = Shader.PropertyToID("_HT1");

        void Awake()
        {
            m_TgtHL = m_CurHL = highlightColor;
            m_TgtOL = m_CurOL = outlineColor;
            if (skinnedHandPrefab && skinShader && BuildSkin()) return;
            Build();
        }

        bool BuildSkin()
        {
            // The sample prefab drives its skeleton in XR-origin space, so it lives directly under the rig.
            var parent = transform.parent ? transform.parent : transform;
            var go = Instantiate(skinnedHandPrefab, parent, false);
            go.name = side + " Hand (Skinned)";
            m_Skin = go.GetComponentInChildren<SkinnedMeshRenderer>(true);
            if (!m_Skin || !m_Skin.sharedMesh) { Destroy(go); return false; }

            // Tag every vertex with its finger group and fingertip weight from the skin weights.
            var bones = m_Skin.bones;
            var group = new int[bones.Length];
            var tip = new bool[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                string n = bones[b] ? bones[b].name : "";
                group[b] = n.Contains("Thumb") ? 0 : n.Contains("Index") ? 1 : n.Contains("Middle") ? 2 :
                           n.Contains("Ring") ? 3 : n.Contains("Little") ? 4 : 5;
                if (group[b] != 0 && n.Contains("Metacarpal")) group[b] = 5;
                tip[b] = n.Contains("Distal") || n.Contains("Tip");
            }
            var mesh = Instantiate(m_Skin.sharedMesh);
            var bw = mesh.boneWeights;
            var tags = new List<Vector2>(mesh.vertexCount);
            for (int v = 0; v < mesh.vertexCount; v++)
            {
                if (v >= bw.Length) { tags.Add(new Vector2(5, 0)); continue; }
                var w = bw[v];
                float t = 0f;
                if (w.boneIndex0 < tip.Length && tip[w.boneIndex0]) t += w.weight0;
                if (w.boneIndex1 < tip.Length && tip[w.boneIndex1]) t += w.weight1;
                if (w.boneIndex2 < tip.Length && tip[w.boneIndex2]) t += w.weight2;
                if (w.boneIndex3 < tip.Length && tip[w.boneIndex3]) t += w.weight3;
                int g = w.boneIndex0 < group.Length ? group[w.boneIndex0] : 5;
                tags.Add(new Vector2(g, g < 5 ? t : 0f));
            }
            mesh.SetUVs(2, tags);
            m_Skin.sharedMesh = mesh;

            m_SkinMat = new Material(skinShader);
            m_SkinMat.SetColor(SkinColorId, skinColor);
            m_SkinMat.SetColor(HLColorId, highlightColor);
            m_SkinMat.SetColor(OutlineId, outlineColor);
            m_SkinMat.SetFloat(OutlineWidthId, outlineWidth);
            var mats = new Material[m_Skin.sharedMaterials.Length > 0 ? m_Skin.sharedMaterials.Length : 1];
            for (int i = 0; i < mats.Length; i++) mats[i] = m_SkinMat;
            m_Skin.sharedMaterials = mats;
            m_Skin.shadowCastingMode = ShadowCastingMode.Off;
            for (int g = 0; g < 6; g++) { m_AB[g] = m_AT[g] = 1f; m_HB[g] = m_HT[g] = 0f; }
            return true;
        }

        void UpdateSkin()
        {
            float k = 1f - Mathf.Exp(-fadeSpeed * Time.deltaTime);
            UpdateTint(k);
            m_SkinMat.SetColor(HLColorId, m_CurHL);
            m_SkinMat.SetColor(OutlineId, m_CurOL);
            for (int g = 0; g < 6; g++)
            {
                float ab = GroupAlpha(g), at = ab;
                float hb = GroupHighlight(g), ht = hb;
                m_AB[g] = Mathf.Lerp(m_AB[g], ab, k); m_AT[g] = Mathf.Lerp(m_AT[g], at, k);
                m_HB[g] = Mathf.Lerp(m_HB[g], hb, k); m_HT[g] = Mathf.Lerp(m_HT[g], ht, k);
            }
            m_SkinMat.SetVector(AB0, new Vector4(m_AB[0], m_AB[1], m_AB[2], m_AB[3])); m_SkinMat.SetVector(AB1, new Vector4(m_AB[4], m_AB[5]));
            m_SkinMat.SetVector(AT0, new Vector4(m_AT[0], m_AT[1], m_AT[2], m_AT[3])); m_SkinMat.SetVector(AT1, new Vector4(m_AT[4], m_AT[5]));
            m_SkinMat.SetVector(HB0, new Vector4(m_HB[0], m_HB[1], m_HB[2], m_HB[3])); m_SkinMat.SetVector(HB1, new Vector4(m_HB[4], m_HB[5]));
            m_SkinMat.SetVector(HT0, new Vector4(m_HT[0], m_HT[1], m_HT[2], m_HT[3])); m_SkinMat.SetVector(HT1, new Vector4(m_HT[4], m_HT[5]));
        }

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
            if (m_Skin) { UpdateSkin(); return; }
            var ht = HandTracking.Instance;
            var s = ht != null ? ht.hands[(int)side] : null;
            bool vis = s != null && s.tracked;
            if (m_Root.activeSelf != vis) m_Root.SetActive(vis);
            if (!vis) return;

            float k = 1f - Mathf.Exp(-fadeSpeed * Time.deltaTime);
            UpdateTint(k);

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
                p.tgtAlpha = GroupAlpha(p.finger);
                p.tgtHl = GroupHighlight(p.finger);
                p.alpha = Mathf.Lerp(p.alpha, p.tgtAlpha, k);
                p.hl = Mathf.Lerp(p.hl, p.tgtHl, k);

                bool visible = p.alpha > 0.01f;
                p.r.enabled = visible;
                if (!visible) continue;

                var c = Color.Lerp(skinColor, m_CurHL, p.hl);
                c.a = p.alpha;
                p.surf.SetColor(ColorId, c);
                p.surf.SetColor(EmissionId, m_CurHL * (0.35f * p.hl));

                bool wantOutline = p.hl > 0.3f && !p.palmBox;
                if (wantOutline)
                {
                    var oc = m_CurOL;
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
