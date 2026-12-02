using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace VRTasks
{
    public enum HandSide { Left = 0, Right = 1 }

    /// <summary>OpenXR joint index layout (XRHandJointID.ToIndex()).</summary>
    public static class HJ
    {
        public const int Wrist = 0, Palm = 1;
        public const int ThumbMeta = 2, ThumbProx = 3, ThumbDist = 4, ThumbTip = 5;
        public const int IndexMeta = 6, IndexProx = 7, IndexInter = 8, IndexDist = 9, IndexTip = 10;
        public const int MiddleMeta = 11, MiddleProx = 12, MiddleInter = 13, MiddleDist = 14, MiddleTip = 15;
        public const int RingMeta = 16, RingProx = 17, RingInter = 18, RingDist = 19, RingTip = 20;
        public const int LittleMeta = 21, LittleProx = 22, LittleInter = 23, LittleDist = 24, LittleTip = 25;
        public const int Count = 26;

        public static readonly int[] Tips = { ThumbTip, IndexTip, MiddleTip, RingTip, LittleTip };
        public static readonly int[] Distals = { ThumbDist, IndexDist, MiddleDist, RingDist, LittleDist };

        /// <summary>0 thumb .. 4 little, 5 = wrist/palm.</summary>
        public static int FingerOf(int joint)
        {
            if (joint < 2) return 5;
            if (joint < 6) return 0;
            return (joint - 6) / 5 + 1;
        }
    }

    /// <summary>Reads XR Hands joint poses every frame and exposes them in world space.</summary>
    [DefaultExecutionOrder(-100)]
    public class HandTracking : MonoBehaviour
    {
        public static HandTracking Instance { get; private set; }

        [Tooltip("XR session origin. Joint poses are reported relative to this transform.")]
        public Transform trackingSpace;

        public class HandState
        {
            public bool tracked;
            public readonly Vector3[] pos = new Vector3[HJ.Count];
            public readonly Quaternion[] rot = new Quaternion[HJ.Count];
            public readonly bool[] valid = new bool[HJ.Count];
            public Pose PalmPose => new Pose(pos[HJ.Palm], rot[HJ.Palm]);
            public Pose WristPose => new Pose(pos[HJ.Wrist], rot[HJ.Wrist]);
        }

        public readonly HandState[] hands = { new HandState(), new HandState() };

        XRHandSubsystem m_Subsystem;
        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        void Awake()
        {
            Instance = this;
            if (trackingSpace == null) trackingSpace = transform;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Update() => Poll();

        void Poll()
        {
            if (m_Subsystem == null || !m_Subsystem.running)
            {
                m_Subsystem = null;
                s_Subsystems.Clear();
                SubsystemManager.GetSubsystems(s_Subsystems);
                foreach (var s in s_Subsystems)
                    if (s.running) { m_Subsystem = s; break; }
            }

            if (m_Subsystem == null)
            {
                hands[0].tracked = hands[1].tracked = false;
                return;
            }

            Read(m_Subsystem.leftHand, hands[0]);
            Read(m_Subsystem.rightHand, hands[1]);
        }

        void Read(XRHand hand, HandState st)
        {
            st.tracked = hand.isTracked;
            if (!hand.isTracked) return;
            for (int i = 0; i < HJ.Count; i++)
            {
                var joint = hand.GetJoint(XRHandJointIDUtility.FromIndex(i));
                if (joint.TryGetPose(out Pose p))
                {
                    st.pos[i] = trackingSpace.TransformPoint(p.position);
                    st.rot[i] = trackingSpace.rotation * p.rotation;
                    st.valid[i] = true;
                }
                else st.valid[i] = false;
            }
            // Palm is required for grasp following; treat a hand without it as untracked.
            if (!st.valid[HJ.Palm] || !st.valid[HJ.Wrist]) st.tracked = false;
        }
    }
}
