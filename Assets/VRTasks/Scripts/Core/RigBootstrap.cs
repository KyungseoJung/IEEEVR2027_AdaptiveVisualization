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

        static readonly List<XRInputSubsystem> s_Inputs = new List<XRInputSubsystem>();

        IEnumerator Start()
        {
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
        void Update() => UpdateHead();

        [BeforeRenderOrder(-100)]
        void UpdateHead()
        {
            if (head == null) return;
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
