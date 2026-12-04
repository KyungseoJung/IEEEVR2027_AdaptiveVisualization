using System;
using System.IO;
using UnityEditor;
using UnityEditor.Recorder;
using UnityEditor.Recorder.Encoder;
using UnityEditor.Recorder.Input;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRTasks.EditorTools
{
    /// <summary>
    /// Supplementary-video capture: every Play session in a task scene is recorded (Game View, 1920x1080
    /// H.264 MP4, Variable frame rate so the VR session keeps running in real time) to
    /// &lt;project&gt;/Recordings/&lt;Scene&gt;_&lt;yyyyMMdd_HHmmss&gt;.mp4, together with a matching .csv
    /// subtask / visualization timeline written by VideoCapture. Toggle with VRTasks/Video/Record On Play.
    /// </summary>
    [InitializeOnLoad]
    static class VideoRecordOnPlay
    {
        const string k_Pref = "VRTasks.Video.RecordOnPlay";
        const string k_Menu = "VRTasks/Video/Record On Play";
        const int k_StartDelayFrames = 30; // let XR and the scene settle before the first frame

        static RecorderController s_Controller;
        static int s_Wait;

        static bool Enabled => EditorPrefs.GetBool(k_Pref, true);

        static VideoRecordOnPlay()
        {
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        [MenuItem(k_Menu)]
        static void Toggle() => EditorPrefs.SetBool(k_Pref, !Enabled);

        [MenuItem(k_Menu, true)]
        static bool ToggleValidate()
        {
            Menu.SetChecked(k_Menu, Enabled);
            return true;
        }

        [MenuItem("VRTasks/Video/Open Recordings Folder")]
        static void OpenFolder()
        {
            Directory.CreateDirectory(Folder);
            EditorUtility.RevealInFinder(Folder);
        }

        static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Recordings"));

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.EnteredPlayMode && Enabled)
            {
                s_Wait = k_StartDelayFrames;
                EditorApplication.update += WaitThenStart;
            }
            else if (s == PlayModeStateChange.ExitingPlayMode)
            {
                EditorApplication.update -= WaitThenStart;
                Stop();
            }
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
            // One eye fills the frame (no side-by-side / occlusion-mesh borders in the mirror).
            UnityEngine.XR.XRSettings.gameViewRenderMode = UnityEngine.XR.GameViewRenderMode.LeftEye;
            string baseName = $"{SceneManager.GetActiveScene().name}_{DateTime.Now:yyyyMMdd_HHmmss}";
            string basePath = Path.Combine(Folder, baseName);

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
                VideoCapture.Begin(basePath + ".csv");
                Debug.Log($"[VRTasks] Recording video -> {basePath}.mp4");
            }
            else
            {
                Debug.LogError("[VRTasks] Recorder failed to start.");
                s_Controller = null;
            }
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
