using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRTasks.EditorTools
{
    /// <summary>
    /// Supplementary-video helpers, all toggled from the VRTasks/Video menu:
    /// - Write Subtask Timeline (on): each Play in a task scene writes &lt;project&gt;/Recordings/&lt;Scene&gt;_&lt;stamp&gt;.csv
    ///   (subtask / visualization changes) and hides the head-locked HUD, since labels are added in post.
    /// - Record Movie On Play (off): also records the Game View to a matching .mp4 with Unity Recorder.
    /// - Lock Head View (on): holds the HMD view at the task's videoCamPosition / videoCamRotation (L key to re-aim).
    /// </summary>
    [InitializeOnLoad]
    static class VideoRecordOnPlay
    {
        const string k_PrefTimeline = "VRTasks.Video.Timeline";
        const string k_PrefMovie = "VRTasks.Video.RecordMovie";
        const string k_PrefLock = "VRTasks.Video.LockView";
        const string k_MenuTimeline = "VRTasks/Video/Write Subtask Timeline";
        const string k_MenuMovie = "VRTasks/Video/Record Movie On Play";
        const string k_MenuLock = "VRTasks/Video/Lock Head View";
        const int k_StartDelayFrames = 30; // let XR and the scene settle first

        static RecorderController s_Controller;
        static int s_Wait;

        static bool Timeline => EditorPrefs.GetBool(k_PrefTimeline, true);
        static bool Movie => EditorPrefs.GetBool(k_PrefMovie, false);
        static bool LockView => EditorPrefs.GetBool(k_PrefLock, true);

        static VideoRecordOnPlay()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        [MenuItem(k_MenuTimeline, false, 1)] static void ToggleTimeline() => EditorPrefs.SetBool(k_PrefTimeline, !Timeline);
        [MenuItem(k_MenuTimeline, true)] static bool ValidateTimeline() { Menu.SetChecked(k_MenuTimeline, Timeline); return true; }
        [MenuItem(k_MenuMovie, false, 2)] static void ToggleMovie() => EditorPrefs.SetBool(k_PrefMovie, !Movie);
        [MenuItem(k_MenuMovie, true)] static bool ValidateMovie() { Menu.SetChecked(k_MenuMovie, Movie); return true; }
        [MenuItem(k_MenuLock, false, 3)] static void ToggleLock() => EditorPrefs.SetBool(k_PrefLock, !LockView);
        [MenuItem(k_MenuLock, true)] static bool ValidateLock() { Menu.SetChecked(k_MenuLock, LockView); return true; }

        [MenuItem("VRTasks/Video/Open Recordings Folder", false, 20)]
        static void OpenFolder()
        {
            Directory.CreateDirectory(Folder);
            EditorUtility.RevealInFinder(Folder);
        }

        static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Recordings"));

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode)
            {
                VideoCapture.LockView = LockView;
                if (Timeline || Movie)
                {
                    s_Wait = k_StartDelayFrames;
                    EditorApplication.update += WaitThenStart;
                }
            }
            else if (s == PlayModeStateChange.ExitingPlayMode)
            {
                EditorApplication.update -= WaitThenStart;
                Stop();
                VideoCapture.LockView = false;
            }
            else if (s == PlayModeStateChange.EnteredEditMode)
            {
                ApplyPendingView();
            }
        }

        /// <summary>Writes the view chosen with the L key into the scene's task component (Play-mode edits are lost otherwise).</summary>
        static void ApplyPendingView()
        {
            if (!VideoCapture.HasPendingView) return;
            VideoCapture.ClearPendingView();
            var task = UnityEngine.Object.FindFirstObjectByType<TaskBase>();
            if (task == null) return;
            Undo.RecordObject(task, "Set Video View");
            task.videoCamPosition = VideoCapture.PendingViewPosition;
            task.videoCamRotation = VideoCapture.PendingViewRotation;
            EditorUtility.SetDirty(task);
            EditorSceneManager.MarkSceneDirty(task.gameObject.scene);
            Debug.Log($"[VRTasks] Video view saved into {task.gameObject.scene.name} ({task.name}). Press Ctrl+S to keep it.");
        }

        static void WaitThenStart()
        {
            if (!EditorApplication.isPlaying) { EditorApplication.update -= WaitThenStart; return; }
            if (--s_Wait > 0) return;
            EditorApplication.update -= WaitThenStart;
            if (UnityEngine.Object.FindFirstObjectByType<TaskBase>() == null) return; // not a task scene
            Begin();
        }

        static void Begin()
        {
            Directory.CreateDirectory(Folder);
            string baseName = $"{SceneManager.GetActiveScene().name}_{DateTime.Now:yyyyMMdd_HHmmss}";
            string basePath = Path.Combine(Folder, baseName);

            if (Movie && !StartMovie(basePath)) return;
            VideoCapture.Begin(basePath + ".csv");
        }

        static bool StartMovie(string basePath)
        {
            var movie = ScriptableObject.CreateInstance<MovieRecorderSettings>();
            movie.name = "VRTasks Supplementary Video";
            movie.Enabled = true;
            movie.EncoderSettings = new CoreEncoderSettings
            {
                Codec = CoreEncoderSettings.OutputCodec.MP4,
                EncodingQuality = CoreEncoderSettings.VideoEncodingQuality.High
            };
            movie.CaptureAudio = false;
            movie.ImageInputSettings = new GameViewInputSettings { OutputWidth = 1920, OutputHeight = 1080 };
            movie.OutputFile = basePath; // extension added by the recorder

            var settings = ScriptableObject.CreateInstance<RecorderControllerSettings>();
            settings.AddRecorderSettings(movie);
            settings.SetRecordModeToManual();
            settings.FrameRatePlayback = FrameRatePlayback.Variable; // never slow the VR session down
            settings.FrameRate = 60f;
            settings.CapFrameRate = false;

            s_Controller = new RecorderController(settings);
            s_Controller.PrepareRecording();
            if (s_Controller.StartRecording())
            {
                Debug.Log($"[VRTasks] Recording video -> {basePath}.mp4");
                return true;
            }
            Debug.LogError("[VRTasks] Recorder failed to start.");
            s_Controller = null;
            return false;
        }

        static void Stop()
        {
            VideoCapture.End();
            if (s_Controller == null) return;
            if (s_Controller.IsRecording()) s_Controller.StopRecording();
            s_Controller = null;
            Debug.Log("[VRTasks] Recording stopped.");
        }
    }
}
