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
        public float eyeBehindOrigin = 0.38f;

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
        string m_Message = "";
        readonly List<Material> m_OwnedMats = new List<Material>();
        readonly List<Mesh> m_OwnedMeshes = new List<Mesh>();

        protected abstract string TaskName { get; }
        protected abstract int TrialCount { get; }
        protected abstract string TrialHeader { get; }
        protected abstract void BuildTrial(int index);
        protected abstract void TickTask();
        protected virtual string HudExtra => "";

        protected bool Adaptive => condition == VizCondition.Adaptive;
        protected string Cond => condition.ToString();
        protected float TrialTime => Time.time - trialStart;

        protected virtual void Start()
        {
            guideMat = new Material(guideShader);
            log = new TaskLogger(TaskName, participantId, TrialHeader);
            BuildEnvironment();
            StartTrial(0);
        }

        void BuildEnvironment()
        {
            var hudGo = new GameObject("HUD");
            hudGo.transform.SetParent(transform, false);
            hudGo.transform.localPosition = new Vector3(0f, 0.52f, 0.38f);
            m_Hud = hudGo.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Hud.font = font;
            hudGo.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            m_Hud.fontSize = 64;
            m_Hud.characterSize = 0.006f;
            m_Hud.anchor = TextAnchor.MiddleCenter;
            m_Hud.alignment = TextAlignment.Center;
            m_Hud.color = new Color(1f, 1f, 1f, 0.85f);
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
            m_Message = "";
            phase = Subtask.Idle;
            BuildTrial(trialIndex);
            log.Event(trialIndex + 1, Cond, phase.ToString(), "TrialStart");
            SetPhase(Subtask.Reach, "");
        }

        protected virtual void Update()
        {
            HandleKeys();
            TryAutoPlace();

            if (!trialDone) TickTask();
            else if (autoAdvance && Time.time - m_DoneTime > autoAdvanceDelay && trialIndex < TrialCount - 1)
                StartTrial(trialIndex + 1);

            UpdateHud();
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
            if (kb.hKey.wasPressedThisFrame && m_Hud) m_Hud.gameObject.SetActive(!m_Hud.gameObject.activeSelf);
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
            var cam = Camera.main;
            if (cam) m_Hud.transform.rotation = Quaternion.LookRotation(m_Hud.transform.position - cam.transform.position, Vector3.up);
            m_Hud.text = $"{TaskName}  Trial {trialIndex + 1}/{TrialCount}  [{condition}]\n{phase} {phaseTarget}\n{m_Message}{HudExtra}";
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
            m_Message = trialIndex < TrialCount - 1 ? "Done!" : "All trials done!";
            for (int h = 0; h < 2; h++) SetHandViz(h, VizMode.Normal, 0);
        }

        protected void SetHandViz(int hand, VizMode mode, int mask)
        {
            if (!Adaptive) mode = VizMode.Normal;
            var hv = handVisuals != null && hand < handVisuals.Length ? handVisuals[hand] : null;
            if (hv) hv.SetAppearance(mode, mask);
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
