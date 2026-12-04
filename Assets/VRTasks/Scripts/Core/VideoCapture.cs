using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace VRTasks
{
    /// <summary>
    /// Subtask / visualization timeline for the supplementary video, written next to the movie that the
    /// editor-side recorder (VideoRecordOnPlay) captures. One row per change of trial, subtask or active
    /// visualization; video_t is seconds since the recording started (Variable frame rate, so it is real time).
    /// While recording, the head-locked HUD is hidden because the labels are added in post-editing.
    /// </summary>
    public static class VideoCapture
    {
        public static bool Recording { get; private set; }
        /// <summary>Set by the editor (VRTasks/Video/Lock Head View): hold the HMD view at the task's video pose.</summary>
        public static bool LockView;
        public static float StartTime { get; private set; }
        static string s_Path;
        static string s_Last;

        /// <summary>View chosen with the L key during Play; the editor writes it into the scene after Play stops.</summary>
        public static bool HasPendingView { get; private set; }
        public static Vector3 PendingViewPosition { get; private set; }
        public static Vector3 PendingViewRotation { get; private set; }

        public static void SetPendingView(Vector3 position, Vector3 rotation)
        {
            HasPendingView = true;
            PendingViewPosition = position;
            PendingViewRotation = rotation;
        }

        public static void ClearPendingView() => HasPendingView = false;

        public static void Begin(string csvPath)
        {
            s_Path = csvPath;
            s_Last = null;
            StartTime = Time.time;
            Recording = true;
            File.WriteAllText(s_Path, "video_t,frame,task,trial,condition,subtask,viz\n");
            Debug.Log("[VRTasks] Video timeline -> " + s_Path);
        }

        public static void End()
        {
            Recording = false;
            s_Path = null;
        }

        public static void Log(string task, int trial, string condition, string subtask, IList<string> viz)
        {
            if (!Recording || s_Path == null) return;
            var parts = new List<string>(viz.Count);
            foreach (var v in viz) parts.Add(v.Replace("  ", " "));
            string vizStr = string.Join(" | ", parts);
            string key = $"{task},{trial},{condition},{subtask},\"{vizStr}\"";
            if (key == s_Last) return;
            s_Last = key;
            string t = (Time.time - StartTime).ToString("F3", CultureInfo.InvariantCulture);
            File.AppendAllText(s_Path, $"{t},{Time.frameCount},{key}\n");
        }
    }
}
