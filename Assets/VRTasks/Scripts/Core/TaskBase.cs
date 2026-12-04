using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRTasks
{
    public enum VizCondition { Adaptive, Baseline }

    public enum Subtask { Idle, Reach, Reposition, Grasp, Disengage, Move, Position, Turn, ApplyPressure, Stabilize, ReleaseLoad, Done }

    /// <summary>
    /// Shared trial flow, logging, experimenter keys, table/HUD and hand visualization routing.
    /// The transform of this object is the table-top center; +Z points away from the participant.
    ///
    /// Experimenter keys: V toggle condition, N next trial, P previous trial, R restart trial,
    /// C place table in front of the participant's head.
    /// </summary>
    public abstract class TaskBase : MonoBehaviour
    {
        [Header("Session")]
        public string participantId = "P00";
        public VizCondition condition = VizCondition.Adaptive;

        public enum PositionHandStyle { ContactFingersOnly, Invisible }

        [Header("Visualization dimensions (Adaptive only; keys 1-5)")]
        [Tooltip("V1 hand representation: Move = semi-transparent, Position = contact fingers / invisible, Turn & Apply Pressure keep the previous one.")]
        public bool v1HandRepresentation = true;
        [Tooltip("V2 contact highlight: color + outline on contacting fingers during Grasp (also re-grasps mid-manipulation).")]
        public bool v2ContactHighlight = true;
        [Tooltip("V2 minimum display time after the grab is confirmed (s).")]
        public float v2MinDuration = 0.6f;
        [Tooltip("V3 spatial guides: constrained movement range, rotation direction, alignment, separation direction.")]
        public bool v3Guides = true;
        [Tooltip("V4 input feedback: Apply Pressure current input vs. threshold.")]
        public bool v4InputFeedback = true;
        [Tooltip("V1 during Position: show only the contacting fingers, or hide the whole hand.")]
        public PositionHandStyle positionHandStyle = PositionHandStyle.ContactFingersOnly;

        public bool autoAdvance = true;
        public float autoAdvanceDelay = 2f;
        public bool autoPlaceOnStart = true;

        [Header("Assets")]
        public Shader guideShader;
        public Material objectMaterial;
        public TaskMaterials mats;
        public HandVisual[] handVisuals = new HandVisual[2];
        [Tooltip("XR rig root. Recentering (C key / auto) moves this so the participant sits at this desk.")]
        public Transform rig;
        [Tooltip("Eye height above the desk top after recentering (m).")]
        public float eyeAboveDesk = 0.45f;
        [Tooltip("Horizontal distance from the desk-top origin back to the eyes (m).")]
        public float eyeBehindOrigin = 0.48f;

        protected TaskLogger log;
        protected Material guideMat;
        protected Transform world;
        protected int trialIndex;
        protected float trialStart;
        protected Subtask phase = Subtask.Idle;
        protected float phaseStart;
        protected bool trialDone;
        protected string phaseTarget = "";

        float m_DoneTime;
        bool m_Placed;
        float m_HeadSince = -1f;
        TextMesh m_Hud;
        readonly List<Material> m_OwnedMats = new List<Material>();
        readonly List<Mesh> m_OwnedMeshes = new List<Mesh>();

        protected abstract string TaskName { get; }
        protected abstract int TrialCount { get; }
        protected abstract string TrialHeader { get; }
        protected abstract void BuildTrial(int index);
        protected abstract void TickTask();
        protected virtual string HudExtra => "";

        protected bool Adaptive => condition == VizCondition.Adaptive;
        protected bool V1 => Adaptive && v1HandRepresentation;
        protected bool V2 => Adaptive && v2ContactHighlight;
        protected bool V3 => Adaptive && v3Guides;
        protected bool V4 => Adaptive && v4InputFeedback;
        string VizFlags => Adaptive
            ? $"V1{(v1HandRepresentation ? "+" : "-")} V2{(v2ContactHighlight ? "+" : "-")} V3{(v3Guides ? "+" : "-")} V4{(v4InputFeedback ? "+" : "-")}  Pos:{(positionHandStyle == PositionHandStyle.Invisible ? "hide" : "fingers")}"
            : "no viz";
        protected string Cond => condition.ToString();
        protected float TrialTime => Time.time - trialStart;

        protected virtual void Start()
        {
            guideMat = new Material(guideShader);
            log = new TaskLogger(TaskName, participantId, TrialHeader);
            BuildEnvironment();
            StartTrial(0);
        }

        [Header("HUD (head-locked, top-right of view)")]
        [Tooltip("HUD position in head space (m): x right, y up, z forward.")]
        public Vector3 hudOffset = new Vector3(0.17f, 0.12f, 0.6f);
        public float hudCharSize = 0.003f;

        Transform m_HudRoot, m_HudBack;
        MeshRenderer m_HudText;
        readonly List<string> m_VizNotes = new List<string>();

        void BuildEnvironment()
        {
            m_HudRoot = new GameObject("HUD").transform;
            m_HudRoot.SetParent(transform, false);

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(m_HudRoot, false);
            m_Hud = textGo.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Hud.font = font;
            m_HudText = textGo.GetComponent<MeshRenderer>();
            m_HudText.sharedMaterial = font.material;
            m_Hud.fontSize = 64;
            m_Hud.characterSize = hudCharSize;
            m_Hud.anchor = TextAnchor.UpperRight;
            m_Hud.alignment = TextAlignment.Left;
            m_Hud.color = Color.white;

            // Dark translucent backing card so the text reads on the bright room.
            var backGo = new GameObject("Back");
            backGo.transform.SetParent(m_HudRoot, false);
            var q = new Mesh { name = "HudBack" };
            q.vertices = new[] { new Vector3(-1, 0, 0), new Vector3(0, 0, 0), new Vector3(0, -1, 0), new Vector3(-1, -1, 0) };
            q.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            q.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            backGo.AddComponent<MeshFilter>().sharedMesh = q;
            var backMat = new Material(guideShader) { color = new Color(0.05f, 0.06f, 0.08f, 0.55f), renderQueue = 2990 };
            m_OwnedHudMat = backMat;
            backGo.AddComponent<MeshRenderer>().sharedMaterial = backMat;
            m_HudBack = backGo.transform;
            m_HudBack.localPosition = new Vector3(0f, 0f, 0.001f);
        }

        Material m_OwnedHudMat;
        bool m_HudHiddenForVideo;

        [Header("Supplementary video: locked view while recording (desk space; set with the L key)")]
        [Tooltip("Locked eye position relative to the desk-top origin (m). Set it by aiming with the L key.")]
        public Vector3 videoCamPosition = new Vector3(0f, 0.45f, -0.48f);
        [Tooltip("Locked view rotation relative to the desk (Euler deg: x = look down, y = turn right).")]
        public Vector3 videoCamRotation = new Vector3(38.7f, 3f, 0f);

        bool m_ViewAiming;

        /// <summary>
        /// While recording, head tracking is paused and the HMD camera is held at videoCamPosition /
        /// videoCamRotation (desk space), so the recorded view does not move with the head. Hands stay tracked.
        /// L key: first press frees the head to look for a view, second press takes the current head pose as the
        /// new locked view (written back into this component when Play stops).
        /// </summary>
        void UpdateVideoHeadLock()
        {
            bool lockNow = VideoCapture.LockView && m_Placed && !m_ViewAiming;
            if (!lockNow)
            {
                if (RigBootstrap.HeadLocked) RigBootstrap.HeadLocked = false;
                return;
            }
            var cam = Camera.main;
            if (!cam) return;
            RigBootstrap.HeadLocked = true;
            cam.transform.SetPositionAndRotation(transform.TransformPoint(videoCamPosition),
                transform.rotation * Quaternion.Euler(videoCamRotation));
        }

        void ToggleViewAiming()
        {
            if (!m_ViewAiming)
            {
                m_ViewAiming = true; // head follows again; look for the view you want
                Debug.Log("[VRTasks] View aiming: look where the video should look, then press L again.");
                return;
            }
            var cam = Camera.main;
            if (!cam) return;
            m_ViewAiming = false;
            videoCamPosition = transform.InverseTransformPoint(cam.transform.position);
            Vector3 e = (Quaternion.Inverse(transform.rotation) * cam.transform.rotation).eulerAngles;
            e.z = 0f; // keep the horizon level
            for (int i = 0; i < 2; i++) if (e[i] > 180f) e[i] -= 360f;
            videoCamRotation = e;
            VideoCapture.SetPendingView(videoCamPosition, videoCamRotation);
            LogEvent("VideoViewSet", $"{videoCamPosition} {videoCamRotation}");
            Debug.Log($"[VRTasks] Video view set: position {videoCamPosition}, rotation {videoCamRotation} (saved when Play stops).");
        }

        /// <summary>Adds a line to the HUD's visualization list for this frame (deduplicated).</summary>
        protected void NoteViz(string line)
        {
            if (!m_VizNotes.Contains(line)) m_VizNotes.Add(line);
        }

        static string SubtaskLabel(Subtask s)
        {
            switch (s)
            {
                case Subtask.ApplyPressure: return "Apply Pressure";
                case Subtask.ReleaseLoad: return "Release Load";
                case Subtask.Done: return "Idle";
                default: return s.ToString();
            }
        }

        protected void StartTrial(int index)
        {
            if (world) Destroy(world.gameObject);
            foreach (var m in m_OwnedMats) Destroy(m);
            m_OwnedMats.Clear();
            foreach (var m in m_OwnedMeshes) Destroy(m);
            m_OwnedMeshes.Clear();

            trialIndex = Mathf.Clamp(index, 0, TrialCount - 1);
            world = new GameObject("Trial" + (trialIndex + 1)).transform;
            world.SetParent(transform, false);
            trialStart = Time.time;
            trialDone = false;
            phase = Subtask.Idle;
            BuildTrial(trialIndex);
            log.Event(trialIndex + 1, Cond, phase.ToString(), "TrialStart");
            SetPhase(Subtask.Reach, "");
        }

        protected virtual void Update()
        {
            HandleKeys();
            TryAutoPlace();
            m_VizNotes.Clear();

            if (!trialDone) TickTask();
            else if (autoAdvance && Time.time - m_DoneTime > autoAdvanceDelay && trialIndex < TrialCount - 1)
                StartTrial(trialIndex + 1);

            UpdateHud();
            UpdateVideoHeadLock();
        }

        void HandleKeys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.vKey.wasPressedThisFrame)
            {
                condition = Adaptive ? VizCondition.Baseline : VizCondition.Adaptive;
                log.Event(trialIndex + 1, Cond, phase.ToString(), "ConditionChanged");
            }
            if (kb.nKey.wasPressedThisFrame)
            {
                if (!trialDone) log.Event(trialIndex + 1, Cond, phase.ToString(), "TrialSkipped");
                StartTrial(trialIndex + 1);
            }
            if (kb.pKey.wasPressedThisFrame) StartTrial(trialIndex - 1);
            if (kb.rKey.wasPressedThisFrame)
            {
                log.Event(trialIndex + 1, Cond, phase.ToString(), "TrialRestarted");
                StartTrial(trialIndex);
            }
            if (kb.cKey.wasPressedThisFrame) PlaceInFrontOfHead();
            if (kb.digit1Key.wasPressedThisFrame) { v1HandRepresentation = !v1HandRepresentation; LogEvent("VizToggled", "V1=" + v1HandRepresentation); }
            if (kb.digit2Key.wasPressedThisFrame) { v2ContactHighlight = !v2ContactHighlight; LogEvent("VizToggled", "V2=" + v2ContactHighlight); }
            if (kb.digit3Key.wasPressedThisFrame) { v3Guides = !v3Guides; LogEvent("VizToggled", "V3=" + v3Guides); }
            if (kb.digit4Key.wasPressedThisFrame) { v4InputFeedback = !v4InputFeedback; LogEvent("VizToggled", "V4=" + v4InputFeedback); }
            if (kb.digit5Key.wasPressedThisFrame)
            {
                positionHandStyle = positionHandStyle == PositionHandStyle.Invisible ? PositionHandStyle.ContactFingersOnly : PositionHandStyle.Invisible;
                LogEvent("VizToggled", "PositionHand=" + positionHandStyle);
            }
            if (kb.lKey.wasPressedThisFrame) ToggleViewAiming();
            if (kb.hKey.wasPressedThisFrame && m_HudRoot) m_HudRoot.gameObject.SetActive(!m_HudRoot.gameObject.activeSelf);
        }

        void TryAutoPlace()
        {
            if (!autoPlaceOnStart || m_Placed) return;
            var head = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);
            bool tracked = head.isValid &&
                head.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked, out bool t) && t;
            if (!tracked) { m_HeadSince = -1f; return; }
            if (m_HeadSince < 0f) m_HeadSince = Time.time;
            if (Time.time - m_HeadSince > 1.0f) PlaceInFrontOfHead(); // let the pose settle
        }

        /// <summary>
        /// Moves the XR rig (not the desk) so the participant's eyes are eyeBehindOrigin behind and
        /// eyeAboveDesk above the desk-top origin, facing the apparatus. Without a rig the desk moves instead.
        /// </summary>
        public void PlaceInFrontOfHead()
        {
            var cam = Camera.main;
            if (!cam) return;
            m_Placed = true;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();

            if (rig == null)
            {
                Vector3 p = cam.transform.position + fwd * eyeBehindOrigin;
                p.y = cam.transform.position.y - eyeAboveDesk;
                transform.SetPositionAndRotation(p, Quaternion.LookRotation(fwd, Vector3.up));
                LogEvent("TablePlaced", $"{p.x:F3} {p.y:F3} {p.z:F3}");
                return;
            }

            Vector3 deskFwd = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            float yaw = Vector3.SignedAngle(fwd, deskFwd, Vector3.up);
            rig.RotateAround(cam.transform.position, Vector3.up, yaw);
            Vector3 eyeTarget = transform.position - deskFwd * eyeBehindOrigin + Vector3.up * eyeAboveDesk;
            rig.position += eyeTarget - cam.transform.position;
            LogEvent("RigRecentered", $"yaw={yaw:F1}");
        }

        void UpdateHud()
        {
            if (!m_Hud) return;
            // Head-locked: parented to the camera like an overlay in the top-right corner of the view.
            var cam = Camera.main;
            if (cam && m_HudRoot.parent != cam.transform)
            {
                m_HudRoot.SetParent(cam.transform, false);
                m_HudRoot.localRotation = Quaternion.identity;
            }
            m_HudRoot.localPosition = hudOffset;
            m_Hud.characterSize = hudCharSize;

            var sb = new System.Text.StringBuilder();
            sb.Append(SubtaskLabel(phase));
            if (!Adaptive) sb.Append("\n  No visualization (Baseline)");
            else if (m_VizNotes.Count == 0) sb.Append("\n  No visualization");
            else
            {
                m_VizNotes.Sort(System.StringComparer.Ordinal);
                foreach (var n in m_VizNotes) sb.Append("\n  ").Append(n);
            }
            string text = sb.ToString();
            if (m_Hud.text != text) m_Hud.text = text;

            // Supplementary video: log the timeline and keep the HUD out of the recording (labels are added in post).
            if (VideoCapture.Recording)
            {
                VideoCapture.Log(TaskName, trialIndex + 1, Cond, SubtaskLabel(phase), m_VizNotes);
                if (m_HudRoot.gameObject.activeSelf) { m_HudRoot.gameObject.SetActive(false); m_HudHiddenForVideo = true; }
            }
            else if (m_HudHiddenForVideo)
            {
                m_HudRoot.gameObject.SetActive(true);
                m_HudHiddenForVideo = false;
            }

            // Fit the backing card to the text (local bounds of the text, which sits at the HUD origin).
            var b = m_HudText.localBounds;
            Vector3 size = b.size;
            float pad = hudCharSize * 4f;
            m_HudBack.localPosition = new Vector3(pad, pad, 0.001f);
            m_HudBack.localScale = new Vector3(Mathf.Abs(size.x) + 2f * pad, Mathf.Abs(size.y) + 2f * pad, 1f);
        }

        protected void SetPhase(Subtask p, string target)
        {
            if (p == phase && target == phaseTarget) return;
            if (phase != Subtask.Idle || Time.time > phaseStart)
                log.Event(trialIndex + 1, Cond, phase.ToString(), "PhaseEnd", F(Time.time - phaseStart, "F3"));
            log.Event(trialIndex + 1, Cond, p.ToString(), "PhaseStart", target);
            phase = p;
            phaseTarget = target;
            phaseStart = Time.time;
        }

        protected void LogEvent(string ev, string detail = "") =>
            log.Event(trialIndex + 1, Cond, phase.ToString(), ev, detail);

        protected void CompleteTrial(IEnumerable<string> values)
        {
            log.Trial(trialIndex + 1, Cond, values);
            LogEvent("TrialComplete");
            trialDone = true;
            m_DoneTime = Time.time;
            SetPhase(Subtask.Done, "");
            for (int h = 0; h < 2; h++) SetHandViz(h, VizMode.Normal, 0);
        }

        protected void SetHandViz(int hand, VizMode mode, int mask)
        {
            if (!Adaptive) mode = VizMode.Normal;
            var hv = handVisuals != null && hand < handVisuals.Length ? handVisuals[hand] : null;
            if (hv) hv.SetAppearance(mode, mask);
            if (hand >= 0 && hand < 2) m_V1Mode[hand] = VizMode.Normal;
        }

        readonly VizMode[] m_V1Mode = { VizMode.Normal, VizMode.Normal };

        static Gradient s_PressureGradient;
        /// <summary>V4 finger tint: bright yellow -> orange -> deep orange as input approaches the threshold.</summary>
        static Gradient PressureGradient
        {
            get
            {
                if (s_PressureGradient != null) return s_PressureGradient;
                s_PressureGradient = new Gradient();
                s_PressureGradient.SetKeys(
                    new[]
                    {
                        new GradientColorKey(new Color(1f, 0.92f, 0.25f), 0f),   // yellow
                        new GradientColorKey(new Color(1f, 0.62f, 0.10f), 0.5f), // orange
                        new GradientColorKey(new Color(0.85f, 0.25f, 0.0f), 1f)  // deep orange
                    },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
                return s_PressureGradient;
            }
        }

        /// <summary>
        /// Applies V1 (hand representation) and V2 (contact highlight) for the current element.
        /// V1: Move = transparent; Position = contact fingers only / invisible; Turn, Apply Pressure and
        /// Stabilize keep the previous representation (⑧⑨) until Release Load or another element restores it.
        /// V2: contacting fingers once control is actually secured (grab confirmed), held at least
        /// v2MinDuration so a short Grasp is still noticed; every re-grasp mid-manipulation shows it again (①).
        /// V4 (pressureLevel &gt;= 0, input / threshold): contacting fingers tinted by input level.
        /// The other hand is always drawn normally.
        /// </summary>
        protected void ApplyHandViz(int activeHand, Subtask sub, Graspable g, float pressureLevel = -1f)
        {
            for (int h = 0; h < 2; h++)
            {
                var hv = handVisuals != null && h < handVisuals.Length ? handVisuals[h] : null;
                if (h != activeHand || g == null)
                {
                    m_V1Mode[h] = VizMode.Normal;
                    if (hv) hv.SetAppearance(VizMode.Normal, 0, false);
                    continue;
                }

                switch (sub)
                {
                    case Subtask.Move: m_V1Mode[h] = VizMode.Transparent; break;
                    case Subtask.Position:
                        m_V1Mode[h] = positionHandStyle == PositionHandStyle.Invisible ? VizMode.Hidden : VizMode.Partial;
                        break;
                    case Subtask.Turn:
                    case Subtask.ApplyPressure:
                    case Subtask.Stabilize:
                        break; // keep previous
                    default: m_V1Mode[h] = VizMode.Normal; break;
                }

                VizMode mode = V1 ? m_V1Mode[h] : VizMode.Normal;
                switch (mode)
                {
                    case VizMode.Transparent: NoteViz("V1  Semi-transparent hand"); break;
                    case VizMode.Partial: NoteViz("V1  Contact fingers only"); break;
                    case VizMode.Hidden: NoteViz("V1  Hand hidden"); break;
                }
                bool held = g.IsGrabbed && g.GrabHand == h;
                if (V4 && held && pressureLevel > 0f)
                {
                    NoteViz("V4  Input / threshold");
                    // Below threshold: yellow -> deep orange gradient; at/above threshold: green.
                    Color c = pressureLevel >= 1f ? new Color(0.25f, 1f, 0.45f)
                        : PressureGradient.Evaluate(Mathf.Clamp01(pressureLevel));
                    if (hv) hv.SetAppearance(mode, g.contactMask[h], true, c, c);
                    continue;
                }
                bool hl = held && (sub == Subtask.Grasp || Time.time - g.GrabTime < v2MinDuration);
                if (V2 && hl) NoteViz("V2  Grasp confirmed (contact highlight)");
                if (hv) hv.SetAppearance(mode, g.contactMask[h], V2 && hl);
            }
        }

        protected Material NewMat(Color c)
        {
            var m = new Material(objectMaterial);
            m.color = c;
            m_OwnedMats.Add(m);
            return m;
        }

        /// <summary>Plastic / anodized finish from the generic Standard material.</summary>
        protected Material Finish(Color c, float smoothness, float metallic = 0f)
        {
            var m = new Material(mats && mats.plastic ? mats.plastic : objectMaterial);
            m.color = c;
            m.SetFloat("_Glossiness", smoothness);
            m.SetFloat("_Metallic", metallic);
            m_OwnedMats.Add(m);
            return m;
        }

        /// <summary>Palette material, or a tinted fallback when the palette entry is missing.</summary>
        protected Material Pal(Material m, Color fallback) => m ? m : Finish(fallback, 0.5f, 0.6f);

        /// <summary>Creates a mesh object in local space of parent. Colliders are convex MeshColliders.</summary>
        protected GameObject MakeMesh(string name, Transform parent, Mesh mesh, Material mat, Vector3 localPos,
            Quaternion localRot, bool collider = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (collider)
            {
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = true;
            }
            m_OwnedMeshes.Add(mesh);
            return go;
        }

        /// <summary>Places the palette's mounting screw head flush on a surface (decor, no collider).</summary>
        protected void Screw(Transform parent, Vector3 localPos, Vector3 localNormal, float headDiameter = 0.008f)
        {
            if (!mats || !mats.mountingScrew) return;
            var s = Instantiate(mats.mountingScrew, parent);
            foreach (var c in s.GetComponentsInChildren<Collider>()) DestroyImmediate(c);
            PropFitter.Fit(s.transform, parent, localPos, localNormal, headDiameter, PropFitter.Axis.Thinnest);
        }

        /// <summary>Creates a primitive in local space of parent. Cylinders get a convex MeshCollider.</summary>
        protected GameObject MakePrim(PrimitiveType type, string name, Transform parent, Vector3 localPos,
            Quaternion localRot, Vector3 scale, Color color, bool collider = true)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = objectMaterial ? NewMat(color) : null;

            var col = go.GetComponent<Collider>();
            if (!collider) DestroyImmediate(col);
            else if (type == PrimitiveType.Cylinder)
            {
                DestroyImmediate(col);
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                mc.convex = true;
            }
            return go;
        }

        protected GuideArrow NewArrow(string n) => new GuideArrow(n, world, guideMat);
        protected GuideLine NewLine(string n) => new GuideLine(n, world, guideMat);
        protected GuideArc NewArc(string n) => new GuideArc(n, world, guideMat);
        protected GuideGauge NewGauge(string n) => new GuideGauge(n, world, guideMat);
        protected GuideLabel NewLabel(string n) => new GuideLabel(n, world);
        protected GuideRing NewRing(string n) => new GuideRing(n, world, guideMat);

        /// <summary>Translucent target-pose copy of source (depth-tested, so it sits in the scene).</summary>
        protected GuideGhost NewGhost(string n, Transform source)
        {
            var m = new Material(guideMat);
            m.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.LessEqual);
            m.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
            m_OwnedMats.Add(m);
            var g = new GuideGhost(n, world, m, source);
            m_OwnedMeshes.AddRange(g.Meshes);
            return g;
        }

        protected readonly SubtaskClassifier classifier = new SubtaskClassifier();
        Graspable m_ClassTarget;

        /// <summary>Classifies the active hand against target g (see SubtaskClassifier) and returns that hand.</summary>
        protected int Classify(Graspable g, bool coupled, bool inPositionZone, float pressureRate, out Subtask sub)
        {
            if (g != m_ClassTarget) { classifier.ResetTarget(); m_ClassTarget = g; }
            int hand = g.IsGrabbed ? g.GrabHand : NearestHand(g, out _);
            var input = new SubtaskInput
            {
                hand = hand,
                holding = g.IsGrabbed,
                grabTime = g.GrabTime,
                contactMask = hand >= 0 ? g.contactMask[hand] : 0,
                handDistance = hand >= 0 ? g.handDistance[hand] : float.PositiveInfinity,
                objectPosition = g.transform.position,
                coupled = coupled,
                inPositionZone = inPositionZone,
                pressureRate = pressureRate
            };
            sub = classifier.Update(input, Time.time, Time.deltaTime);
            return hand;
        }

        /// <summary>Element whose visualization applies now (Stabilize/Idle keep the last active one).</summary>
        protected Subtask VizElement(Subtask s) => s == Subtask.Stabilize ? classifier.LastActive : s;

        /// <summary>Hand closest to the object (by surface distance), or -1.</summary>
        protected static int NearestHand(Graspable g, out float dist)
        {
            int h = g.handDistance[0] <= g.handDistance[1] ? 0 : 1;
            dist = g.handDistance[h];
            if (float.IsInfinity(dist)) h = -1;
            return h;
        }

        protected static string F(float v, string fmt = "F4") => v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);
    }
}
