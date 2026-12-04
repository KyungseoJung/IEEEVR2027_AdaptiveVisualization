using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace VRTasks
{
    /// <summary>Minimal XR rig: floor-level tracking origin and head pose applied to the camera.</summary>
    public class RigBootstrap : MonoBehaviour
    {
        public Camera head;

        /// <summary>When true the head pose is not applied (camera stays where it was put; used for video capture).</summary>
        public static bool HeadLocked;

        [Header("Game view (desktop mirror)")]
        [Tooltip("Show a centered (between-the-eyes) view in the Game view instead of the left-eye mirror, " +
                 "which looks shifted to the left compared with the headset.")]
        public bool centeredGameView = true;
        [Tooltip("Match the headset's field of view, so objects look as near / far in the Game view as in the HMD.")]
        public bool matchHeadsetFov = true;
        [Tooltip("With matchHeadsetFov: 1 = same as the headset; above 1 zooms in (closer), below 1 zooms out.")]
        [Range(0.5f, 2f)] public float gameViewZoom = 1f;
        [Tooltip("Vertical field of view of the centered Game view (deg) when matchHeadsetFov is off.")]
        [Range(30f, 110f)] public float gameViewFov = 75f;

        Camera m_GameViewCam;

        static readonly List<XRInputSubsystem> s_Inputs = new List<XRInputSubsystem>();

        IEnumerator Start()
        {
            if (centeredGameView) CreateGameViewCamera();

            // Subsystems may start a few frames after scene load.
            for (int i = 0; i < 60; i++)
            {
                s_Inputs.Clear();
                SubsystemManager.GetSubsystems(s_Inputs);
                bool done = false;
                foreach (var s in s_Inputs)
                    if (s.running && s.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor)) done = true;
                if (done) yield break;
                yield return new WaitForSeconds(0.1f);
            }
            Debug.LogWarning("[VRTasks] Could not set Floor tracking origin.");
        }

        void OnEnable() => Application.onBeforeRender += UpdateHead;
        void OnDisable() => Application.onBeforeRender -= UpdateHead;
        void Update()
        {
            UpdateHead();
            if (m_GameViewCam) m_GameViewCam.fieldOfView = GameViewVerticalFov();
        }

        /// <summary>
        /// Headset match: the eye's horizontal field of view fills the Game view width (what the HMD mirror showed),
        /// converted to a vertical field of view for the Game view's aspect, then scaled by gameViewZoom.
        /// </summary>
        float GameViewVerticalFov()
        {
            float v = gameViewFov;
            if (matchHeadsetFov && head != null && head.stereoEnabled)
            {
                Matrix4x4 p = head.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left);
                if (p.m00 > 1e-4f)
                {
                    float h = 2f * Mathf.Atan(1f / p.m00) * Mathf.Rad2Deg;
                    v = Camera.HorizontalToVerticalFieldOfView(h, m_GameViewCam.aspect);
                }
            }
            float zoom = Mathf.Max(gameViewZoom, 0.01f);
            float t = Mathf.Tan(0.5f * v * Mathf.Deg2Rad) / (matchHeadsetFov ? zoom : 1f);
            return Mathf.Clamp(2f * Mathf.Atan(t) * Mathf.Rad2Deg, 10f, 150f);
        }

        /// <summary>
        /// Mono copy of the head camera (same culling, clear and post-processing) at the center eye, drawn to the
        /// Game view. The XR mirror is turned off so it does not draw the left eye over it; the headset is unaffected.
        /// </summary>
        void CreateGameViewCamera()
        {
            if (head == null) return;
            var holder = new GameObject("GameViewCamHolder");
            holder.SetActive(false); // the copy stays inactive (no Awake/OnEnable) while it is stripped
            var go = Instantiate(head.gameObject, holder.transform);
            go.name = "GameViewCam (centered)";
            go.tag = "Untagged";
            for (int i = go.transform.childCount - 1; i >= 0; i--) DestroyImmediate(go.transform.GetChild(i).gameObject);
            foreach (var c in go.GetComponents<Component>())
            {
                if (c is Transform || c is Camera) continue;
                if (c.GetType().Name == "PostProcessLayer") continue;
                DestroyImmediate(c);
            }
            m_GameViewCam = go.GetComponent<Camera>();
            m_GameViewCam.stereoTargetEye = StereoTargetEyeMask.None;
            m_GameViewCam.targetDisplay = 0;
            m_GameViewCam.depth = head.depth + 1;
            m_GameViewCam.fieldOfView = GameViewVerticalFov();
            go.transform.SetParent(head.transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            Destroy(holder);
            go.SetActive(true);
            XRSettings.gameViewRenderMode = GameViewRenderMode.None;
        }

        [BeforeRenderOrder(-100)]
        void UpdateHead()
        {
            if (head == null || HeadLocked) return;
            var dev = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!dev.isValid) return;
            if (!dev.TryGetFeatureValue(CommonUsages.centerEyePosition, out Vector3 p) &&
                !dev.TryGetFeatureValue(CommonUsages.devicePosition, out p)) return;
            if (!dev.TryGetFeatureValue(CommonUsages.centerEyeRotation, out Quaternion r) &&
                !dev.TryGetFeatureValue(CommonUsages.deviceRotation, out r)) return;
            head.transform.localPosition = p;
            head.transform.localRotation = r;
        }
    }
}
